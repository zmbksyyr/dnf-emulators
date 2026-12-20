using System.Reflection;
using System.Text;

namespace DnfConsole;

internal static class Program
{
    /// <summary>BUILD.bat 写入的版本号：日期_当天第几次编译。</summary>
    public static string Version { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev").Split('+')[0];

    [STAThread]
    static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length > 0 && args[0] == "--npk-index")
            return NpkIndexCache.RunCommand(args);
        var paths = AppPaths.Locate();

        // 进游戏时控制台用自己的 exe 以隐藏模式拉起精简启动器（独立进程，日志经 stdout 回传）：
        // DNF控制台.exe --launcher <客户端目录>
        if (args.Length >= 2 && args[0] == "--launcher")
        {
            MiniLauncherHost.LogDirectory = paths.ConsoleDir;
            return MiniLauncherHost.Run(new[] { "--client", args[1] }.Concat(args.Skip(2)).ToArray());
        }
        // 启动器留下的隐藏后台进程：等游戏加载 ACE-PBC 后打补丁，补完或游戏退出就结束。
        if (args.Length == 2 && args[0] == "--ace-watch" && int.TryParse(args[1], out int acePid))
        {
            MiniLauncherHost.LogDirectory = paths.ConsoleDir;
            return MiniLauncherHost.WatchAce(acePid);
        }

        // 同一个成品目录只开一个控制台（不同目录各开各的）。
        string key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())));
        using var single = new Mutex(true, "DnfConsole.Single." + key, out bool first);
        if (!first)
        {
            MessageBox.Show("控制台已经打开了。", "DNF100 控制台", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(new Core(paths, Settings.Load(paths.SettingsPath))));
        return 0;
    }
}

/// <summary>
/// 成品目录结构（BUILD.bat 生成）：
///   DNF控制台.exe
///   Console\  控制台设置与日志
///   Server\   服务端（bin\Serve100.Host.exe 程序、config、Data、GmWeb 网页 GM、runtime 存档）
/// 服务端路径永远按 exe 所在位置推出来，不需要用户设置。
/// </summary>
internal sealed class AppPaths
{
    public required string Root { get; init; }
    public string ConsoleDir => Path.Combine(Root, "Console");
    public string ServerRoot => Path.Combine(Root, "Server");
    public string HostExe => Path.Combine(ServerRoot, "bin", "Serve100.Host.exe");
    public string SettingsPath => Path.Combine(ConsoleDir, "console.json");
    public string RuntimeDir => Path.Combine(ServerRoot, "runtime");
    public string LogDir => Path.Combine(RuntimeDir, "logs");
    public string ServerOut => Path.Combine(LogDir, "console-server.out");
    public string AccountsDb => Path.Combine(RuntimeDir, "data", "accounts.db");
    public string CharactersDb => Path.Combine(RuntimeDir, "data", "players.sqlite3");
    public string ServerModePath => Path.Combine(ConsoleDir, "server-mode.json");
    /// <summary>用户自选壁纸（设置页“更换壁纸”复制到这里），没有就用内置壁纸。</summary>
    public string CustomWallpaper => Path.Combine(ConsoleDir, "wallpaper.img");
    public string GmWebJson => Path.Combine(RuntimeDir, "gm-web.json");
    public string Pvf => Path.Combine(ServerRoot, "Data", "Pvf", "Script.pvf");

    /// <summary>
    /// 正常情况就是 exe 所在目录。开发时从 bin 目录直接运行，则往上找仓库的 dist\。
    /// </summary>
    public static AppPaths Locate()
    {
        string exeDir = AppContext.BaseDirectory.TrimEnd('\\');
        if (File.Exists(Path.Combine(exeDir, "Server", "bin", "Serve100.Host.exe"))) return new AppPaths { Root = exeDir };
        for (var d = new DirectoryInfo(exeDir); d != null; d = d.Parent)
        {
            var dist = Path.Combine(d.FullName, "dist");
            if (File.Exists(Path.Combine(dist, "Server", "bin", "Serve100.Host.exe"))) return new AppPaths { Root = dist };
        }
        return new AppPaths { Root = exeDir };
    }
}
