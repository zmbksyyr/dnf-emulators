using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dnf115;

/// <summary>控制台设置，存在成品的 Console\console.json。</summary>
internal sealed class Settings
{
    // 旧控制台的额外选项不随本次设置保存而丢失。
    [JsonExtensionData] public Dictionary<string, JsonElement>? OtherSettings { get; set; }
    /// <summary>游戏文件夹（DNF.exe 可以在它的子目录里，控制台自己找）。</summary>
    public string ClientFolder { get; set; } = "";
    public bool CheckUpdatesOnStart { get; set; } = true;
    public bool LocalEnhancedGm { get; set; }
    /// <summary>允许用不同账号同时启动多个游戏窗口。</summary>
    public bool MultiOpen { get; set; } = true;
    /// <summary>仅“设为默认”改变启动时选中的账号。切换下拉框不会改变它。</summary>
    public string DefaultAccount { get; set; } = "";
    public bool RememberPassword { get; set; } = true;
    [JsonInclude] Dictionary<string, string> SavedPasswords { get; set; } = new();
    // 首次注册前先保存本机加密的口令。注册中断后继续用同一个号，不重复创建。
    [JsonInclude] string PendingSingle { get; set; } = "";
    [JsonIgnore] public bool HasSavedPasswords => SavedPasswords.Count != 0;
    [JsonIgnore] public bool CanCreateSingle => RememberPassword && DefaultAccount.Length == 0 &&
        (SavedPasswords.Count == 0 || (SavedPasswords.Count == 1 && SavedPasswords.ContainsKey(PendingSingle)));
    /// <summary>自己选过的局域网 IP 和公网 IP；空 = 自动识别。</summary>
    public string LanAddress { get; set; } = "";
    public string PublicAddress { get; set; } = "";
    /// <summary>玩家登录器上的字。</summary>
    public string ServerName { get; set; } = "我的 DOF 115 台改";
    public string Subtitle { get; set; } = "DOF 115 台改";
    public string[] Notices { get; set; } = ["欢迎来玩"];

    /// <summary>底图：空 = 每页用默认的，custom = 自己选的图片，其余是内置底图的名字。</summary>
    public string Background { get; set; } = "";
    public string LoginBackground { get; set; } = "";
    [JsonIgnore] public string Path { get; private set; } = "";
    [JsonIgnore] public string Password => PasswordFor(DefaultAccount);

    static string Key(string? account) => account?.Trim() ?? "";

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

    public void SetDefault(string account)
    {
        DefaultAccount = Key(account);
        if (DefaultAccount.Length != 0) PendingSingle = "";
    }

    public (string Account, string Password) PrepareSingle()
    {
        if (!CanCreateSingle) throw new Trouble("请手动登录", "已有账号或已关闭记住密码，未创建新账号。");
        if (PendingSingle.Length == 0)
        {
            PendingSingle = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            Remember(PendingSingle, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        }
        string password = PasswordFor(PendingSingle);
        if (LoginApi.Check(PendingSingle, password) != null)
            throw new Trouble("无法保存单机账号", "当前 Windows 用户无法记住密码，请改用手动登录。");
        try { SaveChecked(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Trouble("无法保存单机账号", "请确认控制台文件夹可以写入，再重试。尚未注册账号。", "重试");
        }
        return (PendingSingle, password);
    }

    public void ClearPasswords()
    {
        PendingSingle = "";
        SavedPasswords.Clear();
    }

    static readonly JsonSerializerOptions Format = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Settings Load(string path)
    {
        Settings s = new();
        try { if (File.Exists(path)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Format) ?? throw new JsonException(); }
        catch { s.RememberPassword = false; } // 设置损坏时不自动建号
        s.Path = path;
        s.PendingSingle = Key(s.PendingSingle);
        s.SetDefault(s.DefaultAccount);
        s.SavedPasswords ??= new();
        if (!s.RememberPassword) s.ClearPasswords();
        return s;
    }

    public void Save()
    {
        try { SaveChecked(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>同目录写临时文件再原子替换，不留下半份设置。</summary>
    void SaveChecked()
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
