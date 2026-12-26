using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Dnf100;

internal static class Program
{
    /// <summary>BUILD.bat 写入的编译号：日期_当天第几次编译。</summary>
    public static string Build { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev").Split('+')[0];

    [STAThread]
    static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var paths = AppPaths.Locate();
        if (Boot.Handle(args, paths.ConsoleDir) is { } code) return code;
        if (args is ["--close-game"])
        {
            // 本机联调更新：只结束本控制台设置目录中的游戏，不搜索其他客户端。
            if (GameRun.FindClient(Settings.Load(paths.SettingsPath).ClientFolder) is not { } client) return 2;
            GameRun.Client = client;
            GameRun.KillGame();
            return GameRun.Running() ? 1 : 0;
        }

#if DEBUG
        if (args.Length == 2 && args[0] == "--shots")
        {
            ApplicationConfiguration.Initialize();
            using var w = new ConsoleWindow(new Core(paths, Settings.Load(paths.SettingsPath)), false) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, 0) };
            w.Show(); w.Shots(args[1]);
            return 0;
        }
#endif

        // 同一个成品目录只开一个控制台；更新后重开时等旧的退完。
        string key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())));
        using var single = new Mutex(false, "DnfConsole.Single." + key);
        bool mine;
        try { mine = single.WaitOne(args.Contains("--updated") ? 20000 : 0); } catch (AbandonedMutexException) { mine = true; }
        if (!mine)
        {
            MessageBox.Show("控制台已在运行。", "DNF100 控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        Directory.CreateDirectory(paths.ConsoleDir);
        CrashLog.Install(paths.ConsoleDir);
        ApplicationConfiguration.Initialize();
        long? alsoUid = args is ["--play-default", "--also-uid", var uid] && long.TryParse(uid, out var id) && id > 0 ? id : null;
        Application.Run(new ConsoleWindow(new Core(paths, Settings.Load(paths.SettingsPath)), args.Contains("--updated"), args.Contains("--play-default"), alsoUid));
        single.ReleaseMutex();
        return 0;
    }
}

/// <summary>
/// 成品目录（BUILD.bat 生成）：
///   DNF控制台.exe
///   Console\  控制台设置、日志、玩家登录器模板
///   Server\   服务端（bin 程序、config、Data、GmWeb 网页 GM、runtime 存档）
/// 服务端路径按 exe 所在位置推出来，不需要用户设置。
/// </summary>
internal sealed class AppPaths
{
    public required string Root { get; init; }
    public string ConsoleDir => Path.Combine(Root, "Console");
    public string ServerRoot => Path.Combine(Root, "Server");
    public string HostExe => Path.Combine(ServerRoot, "bin", "Serve100.Host.exe");
    public string SettingsPath => Path.Combine(ConsoleDir, "console.json");
    public string RuntimeDir => Path.Combine(ServerRoot, "runtime");
    public string DataDir => Path.Combine(RuntimeDir, "data");
    public string LogDir => Path.Combine(RuntimeDir, "logs");
    public string ServerOut => Path.Combine(LogDir, "console-server.out");
    public string AccountsDb => Path.Combine(DataDir, "accounts.db");
    public string CharactersDb => Path.Combine(DataDir, "players.sqlite3");
    public string ServerModePath => Path.Combine(ConsoleDir, "server-mode.json");
    public string LoginTemplate => Path.Combine(ConsoleDir, "登录器模板", "DNF100登录器.exe");
    public string LoginOutput => Path.Combine(Root, "登录器");
    public string BackupDir => Path.Combine(Root, "存档备份");
    public string GmWorkspace => Path.Combine(Root, "GM组件", "GmStudio.exe");
    /// <summary>用户自选的底图：控制台一张（沿用老版本的文件名），登录器一张。</summary>
    public string CustomBackground => Path.Combine(ConsoleDir, "wallpaper.img");
    public string CustomLoginBackground => Path.Combine(ConsoleDir, "wallpaper-login.img");
    public string GmWebJson => Path.Combine(RuntimeDir, "gm-web.json");
    public string Pvf => Path.Combine(ServerRoot, "Data", "Pvf", "Script.pvf");
    /// <summary>服务端解析好的游戏数据；没有它这次启动要两三分钟。</summary>
    public string PreparedCache => Path.Combine(RuntimeDir, "cache", "pvf-prepared-v1.bin");

    /// <summary>正常就是 exe 所在目录；开发时从 bin 直接运行，往上找仓库的 dist。</summary>
    public static AppPaths Locate()
    {
        string here = AppContext.BaseDirectory.TrimEnd('\\');
        static bool Has(string root) => File.Exists(Path.Combine(root, "Server", "bin", "Serve100.Host.exe"));
        if (Has(here)) return new AppPaths { Root = here };
        for (var d = new DirectoryInfo(here); d != null; d = d.Parent)
            if (Has(Path.Combine(d.FullName, "dist"))) return new AppPaths { Root = Path.Combine(d.FullName, "dist") };
        return new AppPaths { Root = here };
    }
}
