using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DnfConsole;

/// <summary>控制台设置，存在成品的 Console\console.json。只记客户端文件夹和勾选项，服务端路径不需要记。</summary>
internal sealed class Settings
{
    /// <summary>用户选的客户端文件夹（DNF.exe 可以在它的子目录里，控制台自己找）。</summary>
    public string ClientFolder { get; set; } = "";
    /// <summary>启动服务端后自动进游戏（单机调试用）；本机 local 方式下会在服务端加载时提前拉起。</summary>
    public bool AutoLaunchGame { get; set; }
    /// <summary>“进入游戏”用的账号。local = 本机单机账号；其他账号要服务端开账号登录（只对本机开放）。</summary>
    public string DefaultAccount { get; set; } = AccountStore.LocalAccount;
    /// <summary>默认账号的密码（单机用，存在本机 console.json，进游戏时自动登录）。</summary>
    public string DefaultPassword { get; set; } = "";

    /// <summary>开服：监听全部网卡，朋友能用账号密码连进来。关闭时服务端只在本机可用。</summary>
    public bool OpenServer { get; set; }
    /// <summary>开服时告诉客户端的 IPv4：同一局域网填局域网 IP，外网填公网 IP。</summary>
    public string PublicAddress { get; set; } = "";
    /// <summary>允许连接的来源 IP 或网段，逗号分隔；空 = 不限制。</summary>
    public string AllowedAddresses { get; set; } = "";
    /// <summary>“连接服务器”用的对方地址、账号和密码。</summary>
    public string JoinAddress { get; set; } = "";
    public string JoinAccount { get; set; } = "";
    public string JoinPassword { get; set; } = "";

    /// <summary>背景：color = 纯色（默认），image = 图片（自选图，没有就用内置壁纸）。</summary>
    public string BackgroundMode { get; set; } = "color";
    /// <summary>纯色背景的颜色，#RRGGBB。</summary>
    public string BackgroundColor { get; set; } = "#744DA9";
    /// <summary>玻璃面板不透明度（30~95%），越小越透。</summary>
    public int GlassOpacity { get; set; } = 66;

    [JsonIgnore] public bool AccountMode => DefaultAccount != AccountStore.LocalAccount;

    [JsonIgnore] public string Path { get; private set; } = "";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Load(string path)
    {
        Settings s = new();
        try { if (File.Exists(path)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) ?? new(); }
        catch { }
        s.Path = path;
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
        }
        catch { }
    }
}
