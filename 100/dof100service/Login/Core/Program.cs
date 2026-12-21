using System.Reflection;
using System.Text;

namespace DnfLogin;

internal static class Program
{
    /// <summary>窗口标题显示的版本号，来自 DnfLoginCore.csproj 的 Version。</summary>
    public static string Version { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    [STAThread]
    static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length > 0 && args[0] == "--npk-index")
            return NpkIndexCache.RunCommand(args);

        // 登录窗口用同一份 DnfLoginCore.dll 以隐藏模式拉起精简启动器（独立进程，日志经 stdout 回传）：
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

        // 登录窗口：[--login] [登录器目录]。单文件外壳传入 exe 所在目录，设置文件和就近客户端都按这个目录找。
        string? home = args.Length >= 2 && args[0] == "--login" ? args[1] : null;
        ApplicationConfiguration.Initialize();
        Application.Run(new LoginForm(home));
        return 0;
    }
}
