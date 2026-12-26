using Dnf100.Launcher.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace S9A1.GmStudio;

// The original GM expects the launcher's local service and resource index. They
// only ever see a private copy. No launcher or game process opens the live save.
internal sealed class Session(string dist,Action<string> log) : IAsyncDisposable
{
    readonly string install=Path.GetFullPath(Path.Combine(dist,@"..\..\service100"));
    readonly string server=Path.Combine(dist,"Server");
    readonly string sandbox=Path.Combine(dist,@"GM工作区\本地组件");
    public string Archive {get;}=Path.Combine(dist,"GM工作区","存档",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
    string Original=>Path.Combine(server,@"runtime\data\players.sqlite3");
    string Editing=>Path.Combine(sandbox,@"runtime\data\players.sqlite3");
    string Settings=>Path.Combine(sandbox,@"runtime\launcher.local.json");
    string Ready=>Path.Combine(sandbox,@"runtime\foundation-ready.json");
    string Host=>Path.Combine(server,@"bin\Serve100.Host.exe");
    string Sample=>Path.Combine(Archive,@"已编辑\players.sqlite3");
    string ServiceExe=>Path.Combine(sandbox,@"Server\DNF100CN.Server.exe");
    LauncherHost? controller;
    JournalProxy? proxy;
    bool ownsService,finished,editingStarted;
    string? fingerprint;
    int processId;
    string Relative(string path)=>Path.GetRelativePath(dist,path);
    internal static string HashText(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static string Digest(string file)
    {
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    static void NoLinks(string directory)
    {
        for(var d=new DirectoryInfo(directory);d!=null;d=d.Parent)
            if(d.Exists&&d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("工作区不允许通过链接指向其他位置。");
    }
    static void InstallFile(string from,string to)
    {
        if(!File.Exists(from))throw new FileNotFoundException("缺少完整 GM 组件 "+Path.GetFileName(from));
        NoLinks(Path.GetDirectoryName(to)!);
        if(File.Exists(to))
        {
            if(!File.GetAttributes(to).HasFlag(FileAttributes.ReparsePoint)&&Digest(from)==Digest(to))return;
            throw new IOException("本地组件版本发生变化，请保留旧工作区并使用新目录。");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from,to,false);
    }
    void PrepareRuntime()
    {
        if(!File.Exists(Host)||!File.Exists(Original))throw new IOException("请先正常启动 S9A1 创建 players.sqlite3 并停服。");
        if(!File.Exists(Path.Combine(install,@"runtime\launcher.local.json")))throw new IOException("同级 service100 缺少本机启动器配置。");
        NoLinks(Path.GetDirectoryName(Editing)!);
        NoLinks(Archive);
        if(Process.GetProcessesByName("DNF100CN.Server").Any(p=>Matches(p,ServiceExe)))
            throw new IOException("副本服务仍在运行，请先正常关闭该工作区。");
        foreach(string name in new[]{"DNF100CNLogin.exe","Dnf100.Launcher.Core.dll","DNF100CN.Launcher.Kernel.dll",
            "components.signed.json","release-manifest.json","GM-LICENSE.txt","WebView2Loader.dll",
            @"Server\DNF100CN.Server.exe",@"Server\e_sqlite3.dll",@"ClientRuntime\DNF100CN.ClientHost.exe",
            @"ClientRuntime\local-account.seed"})
            InstallFile(Path.Combine(install,name),Path.Combine(sandbox,name));
        foreach(string name in new[]{"ClientEnhancement","WebUi"})
            foreach(string file in Directory.EnumerateFiles(Path.Combine(install,name),"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}))
                InstallFile(file,Path.Combine(sandbox,Path.GetRelativePath(install,file)));
        Directory.CreateDirectory(Path.Combine(sandbox,@"ClientRuntime\project\runtime\config"));
        Directory.CreateDirectory(Archive);
        Directory.CreateDirectory(Path.GetDirectoryName(Editing)!);
        // Keep a prior unclosed sandbox intact, including WAL. Never copy client login files.
        if(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(Editing)!).Any())
        {
            Directory.Move(Path.GetDirectoryName(Editing)!,Path.Combine(Archive,"上次工作库"));
            Directory.CreateDirectory(Path.GetDirectoryName(Editing)!);
        }
        var settings=JsonNode.Parse(File.ReadAllText(Path.Combine(install,@"runtime\launcher.local.json")))!.AsObject();
        string client=settings["ClientDirectory"]!.GetValue<string>();
        if(!Path.IsPathFullyQualified(client)||client.StartsWith(@"\\")||!File.Exists(Path.Combine(client,"DNF.exe")))
            throw new IOException("请检查成品服本机客户端目录。");
        var ports=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(p=>p.Port).ToHashSet();
        var port=Enumerable.Range(0,180).Select(n=>29201+n*4).First(p=>!Enumerable.Range(p,4).Any(ports.Contains));
        var config=new {
            Schema=1,ClientDirectory=client,Repository=sandbox,BuildMode="Existing",ServerProgram=ServiceExe,
            DataDirectory=Path.GetDirectoryName(Editing)!,AllowNewDatabase=false,AnalysisImage=Path.Combine(client,"DNF.exe"),
            ChannelPort=port,GamePort=port+1,DevPort=port+2,BridgePort=port+3,StartBridge=true,
            Python="python",BridgeFields=new[]{"30004=1931","30005=2121"},TicketFile="",TicketIdFile="",TokenFile="",AccountFile="",
            ExternalLauncherPath=Path.Combine(sandbox,@"ClientRuntime\DNF100CN.ClientHost.exe"),
            ExternalProjectDirectory=Path.Combine(sandbox,@"ClientRuntime\project"),
            ExternalReadyPath=Path.Combine(sandbox,@"runtime\launcher-ready.json"),
            ExternalLauncherArguments="--project \"{project}\" --server-verified",LocalNativeNotifications=true,
            LocalExtensions=new {AutoPickup=false,PortableDisjoint=false,DungeonAdvance=false},
            AccountName=settings["AccountName"]?.GetValue<string>()??"",LocalAccountId=settings["LocalAccountId"]?.GetValue<long>()??1,
            ClientExecutable=Path.Combine(client,"DNF.exe")
        };
        if(File.Exists(Settings))File.Move(Settings,Path.Combine(Archive,"上次目录设置.json"));
        File.WriteAllText(Settings,JsonSerializer.Serialize(config));
    }

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle handle,uint flags,StringBuilder path,ref int length);
    static bool Matches(Process p,string file)
    {
        try
        {
            // Query the executable name without reading the process or its modules.
            using var handle=OpenProcess(0x1000,false,p.Id);
            int length=32768;
            var image=new StringBuilder(length);
            return !handle.IsInvalid&&QueryFullProcessImageName(handle,0,image,ref length)&&
                string.Equals(image.ToString(),file,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException){return false;}
        finally{p.Dispose();}
    }
    static async Task RunAsync(string file,string cwd,CancellationToken token,params string[] args)
    {
        var start=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=cwd,
            RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string a in args)start.ArgumentList.Add(a);
        using var process=Process.Start(start)??throw new IOException("组件无法启动。");
        var output=process.StandardOutput.ReadToEndAsync();
        var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(token);
        string detail=(await error).Trim();
        await output;
        if(process.ExitCode!=0)throw new IOException(Path.GetFileName(file)+" 执行失败，原库保持不变。"+detail[..Math.Min(detail.Length,300)]);
    }
    Task Snapshot(string db,string folder,CancellationToken token)=>RunAsync(Host,server,token,"--snapshot-players",db,Path.Combine(Archive,folder));
    public Task ForwardAsync(Microsoft.AspNetCore.Http.HttpContext ctx)=>proxy!.HandleAsync(ctx);
    public bool Saved=>finished;
    public async Task<Uri> StartAsync(CancellationToken token,Uri? address=null)
    {
        log("正在建立 S9A1 独立存档副本…");
        PrepareRuntime();
        await Snapshot(Original,"编辑前",token);
        string before=Path.Combine(Archive,@"编辑前\players.sqlite3");
        fingerprint=Digest(before);
        File.Copy(before,Editing);
        var cfg=LauncherSettings.Load(Settings,sandbox);
        if(!Path.GetFullPath(cfg.DataDirectory).Equals(Path.GetDirectoryName(Editing),StringComparison.OrdinalIgnoreCase))
            throw new IOException("工作区校验失败。");
        controller=new LauncherHost(cfg,Settings,"1.20");
        log("正在启动隔离服务。首次准备约需一分钟…");
        try
        {
            await RunAsync(Path.Combine(sandbox,"DNF100CNLogin.exe"),sandbox,token,"--service-start","--repository",sandbox,"--config",Settings);
        }
        catch
        {
            // The launcher can report failure after the private server becomes ready.
            if(File.Exists(Ready))IdentifyWorkspace();
            throw;
        }
        var state=await controller.Server.InspectAsync(token);
        if(!IdentifyWorkspace()||!state.IsRunning||state.ProcessId!=processId)
            throw new IOException("隔离进程或数据库身份不符，禁止编辑。");
        var upstream=await controller.OpenGmAsync(token);
        if(upstream.Scheme!="http"||upstream.Host!="127.0.0.1"||upstream.AbsolutePath!="/")throw new IOException("GM 地址校验失败。");
        string gm=Path.Combine(sandbox,@"runtime\launcher\gm");
        var launch=Directory.EnumerateFiles(gm,"launch.json",SearchOption.AllDirectories)
            .Single(f=>JsonNode.Parse(File.ReadAllText(f))!["expectedServerProcessId"]?.GetValue<int>()==processId);
        var info=JsonNode.Parse(File.ReadAllText(launch))!;
        if(!string.Equals(info["expectedDatabase"]!.GetValue<string>(),Editing,StringComparison.OrdinalIgnoreCase))
            throw new IOException("GM 实际读取的库不属于当前工作区。");
        await PrepareIndex(upstream,Path.GetDirectoryName(launch)!,token);
        proxy=await JournalProxy.StartAsync(upstream,Editing,Path.Combine(Archive,"操作记录.md"),token,address);
        editingStarted=true;
        log("已就绪。网页只编辑副本，保存前不会改动 S9A1。");
        return proxy.Address;
    }

    async Task PrepareIndex(Uri address,string data,CancellationToken token)
    {
        using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=address};
        async Task<string?> Read()=>JsonNode.Parse(await http.GetStringAsync("api/resource-progress",token))?["state"]?.GetValue<string>();
        string? status=await Read();
        for(int j=0;j<10&&status is not ("complete" or "failed");j++){await Task.Delay(250,token);status=await Read();}
        if(status=="complete")return;
        if(status=="failed")
        {
            string local=Path.Combine(data,"ResourceCache");
            var caches=new[]{Path.Combine(AppContext.BaseDirectory,"ResourceCache"),Path.Combine(install,@"runtime\launcher\gm")};
            foreach(string directory in caches.Where(Directory.Exists))
            {
                var complete=Directory.EnumerateFiles(directory,"complete.json",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint})
                    .Where(f=>Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f)))=="ResourceCache")
                    .Where(f=>File.Exists(Path.Combine(Path.GetDirectoryName(f)!,"equipment.sqlite"))).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if(complete==null)continue;
                string src=Path.GetDirectoryName(complete)!;
                string dest=Path.Combine(local,Path.GetFileName(src));
                if(!Directory.Exists(dest))
                {
                    log("正在准备本机装备、物品及试衣间索引…");
                    foreach(var file in new[]{"equipment.sqlite","stackables.sqlite","labels.json","complete.json"})
                        InstallFile(Path.Combine(src,file),Path.Combine(dest,file));
                }
                using var req=new HttpRequestMessage(HttpMethod.Post,"api/resource-progress/retry");
                req.Headers.Add("Origin",address.GetLeftPart(UriPartial.Authority));req.Headers.Add("X-GM-Request","1");
                req.Content=new StringContent("{}",Encoding.UTF8,"application/json");
                using var result=await http.SendAsync(req,token);
                for(int j=0;j<40;j++){await Task.Delay(300,token);status=await Read();if(status=="complete")return;if(status=="failed")break;}
            }
            log("资源索引不可用，物品检索和试衣间功能受限。");
        }
    }
    bool IdentifyWorkspace()
    {
        var ready=JsonNode.Parse(File.ReadAllText(Ready))!.AsObject();
        processId=ready["ProcessId"]!.GetValue<int>();
        ownsService=string.Equals(ready["DataDirectory"]!.GetValue<string>(),Path.GetDirectoryName(Editing),StringComparison.OrdinalIgnoreCase)
            && Process.GetProcessesByName("DNF100CN.Server").Any(p=>p.Id==processId&&Matches(p,ServiceExe));
        return ownsService;
    }
    internal async Task CloseUnfinishedAsync()
    {
        if(!File.Exists(Ready)||!IdentifyWorkspace())return;
        var cfg=LauncherSettings.Load(Settings,sandbox);
        if(!Path.GetFullPath(cfg.DataDirectory).Equals(Path.GetDirectoryName(Editing),StringComparison.OrdinalIgnoreCase))
            throw new IOException("副本目录不匹配，不能停止。");
        controller=new LauncherHost(cfg,Settings,"1.20");
        await CloseServer();
    }
    async Task CloseServer()
    {
        if(proxy!=null){await proxy.DisposeAsync();proxy=null;}
        if(controller==null)return;
        await controller.Gm.StopAsync();
        if(ownsService)
        {
            using var time=new CancellationTokenSource(TimeSpan.FromSeconds(70));
            var state=await controller.Server.InspectAsync(time.Token);
            if(state.IsRunning)
            {
                if(state.ProcessId!=processId||!Matches(Process.GetProcessById(processId),ServiceExe))
                    throw new IOException("工作区服务进程已改变，未执行停服或写回。");
                if(!editingStarted && state.ActiveConnections==0 && state.ReceiptMatches)
                {
                    // Startup failed before the editor was exposed. Only release this
                    // empty workspace service, never the game or live server.
                    controller.Server.RequestQuickStop();
                    while(Process.GetProcessesByName("DNF100CN.Server").Any(p=>Matches(p,ServiceExe)))
                        await Task.Delay(250,time.Token);
                }
                else
                {
                    var outcome=await controller.StopServerAsync(false,time.Token);
                    if(!outcome.Stopped||outcome.HasWarning)throw new IOException("未确认工作区正常停服。"+outcome.Message);
                }
            }
            if(Process.GetProcessesByName("DNF100CN.Server").Any(p=>Matches(p,ServiceExe)))
                throw new IOException("副本服务尚未退出，未执行写回。");
            ownsService=false;
        }
        await controller.DisposeAsync();
        controller=null;
    }
    public async Task FinishAsync(bool apply)
    {
        if(!finished)
        {
            log("正在关闭隔离服务并合入 SQLite 日志…");
            await CloseServer();
            await Snapshot(Editing,"已编辑",CancellationToken.None);
            finished=true;
            log("已独立保存 "+Relative(Sample));
        }
        if(!apply)return;
        string target=Path.GetDirectoryName(Original)!;
        using var guard=new FileStream(Path.Combine(target,"players.s9a1.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(Process.GetProcessesByName("Serve100.Host").Any(p=>Matches(p,Host)))throw new IOException("S9A1 仍在运行，不能写回。");
        using var time=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        string name="应用前备份-"+Guid.NewGuid().ToString("N")[..8];
        await Snapshot(Original,name,time.Token);
        if(Digest(Path.Combine(Archive,name,"players.sqlite3"))!=fingerprint)throw new IOException("编辑期间本服存档发生变化，拒绝覆盖。请保留已编辑副本。");
        log("正在用 S9A1 校验副本，失败时保留原档…");
        string folder="本服校验-"+Guid.NewGuid().ToString("N")[..8];
        await Snapshot(Sample,folder,time.Token);
        var ready=Path.Combine(Archive,folder,"players.sqlite3");
        await RunAsync(Host,server,time.Token,"--check-gm-copy",server,ready);
        using var source=Open(ready,false);
        using var dest=Open(Original,true);
        source.BackupDatabase(dest);
        using var command=dest.CreateCommand();command.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";command.ExecuteNonQuery();
        log("本服已更新，旧库备份在 "+Relative(Archive));
    }
    static SqliteConnection Open(string path,bool write)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=write?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();return db;
    }
    public async ValueTask DisposeAsync()=>await CloseServer();
}
