using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SshManager;

public sealed class ServerConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string EncryptedPassword { get; set; } = "";
    public string HostKeySha256 { get; set; } = "";
    public string RemoteDirectory { get; set; } = "";
    public string[] Services { get; set; } = [];
    public bool UseSudo { get; set; }
    public string PvfUnwrapTool { get; set; } = "";

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Host.Any(char.IsWhiteSpace) || Host.Contains('/'))
            throw new ArgumentException("请填写服务器主机名或 IP（不含端口）。");
        if (Port < 1 || Port > 65535 || string.IsNullOrWhiteSpace(User))
            throw new ArgumentException("请填写正确的 SSH 端口和用户名。");
        if (PrivateKeyPath.Length > 0 && !File.Exists(PrivateKeyPath))
            throw new ArgumentException("SSH 私钥文件不存在。");
        foreach (string service in Services)
            if (!Regex.IsMatch(service, @"^[a-zA-Z0-9][a-zA-Z0-9_.@:-]*$"))
                throw new ArgumentException("服务名只允许字母、数字及 _ . @ : -，多项用逗号分隔。");
        if (RemoteDirectory.Length > 0) Paths.RemoteRoot(RemoteDirectory);
    }
}

public static class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static ServerConfig Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), JsonOptions)
          ?? throw new InvalidDataException("配置文件为空。") : new();

    public static void Save(string path, ServerConfig value)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, full, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static string Protect(string password) => password.Length == 0 ? "" : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));
    public static string Unprotect(string text) => text.Length == 0 ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser));
}

public static class Paths
{
    public static string Quote(string text) => "'" + text.Replace("'", "'\"'\"'") + "'";
    public static string RemoteRoot(string text)
    {
        text = text.TrimEnd('/');
        if (!text.StartsWith('/') || text.Length < 2 || text.Any(char.IsControl)
            || text.Split('/').Any(p => p == ".." || p == "."))
            throw new ArgumentException("上传目录必须是绝对路径，不能是 / 或含有 .、..、控制字符。");
        if (text.Contains("//")) throw new ArgumentException("上传目录不能包含连续斜线。");
        return text;
    }
    public static string Relative(string root, string file)
    {
        string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.Split('/').Any(p => p is ".." or "." or "")
            || relative.Any(char.IsControl)) throw new IOException("文件路径超出选择目录或含控制字符。");
        return relative;
    }
    // Runtime saves and machine-local credentials are never part of a program update.
    public static bool Protected(string relative)
    {
        string[] parts = relative.ToLowerInvariant().Split('/');
        string name = parts[^1];
        return parts.Any(p => p is "storage" or "backups" or "logs" or ".git" or ".ssh-manager-backups" or ".ssh-gm-password-backups")
            || name.EndsWith(".sqlite3") || name.EndsWith(".sqlite3-wal") || name.EndsWith(".sqlite3-shm")
            || name.EndsWith(".db") || name.EndsWith(".db-wal") || name.EndsWith(".db-shm")
            || name is "server.local.json" or "gm.env" or ".env" or "local.json";
    }
}
