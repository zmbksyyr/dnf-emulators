using Dnf100.Launcher.Core;
using System.Text;

namespace S9A1.GmStudio;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if(args is ["--embedded-gm",.. var gm])return DNF100CN.GM.GmHost.RunLauncherAsync(gm).GetAwaiter().GetResult();
        if(args is ["--send-ctrl-break",..])return Dnf100.Launcher.Core.Native.DetachedProcess.RunHelper(args);
        string dist=Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.FullName;
        using var gate=new Mutex(true,@"Local\S9A1GM_"+Session.HashText(dist.ToUpperInvariant())[..22],out bool first);
        if(!first){MessageBox.Show("当前目录已有 GM 副本正在编辑，请返回已打开的编辑器。");return 1;}
        if(args is ["--check-copy"])return CheckAsync(dist).GetAwaiter().GetResult();
        if(args.Length!=0)return 2;
        ApplicationConfiguration.Initialize();
        Application.Run(new Editor(dist));
        return 0;
    }

    // Exercises the distributed binaries on a disposable dist tree. Never applies edits.
    private static async Task<int> CheckAsync(string dist)
    {
        string run=Path.Combine(dist,"gm-verify");
        if(!Directory.Exists(run)||File.Exists(Path.Combine(run,"trace.txt")))return 2;
        void Log(string text)=>File.AppendAllText(Path.Combine(run,"trace.txt"),text+Environment.NewLine);
        try
        {
            await using var session=new Session(dist,Log);
            using var time=new CancellationTokenSource(TimeSpan.FromMinutes(6));
            var url=await session.StartAsync(time.Token);
            await File.WriteAllTextAsync(Path.Combine(run,"gm.url"),url.ToString());
            for(int i=0;i<1200&&!File.Exists(Path.Combine(run,"finish"));i++)await Task.Delay(500);
            await session.FinishAsync(false);
            Log("OK");
            return 0;
        }
        catch(Exception ex){Log(ex.ToString());return 1;}
    }
}
