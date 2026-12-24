using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace Dnf100;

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
    [DataMember(Name = "account", EmitDefaultValue = false)] public string? Account { get; set; }
    [DataMember(Name = "password", EmitDefaultValue = false)] public string? Password { get; set; }
    [DataMember(Name = "oldPassword", EmitDefaultValue = false)] public string? OldPassword { get; set; }
    [DataMember(Name = "newPassword", EmitDefaultValue = false)] public string? NewPassword { get; set; }
}
[DataContract] internal sealed class LoginReply
{
    [DataMember(Name = "ok")] public bool Ok { get; set; }
    [DataMember(Name = "message")] public string? Message { get; set; }
    [DataMember(Name = "ticket")] public string? Ticket { get; set; }
    [DataMember(Name = "channelPort")] public int ChannelPort { get; set; }
    [IgnoreDataMember] public int Status { get; set; }
}

/// <summary>服务端登录端口（默认 7000）上的登录、注册、改密码。失败都变成一句能看懂的话。</summary>
internal static class LoginApi
{
    // 直连游戏服务器：玩家电脑开着代理时，走代理会连不上局域网和本机
    static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(10) };
    static readonly Regex Name = new("^[a-z0-9_]{2,16}$");

    public static string? Check(string account, string password)
    {
        if (account.Length == 0) return "先填账号。";
        if (!Name.IsMatch(account)) return "账号要 2 到 16 位，只能用小写字母、数字、下划线。";
        if (account == "local") return "local 是本机账号，换一个名字。";
        return password.Length is < 4 or > 64 ? "密码要 4 到 64 位。" : null;
    }

    public static Task<LoginReply> Login(string host, int port, string account, string password) =>
        Post(host, port, "login", new LoginRequest { Account = account, Password = password });
    public static Task<LoginReply> Register(string host, int port, string account, string password) =>
        Post(host, port, "register", new LoginRequest { Account = account, Password = password });

    /// <summary>改密码：先走登录端口；旧服务端把改密放在单独端口（7002），登录端口没有时再试它。</summary>
    public static async Task<LoginReply> ChangePassword(string host, int port, int oldPort, string account, string old, string next)
    {
        var body = new LoginRequest { Account = account, OldPassword = old, NewPassword = next };
        var reply = await Post(host, port, "change-password", body).ConfigureAwait(false);
        if (reply.Status == 404 && reply.Message == null && oldPort != port) reply = await Post(host, oldPort, "change-password", body).ConfigureAwait(false);
        if (reply.Status == 404 && reply.Message == null) reply.Message = "这个服务器还不能自己改密码，请找服主改。";
        return reply;
    }

    static async Task<LoginReply> Post(string host, int port, string action, LoginRequest body)
    {
        try
        {
            using var content = new ByteArrayContent(Json.Write(body));
            content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=utf-8");
            using var response = await Http.PostAsync($"http://{host}:{port}/api/{action}", content).ConfigureAwait(false);
            var reply = Json.Read<LoginReply>(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            int status = (int)response.StatusCode;
            if (reply == null) return new LoginReply { Status = status, Message = status == 404 ? null : status == 403 ? "服务器没放行你的 IP，请找服主。" : $"服务器回复不对（{status}）。" };
            reply.Status = status;
            if (reply.Ok && action == "login" && (string.IsNullOrEmpty(reply.Ticket) || reply.ChannelPort is < 1 or > 65535)) { reply.Ok = false; reply.Message = "服务器回复不完整，请找服主。"; }
            return reply;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return new LoginReply { Message = "连不上服务器。可能没开服，或者网络不通。" };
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
