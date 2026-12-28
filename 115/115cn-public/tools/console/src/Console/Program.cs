using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Dnf115;

internal static class Program
{
    internal static bool RestartAfterUpdate { get; set; }
    /// <summary>控制台的编译版本。</summary>
    public static string Build { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev").Split('+')[0];

    [STAThread]
    static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var paths = AppPaths.Locate();
#if !UPDATE_BRIDGE
        if (args is ["--host-server", var root, var config, var client]) return ServerHost.Run(root, config, client);
        if (args is ["--make-login", var address, var folder, ..])
        {
            // 给不在这台电脑上的服务器做登录器，例如云服务器。加 --gm 显示网页 GM 入口。
            new Core(paths, Settings.Load(paths.SettingsPath)).MakeLogin(Path.GetFullPath(folder), address, null, args.Contains("--gm"));
            return 0;
        }
#endif

        // 同一个成品目录只开一个控制台；更新后重开时等旧的退完。
        string key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())));
        using var single = new Mutex(false, "DnfConsole.Single." + key);
        bool mine;
        try { mine = single.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
        bool updateOnly = args is ["--apply-server-update"];
        if (!mine)
        {
            if (updateOnly) return 2;
            MessageBox.Show("控制台已在运行。", "DOF 115 台改控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
#if UPDATE_BRIDGE
        // 旧版仅能替换三个文件。此时严禁启动任何游戏或服务端流程。
        ApplicationConfiguration.Initialize();
        using (var bridge = new UpdateBridge(paths))
            RestartAfterUpdate = bridge.ShowDialog() == DialogResult.OK;
#else
        // The old updater has handed the signed release to this process. Finish
        // the server installation before Core decides which schema to open.
        try
        {
            bool included = ServerUpdate.Apply(paths);
            if (updateOnly) return included ? 0 : 3;
        }
        catch (Exception e)
        {
            if (!updateOnly)
                MessageBox.Show(e is Trouble t ? t.Message : e is InvalidDataException ? e.Message :
                    "服务端更新或存档检查未通过，未启动服务。请先停止本目录服务、检查空间及写入权限，再重新打开控制台。",
                    "DOF 115 台改更新未完成", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 4;
        }
        Directory.CreateDirectory(paths.ConsoleDir);
        CrashLog.Install(paths.ConsoleDir);
        ApplicationConfiguration.Initialize();
        Application.Run(new ConsoleWindow(new Core(paths, Settings.Load(paths.SettingsPath)), args.Contains("--play-default")));
#endif
        single.ReleaseMutex();
        if (RestartAfterUpdate)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(paths.ConsoleExe)
                    { WorkingDirectory = paths.Root, UseShellExecute = false })?.Dispose();
            }
            catch { MessageBox.Show($"更新已安装，请重新打开「{paths.ConsoleName}」。", "DOF 115 台改控制台"); }
        }
        return 0;
    }
}

/// <summary>
/// 成品目录（scripts/build-console.ps1 生成在 runtime\rebuilt）：
///   DNF115控制台.exe
///   Console\  控制台设置、日志、登录器模板
///   Server\   服务端（程序、config、data 存档、logs）
/// </summary>
internal sealed class AppPaths
{
    public required string Root { get; init; }
    // 启动时记住入口。更新会把正在运行的文件移到备份目录，之后不能再向进程查询重启路径。
    public string ConsoleName { get; init; } = ConsoleUpdate.ConsoleFile;
    public string ConsoleExe => ServerUpdate.Target(Root, ConsoleName);
    internal string InstalledName(string member) => member == ConsoleUpdate.ConsoleFile ? ConsoleName : member;
    public string ConsoleDir => Path.Combine(TestData ?? Root, "Console");
    public string ServerRoot => Path.Combine(Root, "Server");
    // 仅作服务端的 PVF 数据源，不能拿它当成可玩的游戏目录。
    public string? ServerDataSource { get; init; }
    public string ServerClient => ServerDataSource ?? Path.Combine(ServerRoot, "ClientData");
    public string HostExe => Path.Combine(ServerRoot, "DNF115CN.Server.exe");
    public string ServerConfig => Path.Combine(ServerRoot, "config", "server.json");
    /// <summary>每次开服重新生成。要和 server.json 同目录，里面的相对路径才对。</summary>
    public string DerivedConfig => Path.Combine(ServerRoot, "config", TestData == null ? "server.console.json" : "server.console-test.json");
    /// <summary>有频道端口绑不上时才生成的频道目录，和 DerivedConfig 同目录。</summary>
    public string DerivedServers => Path.Combine(ServerRoot, "config", TestData == null ? "servers.console.json" : "servers.console-test.json");
    public string SettingsPath => Path.Combine(ConsoleDir, "console.json");
    public string DataDir => TestData ?? Path.Combine(ServerRoot, "data");
    public string Database => Path.Combine(DataDir, "dnf115cn.db");
    public string PvfCache => Path.Combine(ServerRoot, "data", "pvf-cache");
    /// <summary>没有解析好的游戏数据时，这次启动会很慢。</summary>
    public bool HasPvfCache => Directory.Exists(PvfCache) && Directory.EnumerateFiles(PvfCache, "*.db").Any();
    public string LogDir => TestData == null ? Path.Combine(ServerRoot, "logs") : Path.Combine(TestData, "logs");
    public string ServerOut => Path.Combine(LogDir, "console-server.out");
    public string ServerModePath => Path.Combine(ConsoleDir, "server-mode.json");
    public string LoginTemplate => Path.Combine(Root, "Console", "登录器模板", "DNF115登录器.exe");
    public string LoginOutput => Path.Combine(TestData ?? Root, "登录器");
    public string BackupDir => Path.Combine(TestData ?? Root, "存档备份");
    public string CustomBackground => Path.Combine(ConsoleDir, "wallpaper.img");
    public string CustomLoginBackground => Path.Combine(ConsoleDir, "wallpaper-login.img");
#if DEBUG
    /// <summary>开发测试用的独立存档目录，不碰正式存档。</summary>
    public string? TestData { get; } = Environment.GetEnvironmentVariable("DNF115_TEST_DATA");
#else
    public string? TestData => null;
#endif

    /// <summary>正常就是 exe 所在目录；开发时从 bin 直接运行，往上找仓库的 runtime\rebuilt。</summary>
    public static AppPaths Locate() => Locate(AppContext.BaseDirectory, Environment.ProcessPath);

    // Windows 可能给同一盘符路径加上长路径前缀。目录、进程检查和单实例锁统一用普通盘符路径。
    static string LocalPath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) &&
        path.Length >= 7 && char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\' ? path[4..] : path;

    internal static AppPaths Locate(string baseDirectory, string? processPath)
    {
        string here = Path.TrimEndingDirectorySeparator(LocalPath(baseDirectory));
#if DEBUG
        static bool Has(string root) => File.Exists(Path.Combine(root, "Server", "DNF115CN.Server.exe"));
        if (Has(here)) return ForRoot(here);
        for (var d = new DirectoryInfo(here); d != null; d = d.Parent)
            if (Has(Path.Combine(d.FullName, "runtime", "rebuilt"))) return ForRoot(Path.Combine(d.FullName, "runtime", "rebuilt"));
#endif
        return ForRoot(here);

        // 开发副本已有独立的 runtime/client 三件套；独立成品不查找相邻的游戏目录。
        AppPaths ForRoot(string root) => new()
        {
            Root = root,
            ConsoleName = processPath != null && IsConsoleAt(root, processPath)
                ? Path.GetFileName(processPath) : ConsoleUpdate.ConsoleFile,
            ServerDataSource = root.EndsWith(@"\runtime\rebuilt", StringComparison.OrdinalIgnoreCase) &&
                !Directory.Exists(Path.Combine(root, "Server", "ClientData"))
                ? Path.GetFullPath(Path.Combine(root, "..", "client")) : null
        };
    }

    static bool IsConsoleAt(string root, string processPath) =>
        string.Equals(Path.GetDirectoryName(LocalPath(processPath)), root, StringComparison.OrdinalIgnoreCase) &&
        processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);

    internal void CheckUpdateLocation(string? processPath)
    {
        if (processPath == null || !IsConsoleAt(Root, processPath) ||
            !string.Equals(LocalPath(processPath), ConsoleExe, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(ConsoleExe) || !File.Exists(HostExe) || !File.Exists(ServerConfig) || !File.Exists(LoginTemplate))
            throw new Trouble("找不到完整的安装目录", "请在同时包含 Server 和 Console 文件夹的目录里打开控制台，再点「检查更新」。");
    }
}
