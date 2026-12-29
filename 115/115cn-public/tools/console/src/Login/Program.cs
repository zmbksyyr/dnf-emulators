namespace Dnf115;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        string home = AppContext.BaseDirectory;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        CrashLog.Install(home);
        Application.Run(new LoginWindow(home));
    }
}
