using System.Text.Json;

namespace SshManager;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // WinForms creates a temporary activation manifest while enabling themes.
            // Do not depend on a user-profile TEMP directory being accessible.
            string runtime = Path.Combine(AppContext.BaseDirectory, "runtime-cache");
            Directory.CreateDirectory(runtime);
            string check = Path.Combine(runtime, Guid.NewGuid().ToString("N") + ".tmp");
            using (File.Create(check)) { }
            File.Delete(check);
            Environment.SetEnvironmentVariable("TEMP", runtime);
            Environment.SetEnvironmentVariable("TMP", runtime);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            return Run(args);
        }
        catch (Exception error)
        {
            string log = Path.Combine(AppContext.BaseDirectory, "startup-error.log");
            try { File.AppendAllText(log, DateTimeOffset.Now.ToString("O") + "\r\n" + error + "\r\n\r\n"); }
            catch { log = "程序目录无法写入，请把整个工具目录移到可写位置。"; }
            MessageBox.Show("115US 工作台启动失败。\n请检查程序目录写权限。\n\n错误记录：" + log,
                "SSH管理器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    static int Run(string[] args)
    {
        if (args.Length > 0 && args[0] == "--self-test") return SelfTests.Run(args.Length > 1 ? args[1] : "self-test.json");
        if (args.Length == 4 && args[0] == "--upload-probe") return UploadProbe.Run(args[1], args[2], args[3]);
        if (args.Length > 1 && args[0] == "--probe")
        {
            try
            {
                var config = ConfigStore.Load(args[1]);
                string password = Console.ReadLine() ?? "";
                if (password.Length == 0) password = ConfigStore.Unprotect(config.EncryptedPassword);
                using var remote = new RemoteSession(config, password, _ => false);
                remote.Connect(false);
                var result = new { connected = remote.Connected, system = remote.Execute("uname -s"), services = remote.Service("status"), resources = remote.ServerStatus() };
                File.WriteAllText(args.Length > 2 ? args[2] : "probe.json", JsonSerializer.Serialize(result, ConfigStore.JsonOptions));
                return 0;
            }
            catch (Exception e) { File.WriteAllText(args.Length > 2 ? args[2] : "probe.json", JsonSerializer.Serialize(new { connected = false, error = e.GetType().Name })); return 1; }
        }
        ApplicationConfiguration.Initialize();
        if(args.Length==1 && args[0]=="--local")return LocalDesk.Run();
        if (args.Length == 3 && args[0] is "--ui-snapshot" or "--cloud-snapshot" or "--compact-snapshot" or "--compact-cloud-snapshot")
        {
            using var preview = new MainForm(args[1]);
            if(args[0].StartsWith("--compact-")) preview.Size=preview.MinimumSize;
            preview.Shown += (_, _) => preview.BeginInvoke(() =>
            {
                if(args[0].EndsWith("cloud-snapshot"))preview.SelectPage(true);
                preview.PerformLayout();
                preview.Refresh();
                using var bitmap = new Bitmap(preview.Width, preview.Height);
                preview.DrawToBitmap(bitmap, new Rectangle(Point.Empty, preview.Size));
                bitmap.Save(args[2], System.Drawing.Imaging.ImageFormat.Png); preview.Close();
            });
            Application.Run(preview); return 0;
        }
        Application.Run(new MainForm(args.Length == 2 && args[0] == "--config" ? args[1] : Path.Combine(AppContext.BaseDirectory, "server.local.json")));
        return 0;
    }
}
