using System.Text.Json;

namespace MokeGM;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        ConsoleEndpoint endpoint;
        try
        {
            var configPath = Path.Combine(AppContext.BaseDirectory, "gm-config.json");
            endpoint = ConsoleEndpoint.Resolve(args, () => File.Exists(configPath) ? File.ReadAllText(configPath) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            MessageBox.Show("请检查启动参数和 gm-config.json。控制台应使用本机回环地址，路径为 /console/。",
                MainForm.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 2;
        }

        Application.ThreadException += (_, e) => AppLog.Write(e.Exception.GetType().Name);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write(e.ExceptionObject.GetType().Name);
        using (var instance = new SingleInstance())
        {
            if (!instance.IsFirstInstance)
            {
                instance.ActivateExistingInstance();
                return 0;
            }
            try
            {
                AppLog.Initialize();
            }
            catch (Exception ex)
            {
                string status = AppLog.Failure("数据目录初始化", ex);
                MessageBox.Show($"GM 数据目录不可用，请检查 gm-data.path 和目录写入权限。\n{status}",
                    MainForm.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 3;
            }
            using var window = new MainForm(endpoint);
            instance.WatchForActivation(window);
            AppLog.Write("start");
            Application.Run(window);
        }
        AppLog.Write("exit");
        // 在消息循环退出并释放 WebView 和进程互斥体后结束进程。
        Environment.Exit(0);
        return 0;
    }
}
