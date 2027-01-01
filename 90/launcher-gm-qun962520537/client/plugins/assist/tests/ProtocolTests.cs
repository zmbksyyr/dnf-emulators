using System.Net;
using System.Text;
using System.Text.Json;
using Ink90.Assist;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    checks++;
}
void Reject(Action act)
{
    try { act(); }
    catch (Exception error) when (error is ArgumentException or InvalidDataException or JsonException) { checks++; return; }
    throw new InvalidOperationException("Expected rejection");
}
LoginContext Parse(string url, string ticket = "test-only", int? gamePid = 123) =>
    LoginContext.Parse(JsonSerializer.Serialize(new { endpoint = url, token = ticket, gamePid }));
var context = Parse("https://example.invalid/api/assist");
Check(context.GamePid == 123, "game PID");
Check(Parse("http://127.0.0.1:8081/api/assist", gamePid: null).GamePid == null, "loopback");
foreach (var url in new[] { "http://example.invalid/api/assist", "http://127.1/api/assist", "https://example.invalid/other",
         "https://user@example.invalid/api/assist", "https://example.invalid/api/assist?q=test", "https://example.invalid/api/assist#not-allowed" })
    Reject(() => Parse(url));
foreach (var ticket in new[] { "", "bad token", "bad\r\nheader", "中", new string('t', 4097) })
    Reject(() => Parse(context.Endpoint.ToString(), ticket));
Reject(() => Parse(context.Endpoint.ToString(), gamePid: 0));
Reject(() => LoginContext.Parse("{}"));
Reject(() => AssistRequest.Items("xyz", [0]));
Reject(() => AssistRequest.Move("xyz"));
foreach (int[] bad in new int[][] { [], [0, 0], [-1], [6] }) Reject(() => AssistRequest.Items("pick", bad));
Reject(() => AssistRequest.Confirm("pick", new string('a', 40)));
Reject(() => AssistRequest.Confirm("sell", "bad"));
var handler = new MockHandler();
using var api = new AssistApi(context, handler);
async Task<AssistReply> Send(AssistRequest req, string body, HttpStatusCode status = HttpStatusCode.OK)
{
    handler.Status = status;
    handler.Body = body;
    return await api.SendAsync(req, CancellationToken.None);
}
var status = await Send(AssistRequest.Status(), """{"ok":true,"features":["sss","pick"]}""");
Check(status.Succeeded && status.Features!.SequenceEqual(["sss", "pick"]), "features");
Check(handler.Last == """{"action":"status"}""", "status payload");
Check((await Send(AssistRequest.Move("up"), """{"ok":true,"out":"success"}""")).Message == "success", "tp");
Check(handler.Last == """{"action":"tp","direction":"up"}""", "tp payload");
Check((await Send(AssistRequest.Score(), """{"ok":true}""")).Succeeded && handler.Last == """{"action":"sss"}""", "score");
var pick = AssistRequest.Items("pick", [1, 0]);
Check(pick.Req is { Length: 32 } && pick.Req.All(char.IsAsciiHexDigit), "request id");
var picked = await Send(pick, JsonSerializer.Serialize(new { ok = true, t = "pick", req = pick.Req, picked = 1, remain = 1, full = false }));
Check(picked.Succeeded && picked.Picked == 1 && picked.Remain == 1, "pick result");
Check(handler.Last == JsonSerializer.Serialize(new { action = "pick", grades = new[] { 0, 1 }, req = pick.Req }), "pick payload");
Check((await Send(pick, """{"ok":true,"req":"different"}""")).Err == "invalid", "wrong request");
Check((await Send(pick, """{"ok":true,"t":"sell"}""")).Err == "invalid", "wrong action");
Check((await Send(AssistRequest.Status(), """{"ok":true}""")).Err == "invalid", "missing features");
Check((await Send(pick, "", HttpStatusCode.Unauthorized)).Expired, "expiry");
Check((await Send(pick, "", HttpStatusCode.Forbidden)).Err == "disabled", "disabled");
Check((await Send(pick, "", HttpStatusCode.TooManyRequests)).Err == "busy", "rate limit");
Check(!(await Send(pick, """{"ok":true}""", HttpStatusCode.Redirect)).Succeeded, "redirect");
Check((await Send(pick, "invalid")).Err == "invalid", "malformed JSON");
Check(!(await Send(pick, new string('x', 200_000))).Succeeded, "oversized body");
var sale = AssistRequest.Items("sell", [1, 0]);
var snap = new string('a', 40);
var preview = await Send(sale, "@A1" + JsonSerializer.Serialize(new { t = "sell", ph = "preview", snap, count = 2, gold = 700 }));
Check(preview.Succeeded && preview.Count == 2 && preview.Gold == 700, "preview without ok");
Check(handler.Last == """{"action":"sell","phase":"preview","grades":[0,1]}""", "preview payload");
Check(!(await Send(sale, """{"t":"sell","ph":"preview","count":2,"snap":"x"}""")).Succeeded, "bad snapshot");
Check(!(await Send(sale, """{"t":"sell","ph":"commit","ok":true}""")).Succeeded, "wrong phase");
var pending = new ItemConfirmation();
void Prepare() => Check(pending.Save(sale, preview, 500), "save preview");
Prepare();
Check(pending.SecondsLeft(500) == 8 && pending.SecondsLeft(8499) == 1, "countdown");
var commit = pending.Next("sell", [1, 0], 8499);
Check(commit.Phase == "commit" && commit.Snap == snap && commit.Req?.Length == 32, "confirmation");
Check((await Send(commit, """{"ok":false,"err":"stale"}""")).Err == "stale", "changed bag");
Check(handler.Last == JsonSerializer.Serialize(new { action = "sell", phase = "commit", req = commit.Req, snap }), "commit payload");
Check(pending.Next("sell", [0, 1], 8499).Phase == "preview", "no replay");
Prepare();
Check(pending.Next("sell", [0, 1], 8500).Phase == "preview", "expired preview");
Prepare();
Check(pending.Next("sell", [0], 600).Phase == "preview", "changed filter");
Prepare();
Check(pending.Next("disjoint", [0, 1], 600).Phase == "preview", "changed action");
var disjoint = AssistRequest.Items("disjoint", [1]);
var split = await Send(disjoint, JsonSerializer.Serialize(new { t = "disjoint", ph = "preview", snap, count = 2, byRarity = new Dictionary<int, int> { [1] = 2 } }));
Check(pending.Save(disjoint, split, 1000) && split.ByRarity!["1"] == 2, "disjoint preview");
Check((await Send(pending.Next("disjoint", [1], 1300), """{"ok":true,"t":"disjoint","ph":"commit","count":2}""")).Succeeded, "disjoint commit without req");
Check(AssistPolicy.DelayAfterPick(picked, 800) == 800, "minimum interval");
Check(AssistPolicy.DelayAfterPick(new() { Ok = true, Remain = 0 }, 1000) == 5000, "empty room");
Check(AssistPolicy.DelayAfterPick(new() { Ok = true, Remain = -1 }, 1000) == 3000, "no item");
Check(AssistPolicy.DelayAfterPick(new() { Ok = true, Full = true }, 1000) < 0, "full bag");
Check(AssistPolicy.DelayAfterPick(AssistReply.Failure("busy"), 1000) == 5000, "retry later");
Console.WriteLine($"Passed {checks} checks with a simulated HTTP handler.");

sealed class MockHandler : HttpMessageHandler
{
    public string Last { get; private set; } = "";
    public HttpStatusCode Status { get; set; }
    public string Body { get; set; } = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsoluteUri != "https://example.invalid/api/assist" ||
            request.Headers.Authorization?.ToString() != "Bearer test-only" || request.Content?.Headers.ContentType?.MediaType != "application/json")
            throw new Exception("Unexpected request");
        Last = await request.Content.ReadAsStringAsync(cancellationToken);
        return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
    }
}
