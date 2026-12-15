using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace DnfConsole;

/// <summary>外网登录器的命令行版，步骤与 <see cref="LoginForm"/> 一致。</summary>
internal static class LoginCli
{
    public static int Run(string server, int httpPort, string account, string clientDir, string password)
    {
        void Say(string s) => Console.WriteLine(DateTime.Now.ToString("HH:mm:ss ") + s);
        if (password.Length == 0) { Say("缺少环境变量 DNF_LOGIN_PASSWORD"); return 1; }
        using var http = new HttpClient { BaseAddress = new Uri($"http://{server}:{httpPort}/"), Timeout = TimeSpan.FromSeconds(10) };
        using var response = http.PostAsJsonAsync("api/login", new { account, password }).GetAwaiter().GetResult();
        using var json = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        if (!json.RootElement.GetProperty("ok").GetBoolean()) { Say("登录失败：" + json.RootElement.GetProperty("message").GetString()); return 2; }
        string ticket = json.RootElement.GetProperty("ticket").GetString()!;
        int channelPort = json.RootElement.GetProperty("channelPort").GetInt32();
        Say($"登录成功：{account}");
        using var gateway = new ChannelGateway(server, channelPort, Say);
        Say($"频道转发 127.0.0.2:{gateway.LocalPort} → {server}:{channelPort}");
        int code = global::MiniLauncherHost.Run(["--client", clientDir, "--ticket", ticket, "--channel-port", gateway.LocalPort.ToString()], Say);
        if (code != 0) { Say($"启动器失败 exit {code}"); return code; }
        Say("游戏已启动；等待 DNF 退出（频道转发保持到那时）……");
        while (Process.GetProcessesByName("DNF").Length > 0) Thread.Sleep(2000);
        Say("DNF 已退出。");
        return 0;
    }
}
