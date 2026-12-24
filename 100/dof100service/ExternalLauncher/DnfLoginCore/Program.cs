using System.Reflection;

namespace DnfLogin;

internal static class Program
{
    /// <summary>窗口标题/自更新比较显示的版本号，来自 DnfLoginCore.csproj 的 Version。</summary>
    public static string Version { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    [STAThread]
    static int Main(string[] args)
    {
        // 客户端资源索引加速（同步自 S9A1 v3.2.0 / 控制台 1.0.13）：
        // 与 S9A1 相同的 --npk-index prepare|rebuild|clear 入口，不用启动界面。
        if (args.Length > 0 && args[0] == "--npk-index")
        {
            try { return NpkIndexCache.RunCommand(args); }
            catch (Exception ex)
            {
                try { Console.Error.WriteLine(ex.Message); } catch { }
                return 1;
            }
        }

        // 登录窗口用同一份 DNF100登录器.exe 以隐藏模式拉起精简启动器（独立进程，日志经 stdout 回传）：
        // DNF100登录器.exe --launcher <客户端目录> --ticket <令牌> --channel-port <端口>
        if (args.Length >= 2 && args[0] == "--launcher")
            return MiniLauncherHost.Run(new[] { "--client", args[1] }.Concat(args.Skip(2)).ToArray());

        // 精简启动器留下的隐藏后台进程：等游戏加载 ACE-PBC 后打补丁（防站街崩溃），游戏退出时还原文件后结束。
        if (args.Length == 2 && args[0] == "--ace-watch" && int.TryParse(args[1], out int acePid))
            return MiniLauncherHost.WatchAce(acePid);

        // 命令行版（脚本/无人值守用）：--login-cli <服务器> <登录端口> <账号> <客户端目录>，密码取环境变量 DNF_LOGIN_PASSWORD。
        // 游戏退出前保持运行（频道转发在本进程里）。
        if (args.Length == 5 && args[0] == "--login-cli")
            return LoginCli.Run(args[1], int.Parse(args[2]), args[3], args[4], Environment.GetEnvironmentVariable("DNF_LOGIN_PASSWORD") ?? "");

        // 诊断：只读七牛签名引导档并打印本机/线上版本，不做替换（供发布后核对 CDN）。
        if (args.Length >= 1 && args[0] == "--update-check")
            return SelfUpdate.CheckFromCommandLine();

        // 登录窗口：[--login] [登录器目录]。单文件/普通 exe 的都按 exe 所在目录找设置和就近客户端。
        // --updated 只是更新器重启本程序时带的标记；其它内容（例如 --login <目录>）会原样保留。
        string? home = args.Length >= 2 && args[0] == "--login" ? args[1] : null;
        // 未处理异常写 dnflogin-error.log（导出诊断包时附带）；目录判定与 LoginForm 的 _home 一致。
        string errorLogHome = !string.IsNullOrEmpty(home) && Directory.Exists(home) ? Path.GetFullPath(home!) : AppContext.BaseDirectory;
        CrashLog.Install(errorLogHome);
        // 上次更新留下的 .old / 未完成的 .new 在背景清掉；舊行程還沒退完時它會自己重試。
        Task.Run(() => SelfUpdate.CleanupStale());
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new LoginForm(home, args.Any(a => a == "--updated"), args));
        return 0;
    }
}
