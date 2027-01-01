using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ServerS5A3;

public static class OpenProfile
{
    public const string StartupError = "无法读取开源声明或 profile.json，请将配套的公开配置放在墨客登录器旁。";
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    public static IReadOnlyList<string> PluginFiles { get; } = Array.AsReadOnly(new[] { "xkr32/xkr32.exe",
        "xkr32/xkr32.dll", "xkr32/xkr32.deps.json", "xkr32/xkr32.runtimeconfig.json" });
    public static bool IsPluginPath(string relative) => PluginFiles.Contains(relative, StringComparer.OrdinalIgnoreCase);

    // An app update replaces app/ as one transaction. The public trust root
    // stays next to launcher.id and is supplied by the server operator.
    public static PlayerProfile Load(string appDirectory)
    {
        var dir = new DirectoryInfo(appDirectory);
        if (dir.Name.Equals("app", StringComparison.OrdinalIgnoreCase) && dir.Parent is not null &&
            File.Exists(Path.Combine(dir.Parent.FullName, "launcher.id"))) dir = dir.Parent;
        var file = new FileInfo(Path.Combine(dir.FullName, "profile.json"));
        if (!file.Exists || file.Length is < 2 or > 262144 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(StartupError);
        string text = File.ReadAllText(file.FullName);
        if (text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(StartupError);
        var profile = JsonSerializer.Deserialize(text, CoreJson.Default.PlayerProfile) ?? throw new InvalidDataException(StartupError);
        Validate(profile);
        return profile;
    }

    public static void Validate(PlayerProfile profile)
    {
        if (profile.ClientSpec.Id != "s5a3" || !string.IsNullOrEmpty(profile.RegistrationUrl) ||
            !string.IsNullOrEmpty(profile.RegistrationCertificateSha256) || profile.AntiCheat is { Enabled: true })
            throw new InvalidDataException("请使用 90 标准客户端的公开配置。");
        if (!Uri.TryCreate(profile.ApiUrl, UriKind.Absolute, out var api) || api.UserInfo != "" ||
            api.Query != "" || api.Fragment != "" || api.AbsolutePath != "/" || api.Host.Length == 0 || api.Port < 1 ||
            api.Scheme != Uri.UriSchemeHttps || api.IsLoopback || api.Host == "0.0.0.0" || !Hash(profile.CertificateSha256) ||
            profile.SettingsUrl != profile.ApiUrl.TrimEnd('/') + "/launcher/settings.json")
            throw new InvalidDataException("请配置公网 HTTPS 网关、对应的证书 SHA-256 和同源更新地址。");
        if (!IPAddress.TryParse(profile.GameHost, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.ToString() != profile.GameHost || profile.BootstrapPort is < 1024 or > 65535 ||
            IPAddress.IsLoopback(ip) || ip.GetAddressBytes()[0] is 0 or >= 224 ||
            !Hash(profile.ExeSha256) || !Hash(profile.PvfSha256))
            throw new InvalidDataException("游戏地址、端口或核心文件指纹无效。");
        if (string.IsNullOrWhiteSpace(profile.UpdatePublicKey) || profile.UpdatePublicKey.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase) ||
            !profile.UpdatePublicKey.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) &&
            !profile.UpdatePublicKey.Contains("-----BEGIN RSA PUBLIC KEY-----", StringComparison.Ordinal))
            throw new InvalidDataException("需要更新签名公钥。");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(profile.UpdatePublicKey);
        if (rsa.KeySize < 2048) throw new InvalidDataException("签名公钥长度不足。");
    }
}
