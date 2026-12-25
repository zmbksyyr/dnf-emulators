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
    [DataMember(Name = "ticket", EmitDefaultValue = false)] public string? Ticket { get; set; }
    [DataMember(Name = "characterId", EmitDefaultValue = false)] public long CharacterId { get; set; }
    [DataMember(Name = "code", EmitDefaultValue = false)] public string? Code { get; set; }
}
[DataContract] internal sealed class CdkRole
{
    [DataMember(Name = "id")] public long Id { get; set; }
    [DataMember(Name = "cid")] public long Cid { get; set; }
    [DataMember(Name = "name")] public string Name { get; set; } = "";
    [DataMember(Name = "level")] public int Level { get; set; }
    [DataMember(Name = "job")] public int Job { get; set; }
}
[DataContract] internal sealed class LoginReply
{
    [DataMember(Name = "ok")] public bool Ok { get; set; }
    [DataMember(Name = "message")] public string? Message { get; set; }
    [DataMember(Name = "ticket")] public string? Ticket { get; set; }
    [DataMember(Name = "channelPort")] public int ChannelPort { get; set; }
    [DataMember(Name = "roles")] public CdkRole[] Roles { get; set; } = Array.Empty<CdkRole>();
    [DataMember(Name = "itemId")] public long ItemId { get; set; }
    [DataMember(Name = "count")] public long Count { get; set; }
    [IgnoreDataMember] public int Status { get; set; }
}

/// <summary>服务端登录端口（默认 7000）上的登录、注册、改密码。失败都变成一句能看懂的话。</summary>
internal static class LoginApi
{
    // 直连游戏服务器：玩家电脑开着代理时，走代理会连不上局域网和本机
    static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
    static readonly Regex Name = new("^[a-z0-9_]{2,16}$");

    public static string? Check(string account, string password)
    {
        if (account.Length == 0) return "请输入账号";
        if (!Name.IsMatch(account)) return "账号须为 2-16 位小写字母、数字或下划线";
        if (account == "local") return "local 是保留账号，请换一个";
        return password.Length is < 4 or > 64 ? "密码须为 4-64 位" : null;
    }

    public static Task<LoginReply> Login(string host, int port, string account, string password) =>
        Post(host, port, "login", new LoginRequest { Account = account, Password = password });
    public static Task<LoginReply> Register(string host, int port, string account, string password) =>
        Post(host, port, "register", new LoginRequest { Account = account, Password = password });

    public static Task<LoginReply> CdkRoles(string host, int port, string ticket) =>
        Post(host, port, "cdk/roles", new LoginRequest { Ticket = ticket });
    public static Task<LoginReply> CdkRedeem(string host, int port, string ticket, long characterId, string code) =>
        Post(host, port, "cdk/redeem", new LoginRequest { Ticket = ticket, CharacterId = characterId, Code = code.Trim() });

    /// <summary>改密码：先走登录端口；旧服务端把改密放在单独端口（7002），登录端口没有时再试它。</summary>
    public static async Task<LoginReply> ChangePassword(string host, int port, int oldPort, string account, string old, string next)
    {
        var body = new LoginRequest { Account = account, OldPassword = old, NewPassword = next };
        var reply = await Post(host, port, "change-password", body).ConfigureAwait(false);
        if (reply.Status == 404 && reply.Message == null && oldPort != port) reply = await Post(host, oldPort, "change-password", body).ConfigureAwait(false);
        if (reply.Status == 404 && reply.Message == null) reply.Message = "服务器版本过旧，不支持修改密码";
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
            if (status == 404 && action.StartsWith("cdk/", StringComparison.Ordinal) && string.IsNullOrEmpty(reply?.Message))
                return new LoginReply { Status = status, Message = "当前服务器未提供 CDK 兑换功能，请联系服主。" };
            if (reply == null) return new LoginReply { Status = status, Message = status == 404 ? null : status == 403 ? "你的 IP 不在服务器白名单内" : $"服务器响应异常（{status}）" };
            reply.Status = status;
            reply.Roles ??= Array.Empty<CdkRole>();
            if (!response.IsSuccessStatusCode) reply.Ok = false;
            if (reply.Ok && action == "login" && (string.IsNullOrEmpty(reply.Ticket) || reply.ChannelPort is < 1 or > 65535)) { reply.Ok = false; reply.Message = "服务器响应不完整"; }
            return reply;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return new LoginReply { Message = action == "cdk/redeem" ? "未收到兑换结果，请检查角色邮箱后再用同一角色重试。" : "连接服务器失败，请检查网络或确认服务器已启动" };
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
