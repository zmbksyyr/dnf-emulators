using System.Reflection;
using System.Text;
using System.Text.Json;

namespace DnfConsole;

internal static class Program
{
    /// <summary>界面标题和日志里显示的版本号，来自 DnfConsole.csproj 的 Version。</summary>
    public static string Version { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    [STAThread]
    static void Main()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // GBK 解码编译输出
        ApplicationConfiguration.Initialize();
        var repo = Settings.FindRepoRoot(AppContext.BaseDirectory);
        if (repo == null)
        {
            MessageBox.Show("找不到 S9A1 仓库根目录（含 Server\\src 和 DnfConsole）。\n请通过 S9A1\\DNF控制台.bat 启动。", "DNF100 控制台");
            return;
        }
        var settingsPath = Path.Combine(repo, "DnfConsole", "dnfconsole.local.json");
        Application.Run(new MainForm(Settings.Load(settingsPath, repo), settingsPath, repo));
    }
}

internal sealed class Settings
{
    public string ServerRoot { get; set; } = "";
    public string ClientDir { get; set; } = "";
    public string ClientHost { get; set; } = "";

    public static Settings Load(string path, string repo)
    {
        Settings s = File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new() : new();
        if (string.IsNullOrEmpty(s.ServerRoot)) s.ServerRoot = Path.Combine(repo, "Server");
        // 成品包 100cn 与 源码 同级：<DNF100A>\100cn\ClientRuntime\DNF100CN.ClientHost.exe
        if (string.IsNullOrEmpty(s.ClientHost))
            s.ClientHost = Path.GetFullPath(Path.Combine(repo, "..", "..", "100cn", "ClientRuntime", "DNF100CN.ClientHost.exe"));
        if (string.IsNullOrEmpty(s.ClientDir)) s.ClientDir = @"D:\WeGameApps\DNF100";
        if (!File.Exists(path)) s.Save(path);
        return s;
    }

    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }), new UTF8Encoding(false));

    /// <summary>从 exe 所在目录往上找 S9A1 仓库根（同时含 Server\src 和 DnfConsole）。</summary>
    public static string? FindRepoRoot(string start)
    {
        for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "Server", "src")) && Directory.Exists(Path.Combine(d.FullName, "DnfConsole")))
                return d.FullName;
        return null;
    }
}
