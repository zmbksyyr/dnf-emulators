// 外网登录器的发布工具（只在运营者电脑上运行）。
//
//   dotnet run --project Publisher -- publish <DNF100登录器.exe> <版本号> [更新说明]
//   dotnet run --project Publisher -- notes <更新说明>
//   dotnet run --project Publisher -- ui <ui.json>        （只改公告/游戏名等展示文字，不发新 exe）
//   dotnet run --project Publisher -- show
//
// 与下载器共用同样的七牛配置和更新签名密钥（不进仓库）：
//   %USERPROFILE%\.dnf100-updater\qiniu.json      七牛 AK/SK、bucket、domain
//   %USERPROFILE%\.dnf100-updater\update_key.xml  更新签名私钥
//
// 外网登录器固定更新协议（从 1.0.0 起，永远不能改）：
//   引导檔 http://cdn.example.invalid/dnf100-login/bootstrap.json
//   内容   {"payload":"<base64(UTF-8 JSON)>","sig":"<base64(RSA-SHA256 PKCS#1 v1.5)>"}
//   payload {"v":1,"issued":<unix秒>,"minVersion":"<最低允许版本>","latest":{"version","url","sha256","size","notes"}}
//   publish 一律强制：minVersion 写成新版本号；1.6.0 起新登录器低于它或线上有更新就必须更新。
//
// 注意：不要把 bootstrap 写回下载器的 gezi/bootstrap.json；两者是不同的路径和不同的程序。

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

static class P
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dnf100-updater");
    static readonly string KeyPath = Path.Combine(Dir, "update_key.xml");
    const string BootstrapKey = "dnf100-login/bootstrap.json";
    const string ReleasePrefix = "dnf100-login/releases/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    static async Task<int> Main(string[] a)
    {
        try
        {
            switch (a.FirstOrDefault())
            {
                case "publish" when a.Length >= 3: return await Publish(a[1], a[2], a.Length > 3 ? a[3] : "");
                case "notes" when a.Length >= 2: return await SetNotes(a[1]);
                case "ui" when a.Length >= 2: return await PushUi(a[1]);
                case "show": Console.WriteLine((await Current())?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "（七牛上还没有登录器引导檔）"); return 0;
                default:
                    Console.WriteLine("用法：dnflogin-publisher publish <DNF100登录器.exe> <版本号> [更新说明] | notes <更新说明> | ui <ui.json> | show");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("失败：" + e.Message);
            return 1;
        }
    }

    static RSA LoadKey()
    {
        if (!File.Exists(KeyPath)) throw new Exception("还没有签名密钥：" + KeyPath);
        var rsa = RSA.Create();
        rsa.FromXmlString(File.ReadAllText(KeyPath));
        return rsa;
    }

    record Qiniu(string ak, string sk, string bucket, string domain);

    static Qiniu LoadQiniu()
    {
        var j = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "qiniu.json")))!;
        return new Qiniu(j["ak"]!.GetValue<string>(), j["sk"]!.GetValue<string>(), j["bucket"]!.GetValue<string>(), j["domain"]!.GetValue<string>());
    }

    static string B64Url(byte[] b) => Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_');
    static byte[] HmacSha1(string key, string data) => HMACSHA1.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data));

    static async Task Upload(Qiniu q, string key, byte[] data, string contentType)
    {
        var policy = JsonSerializer.Serialize(new { scope = q.bucket + ":" + key, deadline = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600 });
        string enc = B64Url(Encoding.UTF8.GetBytes(policy));
        string token = q.ak + ":" + B64Url(HmacSha1(q.sk, enc)) + ":" + enc;
        using var form = new MultipartFormDataContent
        {
            { new StringContent(token), "token" },
            { new StringContent(key), "key" },
        };
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", Path.GetFileName(key));
        // 与下载器同一 bucket，华南（z2）。
        var resp = await Http.PostAsync("https://up-z2.qiniup.com", form);
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) throw new Exception($"上传 {key} 失败：HTTP {(int)resp.StatusCode} {body}");
        Console.WriteLine("已上传 " + key);
    }

    static async Task RefreshCdn(Qiniu q, params string[] urls)
    {
        const string path = "/v2/tune/refresh";
        var req = new HttpRequestMessage(HttpMethod.Post, "https://fusion.qiniuapi.com" + path)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { urls }), Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Authorization", "QBox " + q.ak + ":" + B64Url(HmacSha1(q.sk, path + "\n")));
        var resp = await Http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        Console.WriteLine(resp.IsSuccessStatusCode ? "已刷新 CDN 缓存" : $"刷新 CDN 缓存失败（不影响发布，最多等缓存过期）：{body}");
    }

    static string Url(Qiniu q, string key) => "http://" + q.domain.Trim('/') + "/" + key;

    /// <summary>读七牛上当前的登录器引导檔并验签，返回 payload。</summary>
    static async Task<JsonNode?> Current()
    {
        var q = LoadQiniu();
        var resp = await Http.GetAsync(Url(q, BootstrapKey) + "?t=" + DateTime.UtcNow.Ticks);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        var env = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
        byte[] payload = Convert.FromBase64String(env["payload"]!.GetValue<string>());
        byte[] sig = Convert.FromBase64String(env["sig"]!.GetValue<string>());
        using var rsa = LoadKey();
        if (!rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new Exception("七牛上的引导檔签名不对（被改过？），停止操作");
        return JsonNode.Parse(payload);
    }

    static async Task WriteBootstrap(Qiniu q, JsonObject payload)
    {
        payload["v"] = 1;
        payload["issued"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        byte[] bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
        using var rsa = LoadKey();
        byte[] sig = rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string env = JsonSerializer.Serialize(new { payload = Convert.ToBase64String(bytes), sig = Convert.ToBase64String(sig) });
        await Upload(q, BootstrapKey, Encoding.UTF8.GetBytes(env), "application/json");
        await RefreshCdn(q, Url(q, BootstrapKey));
        Console.WriteLine(payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    static async Task<int> Publish(string exe, string version, string notes)
    {
        if (!Version.TryParse(version, out var newVersion)) throw new Exception("版本号格式应为 1.2.3");
        var q = LoadQiniu();
        byte[] data = await File.ReadAllBytesAsync(exe);
        if (data.Length < 32 || data[0] != 'M' || data[1] != 'Z') throw new Exception("不是 Windows exe：" + exe);
        var cur = (await Current())?.AsObject() ?? new JsonObject();
        if (Version.TryParse(cur["latest"]?["version"]?.GetValue<string>(), out var oldVersion) && newVersion <= oldVersion)
            throw new Exception($"线上已经是 v{oldVersion}，新版本号 {version} 必须更大");

        string key = ReleasePrefix + version + "/DNF100Login.exe";
        await Upload(q, key, data, "application/octet-stream");
        cur["latest"] = new JsonObject
        {
            ["version"] = version,
            ["url"] = Url(q, key),
            ["sha256"] = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
            ["size"] = data.Length,
            ["notes"] = notes,
        };
        cur["minVersion"] = version;
        await WriteBootstrap(q, cur);
        await RefreshCdn(q, Url(q, key));
        return 0;
    }

    /// <summary>只改最新版的更新说明，不动 exe/版本/哈希（用于修正文案笔误）。</summary>
    static async Task<int> SetNotes(string notes)
    {
        var q = LoadQiniu();
        var cur = (await Current())?.AsObject() ?? throw new Exception("七牛上还没有登录器引导檔，先 publish");
        var latest = cur["latest"]!.AsObject();
        latest["notes"] = notes;
        await WriteBootstrap(q, cur);
        return 0;
    }

    const string UiKey = "dnf100-login/ui.json";

    /// <summary>
    /// 上传登录器的展示配置（公告、游戏名、区服名、副标题）。明文 JSON、不签名：
    /// 登录器每次启动都会带时间戳拉它，改完下一次打开就生效，不需要发新 exe、不动 bootstrap。
    /// 字段：brand / gameName / zoneName / subtitle / notices（字符串数组）；省略的字段保持原值。
    /// </summary>
    static async Task<int> PushUi(string file)
    {
        if (!File.Exists(file)) throw new Exception("找不到界面配置文件：" + file);
        byte[] data = await File.ReadAllBytesAsync(file);
        if (data.Length > 60 * 1024) throw new Exception("ui.json 超过 60KB，太大了。");
        try { using var _ = JsonDocument.Parse(data); } catch (Exception e) { throw new Exception("ui.json 不是合法 JSON：" + e.Message); }
        var q = LoadQiniu();
        await Upload(q, UiKey, data, "application/json");
        await RefreshCdn(q, Url(q, UiKey));
        Console.WriteLine("已推送展示配置，玩家下次启动登录器生效：" + Url(q, UiKey));
        return 0;
    }
}
