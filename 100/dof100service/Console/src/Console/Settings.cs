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
    /// <summary>允许用不同账号同时启动多个游戏窗口。旧版设置没有此项时默认开启。</summary>
    public bool MultiOpen { get; set; } = true;
    /// <summary>「插件」页里关掉的插件。存关掉的而不是开着的，以后新增的插件默认就是开启。</summary>
    public string[] PluginsOff { get; set; } = [];
    /// <summary>生成的玩家登录器不带的插件。</summary>
    public string[] LoginPluginsOff { get; set; } = [Plugins.Kill];
    [JsonIgnore] public string[] PluginsOn => Plugins.All.Select(p => p.Key).Except(PluginsOff ?? []).ToArray();
    [JsonIgnore] public string[] LoginPluginsOn => Plugins.All.Select(p => p.Key).Except(LoginPluginsOff ?? []).ToArray();
    [JsonIgnore] public bool Widescreen => PluginsOn.Contains(Plugins.Wide);
    /// <summary>仅手动勾选时申请一次 16:9 预设，默认启用插件不改分辨率。</summary>
    public bool SwitchToWideOnce { get; set; }
    /// <summary>手动开启宽屏前的分辨率设置，仍使用预设时可还原。</summary>
    public string ScreenBefore { get; set; } = "";
    /// <summary>进游戏时不让腾讯的 TPHelper 助手进程启动。游戏关掉后它常常留在后台占内存。</summary>
    public bool FilterTpHelper { get; set; } = true;
    /// <summary>仅“设为默认”改变启动时选中的账号。切换下拉框不会改变它。</summary>
    public string DefaultAccount { get; set; } = "";
    /// <summary>兼容旧设置。读入后迁至按账号保存的 DPAPI 密文表。</summary>
    public string DefaultPassword { get; set; } = "";
    public bool RememberPassword { get; set; } = true;
    [JsonInclude] Dictionary<string, string> SavedPasswords { get; set; } = new();
    public string PendingUpgrade { get; set; } = "";

    /// <summary>自己选过的局域网 IP 和公网 IP；空 = 自动识别。</summary>
    public string LanAddress { get; set; } = "";
    public string PublicAddress { get; set; } = "";
    /// <summary>允许连接的来源 IP 或网段，逗号分隔；空 = 不限制。</summary>
    public string AllowedAddresses { get; set; } = "";

    /// <summary>网页 GM 的端口，重启服务器后生效。</summary>
    public int GmPort { get; set; } = 5700;

    /// <summary>玩家登录器上的字。</summary>
    public string ServerName { get; set; } = "我的 DNF100";
    public string Subtitle { get; set; } = "100 级版本";
    public string[] Notices { get; set; } = ["欢迎来玩"];

    /// <summary>底图：空 = 每页用默认的，custom = 自己选的图片，其余是内置底图的名字。</summary>
    public string Background { get; set; } = "";
    public string LoginBackground { get; set; } = "";
    public long BootstrapIssued { get; set; }

    [JsonIgnore] public string Path { get; private set; } = "";
    [JsonIgnore] public string Password => PasswordFor(DefaultAccount);

    static string Key(string? account)
    {
        var key = account?.Trim().ToLowerInvariant() ?? "";
        return key == AccountStore.LocalAccount ? "" : key;
    }

    public string PasswordFor(string account) => RememberPassword
        ? Secret.Reveal(SavedPasswords.GetValueOrDefault(Key(account)), plain: false) : "";

    public void Remember(string account, string password)
    {
        string key = Key(account);
        if (key.Length == 0) return;
        string encrypted = RememberPassword ? Secret.Protect(password) : "";
        if (encrypted.Length == 0) SavedPasswords.Remove(key);
        else SavedPasswords[key] = encrypted;
    }

    public void SetDefault(string account) => DefaultAccount = Key(account);

    public void Renamed(string from, string to)
    {
        string old = Key(from), next = Key(to);
        if (old.Length == 0 || next.Length == 0 || old == next) return;
        SavedPasswords.Remove(next);
        if (SavedPasswords.Remove(old, out var encrypted)) SavedPasswords[next] = encrypted;
        if (DefaultAccount == old) DefaultAccount = next;
        if (PendingUpgrade == old) PendingUpgrade = next;
    }

    public void Forget(string account)
    {
        string key = Key(account);
        SavedPasswords.Remove(key);
        if (DefaultAccount == key) DefaultAccount = "";
        if (PendingUpgrade == key) PendingUpgrade = "";
    }

    public void ClearPasswords()
    {
        SavedPasswords.Clear();
        DefaultPassword = "";
    }

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Settings Load(string path)
    {
        Settings s = new();
        try { if (File.Exists(path)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Format) ?? new(); } catch { }
        s.Path = path;
        s.SetDefault(s.DefaultAccount);
        s.SavedPasswords ??= new();
        if (!s.RememberPassword) s.ClearPasswords();
        if (!string.IsNullOrEmpty(s.DefaultPassword) && s.DefaultAccount.Length > 0 && !s.SavedPasswords.ContainsKey(s.DefaultAccount))
        {
            if (s.DefaultPassword.StartsWith("dpapi:", StringComparison.Ordinal)) s.SavedPasswords[s.DefaultAccount] = s.DefaultPassword;
            else s.Remember(s.DefaultAccount, s.DefaultPassword);
        }
        s.DefaultPassword = "";
        return s;
    }

    public void Save()
    {
        try { SaveChecked(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>迁移前必须确认写入成功；同目录写临时文件再原子替换，不留下半份设置。</summary>
    public void SaveChecked()
    {
        string path = System.IO.Path.GetFullPath(Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Format), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
