namespace Arad;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args.FirstOrDefault() == "--check-client-files")
            {
                Shutdown(PinnedClientFiles.CheckOnly(e.Args));
                return;
            }
            if (e.Args.Contains("--probe"))
            {
                Shutdown(Task.Run(() => LauncherProbe.Run(e.Args)).GetAwaiter().GetResult());
                return;
            }
            var main = new Shell();
            MainWindow = main;
            main.Show();
        }
        catch (Exception ex)
        {

#if UI_PREVIEW
            Console.Error.WriteLine(ex);
#else
            MessageBox.Show(ex.GetBaseException().Message, "启动器无法打开");
#endif
            Shutdown(1);
        }
    }
}
