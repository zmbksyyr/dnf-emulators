using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Host;

namespace Serve100.Tests;

internal static class DiagnosticLifecycleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Diagnostic bundle scripts preserve evidence, budgets and incident isolation",()=>Script("Test-DiagnosticBundle.ps1",120));
        yield return ("Client observer and minidump scripts classify exact owned process exits",()=>Script("Test-ClientDiagnostics.ps1",120));
    }
    private static string Repository=>Directory.GetParent(Program.Root)!.FullName;
    private static Process Start(string script,string[] args)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32/WindowsPowerShell/v1.0/powershell.exe"))
            {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Repository};
        info.ArgumentList.Add("-NoProfile");info.ArgumentList.Add("-ExecutionPolicy");info.ArgumentList.Add("Bypass");info.ArgumentList.Add("-File");info.ArgumentList.Add(script);
        foreach(string arg in args)info.ArgumentList.Add(arg);
        foreach(string key in info.Environment.Keys.Where(k=>k.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start diagnostic script");
    }
    private static async Task Script(string name,int seconds)
    {
        using var process=Start(Path.Combine(Repository,"Tool",name),["-Root",Repository]);
        Task<string> stdout=process.StandardOutput.ReadToEndAsync(),stderr=process.StandardError.ReadToEndAsync();
        try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(seconds));}
        catch{if(!process.HasExited)process.Kill(entireProcessTree:true);throw;}
        string output=await stdout,error=await stderr;
        await File.WriteAllTextAsync(Path.Combine(Program.Work,name+".stdout.log"),output);
        await File.WriteAllTextAsync(Path.Combine(Program.Work,name+".stderr.log"),error);
        Check.True(process.ExitCode==0,$"{name} failed ({process.ExitCode}): {output}\n{error}");
    }
}
