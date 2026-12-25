using System.Diagnostics;

namespace Dnf100;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string home = AppContext.BaseDirectory;
        if (Boot.Handle(args, home) is { } code) return code;
        // --login-cli <服务器> <登录端口> <账号> <客户端目录>：脚本用，密码取环境变量 DNF_LOGIN_PASSWORD，游戏退出前一直运行。
        if (args.Length == 5 && args[0] == "--login-cli")
            return Cli(args[1], int.Parse(args[2]), args[3], args[4], Environment.GetEnvironmentVariable("DNF_LOGIN_PASSWORD") ?? "").GetAwaiter().GetResult();
        CrashLog.Install(home);
        Task.Run(() => UpdateFeed.CleanupStale(UpdateFeed.ExecutablePath));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new LoginWindow(home, args.Contains("--updated")));
        return 0;
    }

    static async Task<int> Cli(string server, int port, string account, string client, string password)
    {
        void Say(string s) => Console.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s);
        if (UpdateFeed.Configured)
        {
            try { if (UpdateFeed.IsRequired(await UpdateFeed.Fetch(UpdateFeed.LoginProduct, 0))) { Say("有新版本，先打开登录器更新。"); return 3; } }
            catch (Exception e) { Say("查不到更新，不能登录：" + e.Message); return 3; }
        }
        var reply = await LoginApi.Login(server, port, account, password);
        if (!reply.Ok) { Say("登录失败：" + reply.Message); return 2; }
        GameRun.Client = client;
        using var gateway = new ChannelGateway(server, reply.ChannelPort, Say);
        int code = await new GameRun(client, reply.Ticket, gateway.LocalPort, Say).Exit;
        if (code != 0 && !(code == 6 && GameRun.Running())) return code;
        while (GameRun.Running()) await Task.Delay(2000);
        return 0;
    }
}
