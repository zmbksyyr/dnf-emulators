using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dnf100;

/// <summary>网页 GM 密码只防别人随手打开，明文存在 gm-access.json，忘了可以直接看。</summary>
internal static class GmAccess
{
    // local 是旧版的加密密码，只用来转成明文。
    sealed record Profile(string? password, bool pending = false, string? local = null);
    static string PathFor(AppPaths paths) => Path.Combine(paths.RuntimeDir, "gm-access.json");
    static Profile? Read(AppPaths paths)
    {
        if (!File.Exists(PathFor(paths))) return null;
        var saved = JsonSerializer.Deserialize<Profile>(File.ReadAllText(PathFor(paths)));
        string password = saved?.password ?? Secret.Reveal(saved?.local, false);
        return password.Length == 0 ? null : new(password, saved!.pending);
    }

    /// <summary>当前密码；还没设置时为空。</summary>
    public static string Password(AppPaths paths)
    {
        try { return Read(paths) is { pending: false } p ? p.password! : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return ""; }
    }

    /// <summary>开服前调用：没设过密码就放一个只给控制台用的随机密码，旧版加密密码转成明文。</summary>
    public static void Ensure(AppPaths paths)
    {
        Profile? saved = null;
        try { saved = Read(paths); } catch (JsonException) { }
        Write(paths, saved ?? new(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), true));
    }

    public static void Change(AppPaths paths, string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length > 64) throw new InvalidOperationException("请输入密码，最多 64 位。");
        Write(paths, new(password));
    }

    static void Write(AppPaths paths, Profile profile)
    {
        Directory.CreateDirectory(paths.RuntimeDir);
        string target = PathFor(paths), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new { profile.password, profile.pending }));
            File.Move(temp, target, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>此处只接受 Snap 核对过监听 PID 的本服回环地址，绝不使用可编辑的浏览器地址。</summary>
    public static async Task<JsonElement> Request(AppPaths paths, Status status, string endpoint, object? body = null)
    {
        if (!status.Ready || status.ServerPid == null || !Uri.TryCreate(status.GmUrl, UriKind.Absolute, out var gm)
            || gm.Scheme != "http" || gm.Host != "127.0.0.1" || gm.UserInfo.Length != 0
            || !endpoint.StartsWith("/api/", StringComparison.Ordinal) || Core.ListenerOwners().GetValueOrDefault(gm.Port) != status.ServerPid)
            throw new InvalidOperationException("请先启动本机服务器，待网页 GM 就绪后重试。");
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, new Uri(gm, endpoint));
        if (body != null) request.Content = JsonContent.Create(body);
        request.Headers.Add("Origin", gm.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-GM-Request", "1");
        if (Read(paths) is { } profile)
            request.Headers.Add("X-GM-Password", Convert.ToBase64String(Encoding.UTF8.GetBytes(profile.password!)));
        try
        {
            using var response = await Client.SendAsync(request);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var data = json.RootElement;
            if (data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                throw new InvalidOperationException(error.GetString());
            if (!response.IsSuccessStatusCode || data.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
                throw new InvalidOperationException(data.TryGetProperty("message",out var msg) ? msg.GetString() : "管理操作未成功，请检查 GM 密码。");
            return data.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new InvalidOperationException("未收到本机 GM 的有效回复，请刷新并核实操作结果。", ex);
        }
    }
}
