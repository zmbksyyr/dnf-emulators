using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace SshManager;

internal static class PlayerLink
{
    static string Root => AppContext.BaseDirectory;
    static string Parent => Path.GetFullPath(Path.Combine(Root,".."));
    internal static string LauncherDir => Path.Combine(Parent,"登录器");
    static string Selection => Path.Combine(Root,"client.local.txt");
    static string Session => Path.Combine(Root,"单机","runtime","local-session.json");
    internal const string GameHost="127.0.0.2";
    internal const int FirstGame=7101, GameCount=46;
    // The native auto-selector excludes 127.0.0.1 as a game destination.
    // Keep the directory, login API and GM bridge on the original loopback.
    internal static readonly IPAddress GameAddress=IPAddress.Parse(GameHost);
    internal static IPAddress Address(int port)=>port>=FirstGame && port<FirstGame+GameCount ? GameAddress : IPAddress.Loopback;
    internal static IEnumerable<int> Ports(int channel)=>new[]{5051,5052,channel}.Concat(Enumerable.Range(FirstGame,GameCount));
    internal static bool HasPort(IEnumerable<IPEndPoint> endpoints,int port)=>
        endpoints.Any(ep=>ep.Port==port && ep.Address.Equals(Address(port)));
    internal record Status(int pid,int channel,string state,int progress=0,string stage="");
    internal static void WriteAtomic(string file,string text)
    {
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {File.WriteAllText(tmp,text);File.Move(tmp,file,true);}
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string Cloud(string host)
    {
        host=host.Trim();
        if(!IPAddress.TryParse(host,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork||
            host!=ip.ToString()||ip.GetAddressBytes()[0] is 0 or 127 or >=224)
            throw new ArgumentException("请在服务器地址填写玩家可访问的 IPv4 地址，不含 SSH 端口。");
        return JsonSerializer.Serialize(new {version=1,ip=host});
    }
    internal static string Locate()
    {
        try {
            if(File.Exists(Selection))return File.ReadAllText(Selection).Trim();
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return new[]{"客户端","client"}.Select(n=>Path.Combine(Parent,n)).FirstOrDefault(d=>File.Exists(Path.Combine(d,"DFO.exe")))??"";
    }
    internal static string Validate(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!File.Exists(Path.Combine(path,"DFO.exe"))||!File.Exists(Path.Combine(path,"Script.pvf")))
            throw new ArgumentException("请选择同时含 DFO.exe 和 Script.pvf 的客户端文件夹。");
        return Path.GetFullPath(path);
    }
    internal static void Save(string dir)=>WriteAtomic(Selection,Validate(dir));
    internal static void Launch(string dir)
    {
        if(Current()?.state!="ready")throw new IOException("请先等待单机服务就绪。");
        string client=Validate(dir);
        var path=Path.Combine(client,"DFO.exe");
        string exe=Path.Combine(LauncherDir,"DFOplayer.exe");
        if(!File.Exists(exe))throw new IOException("请将「登录器」和「工作台」放在同一父目录下。");
        try { ChineseInputFix.Apply(client); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            if(MessageBox.Show("中文输入补丁未应用。"+error.Message+"\n\n仍要打开登录器吗？",
                "中文输入",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        var info=new ProcessStartInfo(exe){WorkingDirectory=LauncherDir,UseShellExecute=false};
        info.ArgumentList.Add("--local-play");info.ArgumentList.Add(path);
        using var proc=Process.Start(info)??throw new IOException("未能启动登录器，请检查程序目录权限。");
    }
    internal static int ChooseChannel(Func<int,bool> available)
    {
        foreach(int port in new[]{7001}.Concat(Enumerable.Range(27001,32)))
            if(available(port))return port;
        throw new IOException("频道端口 7001 和 27001–27032 均不可用，请检查其他程序或 Windows 保留端口。");
    }
    internal static bool Available(int port)
    {
        try{using var tcp=new TcpListener(Address(port),port);tcp.ExclusiveAddressUse=true;tcp.Start();return true;}
        catch(SocketException){return false;}
    }
    internal static void Publish(int channel,string state,int progress=0,string stage="")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Session)!);
        WriteAtomic(Session,JsonSerializer.Serialize(new Status(Environment.ProcessId,channel,state,progress,stage)));
    }
    internal static Status? Current()
    {
        try {
            if(!File.Exists(Session)) return null;
            var s=JsonSerializer.Deserialize<Status>(File.ReadAllText(Session));
            if(s==null||s.pid<=0||s.channel is not (7001 or >=27001 and <=27032))return null;
            using var proc=Process.GetProcessById(s.pid);
            return !proc.HasExited && proc.ProcessName.Equals(Path.GetFileNameWithoutExtension(Application.ExecutablePath),StringComparison.OrdinalIgnoreCase)?s:null;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return null;}
    }
}
