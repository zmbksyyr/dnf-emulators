using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ink90.Assist;

// The launcher sends a single UTF-8 line via a private stdin pipe. Session
// material is intentionally absent from command-line arguments and settings.
internal sealed class LoginContext
{
    public required Uri Endpoint { get; init; }
    public required string Token { get; init; }
    public int? GamePid { get; init; }
    public string? CertificateSha256 { get; init; }

    public static LoginContext Parse(string line)
    {
        var context = JsonSerializer.Deserialize<LoginContext>(line, AssistApi.JsonOptions)
            ?? throw new InvalidDataException();
        var uri = context.Endpoint;
        if (uri is not { IsAbsoluteUri: true } || uri.Host.Length == 0 || uri.Port < 1 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath != "/api/assist" ||
            uri.Scheme != Uri.UriSchemeHttps || uri.IsLoopback || uri.Host == "0.0.0.0" ||
            context.CertificateSha256 is not { Length: 64 } || !context.CertificateSha256.All(char.IsAsciiHexDigit) ||
            context.Token is not { Length: > 0 and <= 4096 } ||
            context.Token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~' or '+' or '/' or '=')) ||
            context.GamePid is <= 0)
            throw new InvalidDataException();
        return context;
    }
}

internal sealed class AssistRequest
{
    public string Action { get; }
    public string? Direction { get; private init; }
    public string? Phase { get; private init; }
    public int[]? Grades { get; private init; }
    public string? Req { get; private init; }
    public string? Snap { get; private init; }

    private AssistRequest(string action) => Action = action;
    private static string NewRequestId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public static AssistRequest Status() => new("status");
    public static AssistRequest Score() => new("sss");
    public static AssistRequest Move(string direction) => direction is "up" or "down" or "left" or "right"
        ? new("tp") { Direction = direction } : throw new ArgumentOutOfRangeException(nameof(direction));
    public static AssistRequest Items(string action, int[] grades)
    {
        if (grades.Length is 0 or > 6 || grades.Any(n => n is < 0 or > 5) || grades.Distinct().Count() != grades.Length)
            throw new ArgumentOutOfRangeException(nameof(grades));
        return action switch
        {
            "pick" => new(action) { Grades = grades.Order().ToArray(), Req = NewRequestId() },
            "sell" or "disjoint" => new(action) { Phase = "preview", Grades = grades.Order().ToArray() },
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }
    public static bool ValidSnapshot(string? snap) => snap is { Length: 40 } && snap.All(char.IsAsciiHexDigit);
    public static AssistRequest Confirm(string action, string snap)
    {
        if (action is not ("sell" or "disjoint") || !ValidSnapshot(snap))
            throw new ArgumentException();
        return new(action) { Phase = "commit", Snap = snap, Req = NewRequestId() };
    }
}

internal sealed class AssistReply
{
    public bool? Ok { get; init; }
    public string? T { get; init; }
    public string? Ph { get; init; }
    public string? Req { get; init; }
    public string? Snap { get; init; }
    public string? Out { get; init; }
    public string? Err { get; init; }
    public string[]? Features { get; init; }
    public int Count { get; init; }
    public long Gold { get; init; }
    public int Picked { get; init; }
    public int? Remain { get; init; }
    public bool Full { get; init; }
    public Dictionary<string, int>? ByRarity { get; init; }

    public bool Succeeded => string.IsNullOrEmpty(Err) && (Ok == true || Ok is null && Ph == "preview" && T is "sell" or "disjoint");
    public bool Expired => Err is "unauthorized" or "expired" or "cap";
    public static AssistReply Failure(string code) => new() { Err = code, Ok = false };
    public string Message => !string.IsNullOrWhiteSpace(Out)
        ? new string(Out.Where(c => !char.IsControl(c)).Take(160).ToArray())
        : Err switch
        {
            "stale" => "背包已变化，请重新预览。",
            "nogrades" => "没有符合筛选条件的道具。",
            "notindungeon" => "当前不在副本内。",
            "full" => "背包已满或金币达到上限。",
            "disabled" => "该功能暂未开放。",
            "busy" or "throttled" => "服务端繁忙，请稍后重试。",
            "notready" or "not_ready" => "角色尚未就绪，进入游戏后会自动连接。",
            "invalid" => "无法识别服务端回执。",
            "network" => "请求未完成，请检查连接。",
            _ when Expired => "玩家会话已过期，请重新登录。",
            _ => Succeeded ? "已完成。" : "服务端未接受本次请求。"
        };

    public static AssistReply Parse(string text, AssistRequest request)
    {
        var json = text.AsSpan().Trim();
        if (json.StartsWith("@A1")) json = json[3..].TrimStart();
        var reply = JsonSerializer.Deserialize<AssistReply>(json, AssistApi.JsonOptions) ?? throw new JsonException();
        if (reply.Req != null && reply.Req != request.Req || reply.T != null && reply.T != request.Action ||
            reply.Ph != null && reply.Ph != request.Phase || reply.Ok is null && !reply.Succeeded ||
            reply.Succeeded && request.Action == "status" && reply.Features == null ||
            reply.Succeeded && request.Phase == "preview" && (reply.T != request.Action || reply.Ph != "preview" ||
                reply.Count < 0 || reply.Gold < 0 || reply.Count > 0 && !AssistRequest.ValidSnapshot(reply.Snap)))
            return Failure("invalid");
        return reply;
    }
}

internal sealed class AssistApi : IDisposable
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 12
    };
    private readonly LoginContext context;
    private readonly HttpClient client;

    private static HttpClientHandler GatewayHandler(LoginContext session)
    {
        var pin = Convert.FromHexString(session.CertificateSha256!);
        return new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, cert, _, errors) =>
                request.RequestUri == session.Endpoint && cert != null &&
                (errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) == 0 &&
                DateTime.UtcNow >= cert.NotBefore.ToUniversalTime() && DateTime.UtcNow <= cert.NotAfter.ToUniversalTime() &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(cert.RawData), pin)
        };
    }

    public AssistApi(LoginContext context, HttpMessageHandler? handler = null)
    {
        this.context = context;
        client = new HttpClient(handler ?? GatewayHandler(context))
        {
            Timeout = TimeSpan.FromSeconds(6),
            MaxResponseContentBufferSize = 128 * 1024
        };
    }
    public async Task<AssistReply> SendAsync(AssistRequest request, CancellationToken stop)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, context.Endpoint);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Token);
            message.Content = JsonContent.Create(request, options: JsonOptions);
            using var response = await client.SendAsync(message, stop);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return AssistReply.Failure("unauthorized");
            if (response.StatusCode == HttpStatusCode.Forbidden) return AssistReply.Failure("disabled");
            if (response.StatusCode == HttpStatusCode.TooManyRequests) return AssistReply.Failure("busy");
            string text = await response.Content.ReadAsStringAsync(stop);
            var reply = AssistReply.Parse(text, request);
            if (!response.IsSuccessStatusCode && reply.Succeeded) return AssistReply.Failure("invalid");
            return reply;
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException)
        {
            return AssistReply.Failure("network");
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            return AssistReply.Failure("invalid");
        }
    }
    public void Dispose() => client.Dispose();
}
