using System.Diagnostics;
using System.Runtime.Serialization;

namespace DnfLogin;

/// <summary>外网登录器的命令行版，步骤与 <see cref="LoginForm"/> 一致。</summary>
internal static class LoginCli
{
    public static int Run(string server, int httpPort, string account, string clientDir, string password)
    {
        void Say(string s) => Console.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s);
        if (password.Length == 0) { Say("缺少环境变量 DNF_LOGIN_PASSWORD"); return 1; }
        // 1.6.0 起命令行入口同样受强制更新约束：检查失败或有新版未更新都拒绝登录。
        try
        {
            var update = SelfUpdate.Fetch(0);
            if (SelfUpdate.IsUpdateRequired(update))
            {
                Say($"发现新版本 v{update.Version}（当前 v{Program.Version}），必须先更新；请先启动 DNF100登录器.exe 完成强制更新。");
                return 3;
            }
        }
        catch (Exception ex)
        {
            Say("无法检查更新，已拒绝登录：" + ex.Message);
            return 3;
        }
        try
        {
            var request = new LoginForm.AuthRequest { Account = account, Password = password };
            var result = LoginForm.PostJson($"http://{server}:{httpPort}/api/login", LoginForm.ToJson(request));
            LoginForm.AuthResponse? root;
            try { root = LoginForm.FromJson<LoginForm.AuthResponse>(result.Body); }
            catch (SerializationException) { Say($"登录服务返回异常（HTTP {result.Status}）"); return 2; }
            if (root == null || !root.Ok) { Say("登录失败：" + (root?.Message ?? $"HTTP {result.Status}")); return 2; }
            if (string.IsNullOrEmpty(root.Ticket) || root.ChannelPort is < 1 or > 65535) { Say("登录回复缺少 ticket 或 channelPort"); return 2; }
            string ticket = root.Ticket!;
            int channelPort = root.ChannelPort;
            Say($"登录成功：{account}");
            using var gateway = new ChannelGateway(server, channelPort, Say);
            Say($"频道转发 127.0.0.2:{gateway.LocalPort} → {server}:{channelPort}");
            int code = MiniLauncherHost.Run(new[] { "--client", clientDir, "--ticket", ticket, "--channel-port", gateway.LocalPort.ToString() }, Say);
            if (code != 0)
            {
                if (code != 6 || Process.GetProcessesByName("DNF").Length == 0)
                {
                    Say($"游戏启动失败 exit {code}");
                    return code;
                }
                Say("游戏已启动；附加兼容补丁未完成（exit 6），继续等待 DNF 退出……");
            }
            else Say("游戏已启动；等待 DNF 退出（频道转发保持到那时）……");
            while (Process.GetProcessesByName("DNF").Length > 0) Thread.Sleep(2000);
            Say("DNF 已退出。");
            return 0;
        }
        catch (Exception ex)
        {
            Say("登录失败：" + ex.Message);
            return 1;
        }
    }
}
