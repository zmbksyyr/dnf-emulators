using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dnf100;

/// <summary>控制台设置，存在成品的 Console\console.json。老版本的文件能直接读。</summary>
internal sealed class Settings
{
    /// <summary>游戏文件夹（DNF.exe 可以在它的子目录里，控制台自己找）。</summary>
    public string ClientFolder { get; set; } = "";
    /// <summary>局域网 / 公网开好服以后，自动用单机页的账号进游戏。</summary>
    public bool AutoLaunchGame { get; set; }
    /// <summary>允许多开：同时运行多个 DNF.exe。启动器会给新进程打掉客户端的两道单实例闸门。</summary>
    public bool MultiOpen { get; set; }
    /// <summary>进入游戏前写入 16:9 的 1067×600 窗口和成品增强模块的 true_widescreen 开关。</summary>
    public bool TrueWidescreen { get; set; }
    /// <summary>启动游戏时阻止 TPHelper / TP3Helper / TPHelper.Installer 进程；默认开，不关闭 ACE/TenProtect 本体。</summary>
    public bool FilterTpHelper { get; set; } = true;
    /// <summary>“进入游戏”用的账号。local = 本机账号，不用密码。</summary>
    public string DefaultAccount { get; set; } = AccountStore.LocalAccount;
    /// <summary>默认账号的密码，用当前 Windows 用户加密。老版本存的是明文，下次保存时换成加密的。</summary>
    public string DefaultPassword { get; set; } = "";
    public bool RememberPassword { get; set; } = true;

    /// <summary>自己选过的局域网 IP 和公网 IP；空 = 自动识别。</summary>
    public string LanAddress { get; set; } = "";
    public string PublicAddress { get; set; } = "";
    /// <summary>允许连接的来源 IP 或网段，逗号分隔；空 = 不限制。</summary>
    public string AllowedAddresses { get; set; } = "";

    /// <summary>玩家登录器上的字。</summary>
    public string ServerName { get; set; } = "我的 DNF100";
    public string Subtitle { get; set; } = "100 级版本";
    public string[] Notices { get; set; } = ["欢迎来玩"];

    /// <summary>底图：空 = 每页用默认的，custom = 自己选的图片，其余是内置底图的名字。</summary>
    public string Background { get; set; } = "";
    public string LoginBackground { get; set; } = "";
    public long BootstrapIssued { get; set; }

    [JsonIgnore] public string Path { get; private set; } = "";
    [JsonIgnore] public string Password { get => Secret.Reveal(DefaultPassword, plain: true); set => DefaultPassword = Secret.Protect(value); }

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Settings Load(string path)
    {
        Settings s = new();
        try { if (File.Exists(path)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Format) ?? new(); } catch { }
        s.Path = path;
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(this, Format), new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
