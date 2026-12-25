using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Dnf115;

/// <summary>两边都能用的 JSON 读写（net48 没有 System.Text.Json）。</summary>
internal static class Json
{
    public static T? Read<T>(byte[] bytes) where T : class
    {
        try { using var ms = new MemoryStream(bytes); return new DataContractJsonSerializer(typeof(T)).ReadObject(ms) as T; }
        catch { return null; }
    }
    public static byte[] Write<T>(T value)
    {
        using var ms = new MemoryStream();
        new DataContractJsonSerializer(typeof(T)).WriteObject(ms, value);
        return ms.ToArray();
    }
}

[DataContract] internal sealed class LoginRequest
{
    [DataMember(Name = "account")] public string Account { get; set; } = "";
    [DataMember(Name = "password")] public string Password { get; set; } = "";
    [DataMember(Name = "newPassword", EmitDefaultValue = false)] public string? NewPassword { get; set; }
}
[DataContract] internal sealed class LoginReply
{
    [DataMember(Name = "ok")] public bool Ok { get; set; }
    [DataMember(Name = "message")] public string? Message { get; set; }
    [DataMember(Name = "channelPort")] public int ChannelPort { get; set; }
}

/// <summary>服务端 HTTP 端口（7000）上的登录、注册、改密码。失败都变成一句能看懂的话。</summary>
internal static class LoginApi
{
    // 直连游戏服务器：玩家电脑开着代理时，走代理会连不上局域网和本机
    static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>客户端按数字识别账号；服务端要求至少 3 位。</summary>
    public static string? Check(string account, string password)
    {
        if (account.Length == 0) return "请输入账号";
        if (account.Length < 3 || !uint.TryParse(account, out uint number) || number.ToString() != account) return "账号须为 3-9 位数字，不能以 0 开头";
        return password.Length is < 4 or > 64 ? "密码须为 4-64 位" : null;
    }

    public static Task<LoginReply> Login(string host, int port, string account, string password) =>
        Post(host, port, "login", new LoginRequest { Account = account, Password = password });
    public static Task<LoginReply> Register(string host, int port, string account, string password) =>
        Post(host, port, "register", new LoginRequest { Account = account, Password = password });
    public static Task<LoginReply> ChangePassword(string host, int port, string account, string old, string next) =>
        Post(host, port, "change-password", new LoginRequest { Account = account, Password = old, NewPassword = next });

    static async Task<LoginReply> Post(string host, int port, string action, LoginRequest body)
    {
        try
        {
            using var content = new ByteArrayContent(Json.Write(body));
            content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=utf-8");
            using var response = await Http.PostAsync($"http://{host}:{port}/api/{action}", content).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            var reply = Json.Read<LoginReply>(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            if (reply == null) return new LoginReply { Message = status == 404 ? "服务器版本过旧，不支持此功能" : $"服务器响应异常（{status}）" };
            if (!response.IsSuccessStatusCode) reply.Ok = false;
            if (action == "login" && status == 404) reply.Message = "账号不存在，请先注册";
            if (reply.Ok && action == "login" && reply.ChannelPort is < 1 or > 65535) { reply.Ok = false; reply.Message = "服务器响应不完整"; }
            return reply;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return new LoginReply { Message = "连接服务器失败，请检查网络或确认服务器已启动" };
        }
    }
}

/// <summary>用当前 Windows 用户加密要记住的密码（DPAPI）。换电脑或换用户就解不开，等于没记住。</summary>
internal static class Secret
{
    const string Mark = "dpapi:";
    public static string Protect(string text)
    {
        if (text.Length == 0) return "";
        var data = Run(Encoding.UTF8.GetBytes(text), true);
        return data == null ? "" : Mark + Convert.ToBase64String(data);
    }

    /// <summary>读回密码。没有标记的是老版本存的：plain 为真时当明文，否则当无标记的 DPAPI 密文。</summary>
    public static string Reveal(string? stored, bool plain)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        bool marked = stored!.StartsWith(Mark, StringComparison.Ordinal);
        if (!marked && plain) return stored;
        try { return Run(Convert.FromBase64String(marked ? stored.Substring(Mark.Length) : stored), false) is { } data ? Encoding.UTF8.GetString(data) : ""; }
        catch (FormatException) { return ""; }
    }

    static byte[]? Run(byte[] input, bool protect)
    {
        var from = new Blob { Size = input.Length, Data = Marshal.AllocHGlobal(input.Length) };
        try
        {
            Marshal.Copy(input, 0, from.Data, input.Length);
            bool ok = protect ? CryptProtectData(ref from, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var to)
                : CryptUnprotectData(ref from, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out to);
            if (!ok) return null;
            var output = new byte[to.Size];
            Marshal.Copy(to.Data, output, 0, to.Size);
            LocalFree(to.Data);
            return output;
        }
        finally { Marshal.FreeHGlobal(from.Data); }
    }

    [StructLayout(LayoutKind.Sequential)] struct Blob { public int Size; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob from, string? about, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob to);
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref Blob from, IntPtr about, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob to);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
}
