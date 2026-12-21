using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Diagnostics;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BatTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("START BAT in spaced directory: actual Generic Host and graceful stop",()=>StartStop(SmokeMode.Foundation));
        yield return("START BAT explicit counter test mode: separate database and actual reply",()=>StartStop(SmokeMode.Counter));
        yield return("START BAT shared boundary test mode: atomic module state and graceful stop",()=>StartStop(SmokeMode.SharedBoundary));
        yield return("START STOP BAT local PVF override and environment stop path release ports",()=>StartStop(SmokeMode.Foundation,layered:true));
        yield return("START BAT rejects unsafe counter ports and reused test database",UnsafeCounterConfiguration);
        yield return("BAT missing output and argument errors preserve nonzero exit",Failures);
        yield return("Root BAT absolute child entry from unrelated cwd: actual Next TEST STOP START and release",RootEntries);
        yield return("START STOP BAT long paths: native SQLite, counter transactions and restart recovery",LongNativeSqlite);
    }
    internal static Process Start(string bat,string arguments,string cwd,IReadOnlyDictionary<string,string>? environment=null)
    {
        var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe")
        {WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        // cmd parses its command tail itself; ArgumentList applies CRT escaping and
        // would turn embedded path quotes into literal backslash-quotes for cmd.
        info.Arguments="/d /c call \""+bat+"\" "+arguments;
        // The parent effective configuration is already captured into the isolated config file.
        // Parent machine ports/paths must not re-override this test's independent runtime.
        foreach(string key in info.Environment.Keys.Where(k=>k.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        if(environment!=null)foreach(var pair in environment)info.Environment[pair.Key]=pair.Value;
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start BAT");
    }
    private enum SmokeMode { Foundation, Counter, SharedBoundary }
    internal static void CopyHost(string root)
    {
        string configuration=Program.Build.Source.GetProperty("Configuration").GetString()!.ToLowerInvariant();
        // The BAT entry expects a release directory; its isolated fixture must contain the current tested build.
        string source=Path.Combine(Program.Root,"artifacts/bin/Serve100.Host",configuration),output=Path.Combine(root,"artifacts/bin/Serve100.Host/release");
        foreach(string file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {string target=Path.Combine(output,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
    }
    private static async Task StartStop(SmokeMode mode,bool layered=false)
    {
        bool counterEnabled=mode!=SmokeMode.Foundation,sharedBoundaryEnabled=mode==SmokeMode.SharedBoundary;
        string label=layered?"Effective configuration":mode==SmokeMode.Foundation?"Next":mode.ToString();
        string root=Path.Combine(Program.Work,label+" smoke with spaces"),cwd=Path.Combine(Program.Work,"unrelated cwd");Directory.CreateDirectory(cwd);
        string output=Path.Combine(root,"artifacts/bin/Serve100.Host/release");Directory.CreateDirectory(output);Directory.CreateDirectory(Path.Combine(root,"config"));
        CopyHost(root);
        foreach(string bat in new[]{"START_SERVER.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,bat),Path.Combine(root,bat));
        using var effective=EffectiveConfiguration.Load(Program.Root);
        var config=EffectiveJson(effective);
        config["Gameplay"]=new JsonObject {["LocalAccountEnabled"]=false}; // This existing suite exercises foundation/test-module startup.
        config["Server"]!["ChannelPort"]=0;config["Server"]!["GamePort"]=0;
        config["TestModules"]!["CounterEnabled"]=counterEnabled;
        config["TestModules"]!["SharedBoundaryEnabled"]=sharedBoundaryEnabled;
        config["Storage"]!["Database"]="runtime/data/foundation.db";
        config["Storage"]!["TestDatabase"]="runtime/test-modules/counter.db";
        config["Diagnostics"]!["Frames"]="runtime/logs/frames.jsonl";
        config["Lifecycle"]!["StopFile"]="runtime/stop.request";
        config["Resources"]!["Pvf"]=effective.PvfPath;config["Resources"]!["Probe"]=effective.PvfProbe;
        config["Resources"]!["ClientProfile"]=effective.ClientProfilePath ?? "";
        string stopPath=Path.Combine(root,"runtime/stop.request");Dictionary<string,string>? environment=null;
        if(layered)
        {
            // The checked-in/default resource can be absent while the local file is authoritative.
            config["Resources"]!["Pvf"]="missing default/Script.pvf";config["Resources"]!["Probe"]="missing/default-probe";
            config["Lifecycle"]!["StopFile"]="runtime/requests/server stop.request";
            File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
            { ["Resources"]=new JsonObject{["Pvf"]=effective.PvfPath,["Probe"]=effective.PvfProbe,["ClientProfile"]=effective.ClientProfilePath ?? ""},
              ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/local stop.request"} }.ToJsonString());
            environment=new(){["SERVE100_NEXT_Lifecycle__StopFile"]="runtime/requests/env stop.request"};
            stopPath=Path.Combine(root,"runtime/requests/env stop.request");
        }
        File.WriteAllText(Path.Combine(root,"config/server.json"),config.ToJsonString());
        var lines=new ConcurrentQueue<string>();using var process=Start(Path.Combine(root,"START_SERVER.bat"),"",cwd,environment);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();bool normal=false;
        try
        {
            var watch=Stopwatch.StartNew();
            while(!lines.Any(l=>l.Contains("FoundationReady",StringComparison.Ordinal)))
            {if(process.HasExited)throw new InvalidOperationException("Host exited early: "+await errors+string.Join('\n',lines));if(watch.Elapsed>TimeSpan.FromSeconds(90))throw new TimeoutException("Host readiness timed out");await Task.Delay(50);}
            int[] ports=lines.Select(l=> {try {using var d=JsonDocument.Parse(l);var state=d.RootElement.GetProperty("State");return state.TryGetProperty("Port",out var p)?p.GetInt32():0;}catch{return 0;}}).Where(p=>p!=0).ToArray();
            Check.Equal(2,ports.Length);
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                await client.ConnectAsync(IPAddress.Loopback,ports[1]);await client.SendAsync(ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"),SocketFlags.None);await Task.Delay(100);
                if(counterEnabled)
                {
                    var opened=await CounterTests.Exchange(client,new(77,0,0,0,0));Check.Equal((byte)1,opened.Status);
                    var added=await CounterTests.Exchange(client,new(77,1,1,0,40));Check.Equal((byte)2,added.Status);Check.Equal(40L,added.Value);Check.Equal(1UL,added.Revision);
                    if(sharedBoundaryEnabled)
                    {
                        var request=new AdjustmentRequest(77,2,1,7);
                        byte[] raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,AdjustmentPackets.Class,AdjustmentPackets.RequestOpcode,9,AdjustmentPackets.WriteRequest(request));
                        await CounterTests.Write(client,raw);
                        byte[] reply=new byte[61];int received=0;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        while(received<reply.Length)
                        {int count=await client.ReceiveAsync(reply.AsMemory(received),SocketFlags.None,timeout.Token);Check.True(count>0,"Unexpected adjustment reply EOF");received+=count;}
                        // Verify the complete frame independently before the normal DTO parser checks its fields.
                        Check.Equal((byte)0xFE,reply[0]);Check.Equal((ushort)0xFF04,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1)));
                        Check.Equal(61,BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(3)));Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(11)));
                        Check.Equal(47L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(29)));
                        Check.Equal(2UL,BinaryPrimitives.ReadUInt64LittleEndian(reply.AsSpan(37)));
                        Check.Equal(7L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(45)));Check.Equal(1L,BinaryPrimitives.ReadInt64LittleEndian(reply.AsSpan(53)));
                        var packet=PacketCodec.Decode(reply,TransportKind.Game,PacketDirection.ServerToClient);
                        var result=AdjustmentPackets.ReadReply(packet.Body);Check.Equal(77U,result.CounterId);Check.Equal(2UL,result.RequestId);
                        Check.Equal((byte)CounterStatus.Committed,result.Status);Check.Equal(47L,result.Value);Check.Equal(2UL,result.Revision);
                        Check.Equal(7L,result.TotalApplied);Check.Equal(1L,result.Operations);
                    }
                }
            }
            using(var stop=Start(Path.Combine(root,"STOP_SERVER.bat"),"",cwd,environment))
            {await stop.WaitForExitAsync();Check.Equal(0,stop.ExitCode);}
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));await capture;Check.Equal(0,process.ExitCode);Check.Equal("",await errors);
            Check.True(lines.Any(l=>l.Contains("ServerStopped",StringComparison.Ordinal)));
            Check.True(File.Exists(stopPath));
            if(layered)
            {
                Check.True(!File.Exists(Path.Combine(root,"runtime/stop.request")));
                Check.True(!File.Exists(Path.Combine(root,"runtime/requests/server stop.request")));
                Check.True(!File.Exists(Path.Combine(root,"runtime/requests/local stop.request")));
            }
            foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            Check.True(File.Exists(Path.Combine(root,"runtime/data/foundation.db")));
            Check.Equal(counterEnabled,File.Exists(Path.Combine(root,"runtime/test-modules/counter.db")));
            if(counterEnabled)
            {
                var store=new SqliteStateStore(Path.Combine(root,"runtime/test-modules/counter.db"));var saved=await store.ReadCounterAsync(77,default);
                Check.Equal(sharedBoundaryEnabled?47L:40L,saved!.Value);Check.Equal(sharedBoundaryEnabled?2L:1L,saved.Revision);
                if(sharedBoundaryEnabled)
                {
                    var adjustment=await store.ReadAdjustmentAsync(77,default);
                    Check.Equal(77U,adjustment.CounterId);Check.Equal(7L,adjustment.TotalApplied);Check.Equal(1L,adjustment.Operations);
                    Check.Equal(saved.Value,adjustment.LastCounterValue);Check.Equal(saved.Revision,adjustment.LastCounterRevision);
                    Check.True(lines.Any(l=>l.Contains("TestSharedBoundaryReady",StringComparison.Ordinal)));
                }
            }
            Check.True(File.ReadAllLines(Path.Combine(root,"runtime/logs/frames.jsonl")).Any(l=>l.Contains("Received",StringComparison.Ordinal)));
            if(sharedBoundaryEnabled)
            {
                var traces=File.ReadAllLines(Path.Combine(root,"runtime/logs/frames.jsonl")).Select(l=>JsonDocument.Parse(l)).ToArray();
                try
                {
                    Check.Equal(1,traces.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TestAdjustmentCommitted"));
                    Check.Equal(1,traces.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent" && d.RootElement.GetProperty("Opcode").GetInt32()==0xFF04 && d.RootElement.GetProperty("Length").GetInt32()==61));
                }
                finally{foreach(var trace in traces)trace.Dispose();}
            }
            normal=true;
        }
        finally
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stopPath)!);File.WriteAllText(stopPath,"stop");
            if(!process.HasExited){try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch(TimeoutException){process.Kill(entireProcessTree:true);}}
            await capture;await errors;File.WriteAllLines(Path.Combine(Program.Work,"bat-"+label+"-smoke-stdout.jsonl"),lines);
            File.WriteAllText(Path.Combine(Program.Work,"bat-"+label+"-smoke-result.json"),JsonSerializer.Serialize(new {NormalShutdown=normal,Root=root,Pid=process.Id,CounterEnabled=counterEnabled,SharedBoundaryEnabled=sharedBoundaryEnabled}));
        }
    }
    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines)
    {while(await reader.ReadLineAsync() is { } line)lines.Enqueue(line);}

    private static async Task RootEntries()
    {
        Check.True(OperatingSystem.IsWindows(),"Root BAT entry regression is a Windows native command boundary");
        string repository=Path.GetFullPath(Path.Combine(Program.Root,".."));
        string fixture=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"Next root "+Guid.NewGuid().ToString("N")));
        string next=Path.Combine(fixture,"Server"),commands=Path.Combine(fixture,"Tool","Commands"),cwd=Path.Combine(fixture,"unrelated cwd");
        string audit=Path.Combine(Program.Work,"root-entry-bat");Directory.CreateDirectory(audit);Directory.CreateDirectory(commands);Directory.CreateDirectory(cwd);Directory.CreateDirectory(Path.Combine(next,"config"));
        string host=Path.Combine(next,"artifacts/bin/Serve100.Host/release/Serve100.Host.dll");
        Check.True(host.Length<260 && fixture.Contains(' '),"This fixture isolates native relative BAT resolution from MAX_PATH");CopyHost(next);
        var dlls=Program.Build.HostOutputAssemblies.Select(assembly=>new{assembly.Project,Path=Path.Combine(next,"artifacts/bin/Serve100.Host/release",assembly.File),
            Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(next,"artifacts/bin/Serve100.Host/release",assembly.File))))}).ToArray();
        foreach(var dll in dlls)Check.Equal(Program.Build.HostOutputAssemblies.Single(assembly=>assembly.Project==dll.Project).Sha256,dll.Sha256);
        var bats=new List<object>();
        foreach(string bat in new[]{"TEST.bat","START.bat","STOP.bat","START_SERVER.bat","STOP_SERVER.bat","MANAGE.bat","LAUNCH_CLIENT.bat"})
        {string target=Path.Combine(commands,bat);File.Copy(Path.Combine(repository,"Tool","Commands",bat),target);bats.Add(new{Path=target,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))});}
        foreach(string bat in new[]{"TEST.bat","START_SERVER.bat","STOP_SERVER.bat","LAUNCH_CLIENT.bat"})
        {string target=Path.Combine(next,bat);File.Copy(Path.Combine(Program.Root,bat),target);bats.Add(new{Path=target,Sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))});}
        Directory.CreateDirectory(Path.Combine(next,"Tool"));
        File.Copy(Path.Combine(Program.Root,"Tool","Test-Source.ps1"),Path.Combine(next,"Tool","Test-Source.ps1"));
        Check.True(!Directory.Exists(Path.Combine(fixture,"Server","Serve100")) && !Directory.Exists(Path.Combine(fixture,"LegacyEntries")),"Only actual Next outputs and current entry BATs belong in this fixture");
        string stop=Path.GetFullPath("runtime/requests/root stop.request",next),database=Path.GetFullPath("runtime/data/root entry.db",next),trace=Path.GetFullPath("runtime/logs/root entry frames.jsonl",next);
        var config=new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0,["ReceiveQueueCapacity"]=1,["SendQueueCapacity"]=1,["SessionQueueCapacity"]=1},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=false},
            ["TestModules"]=new JsonObject{["CounterEnabled"]=false,["SharedBoundaryEnabled"]=false},
            ["Storage"]=new JsonObject{["Database"]="runtime/data/root entry.db",["TestDatabase"]="runtime/test-modules/unused.db"},
            ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/root entry frames.jsonl"},
            ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/requests/root stop.request"},
            ["Resources"]=new JsonObject{["Pvf"]="missing private resources/Script.pvf",["Probe"]="missing/private",["ClientProfile"]="missing private resources/profile.json"}
        };
        void SaveConfig()=>File.WriteAllText(Path.Combine(next,"config/server.json"),config.ToJsonString());
        var steps=new List<object>();bool normal=false;object? started=null;string? pvfSha=null;
        async Task<(int Exit,string Output,string Error)> Run(string name,string bat,string arguments="")
        {
            string absolute=Path.Combine(commands,bat);var result=await ExitWithOutput(absolute,arguments,cwd);
            string prefix=Path.Combine(audit,name);await File.WriteAllTextAsync(prefix+".stdout.log",result.Output);await File.WriteAllTextAsync(prefix+".stderr.log",result.Error);
            steps.Add(new{Name=name,Bat=absolute,Arguments=arguments,WorkingDirectory=cwd,result.Exit,
                Stdout=prefix+".stdout.log",StdoutSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.Output))),
                Stderr=prefix+".stderr.log",StderrSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.Error)))});return result;
        }
        try
        {
            // Invalid suite must reach the real child parser before BUILD is called.
            var test=await Run("test-invalid-suite","TEST.bat","--suite invalid");Check.Equal(2,test.Exit);Check.True(test.Error.Contains("Use TEST.bat",StringComparison.Ordinal));
            Check.Equal(2,(await Run("manage-test-invalid-suite","MANAGE.bat","Test --suite invalid")).Exit);
            Check.True(!Directory.Exists(Path.Combine(next,"artifacts/build")),"Invalid TEST arguments must not build");
            using(var channelLease=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            using(var gameLease=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                channelLease.Bind(new IPEndPoint(IPAddress.Loopback,0));gameLease.Bind(new IPEndPoint(IPAddress.Loopback,0));
                config["Server"]!["ChannelPort"]=((IPEndPoint)channelLease.LocalEndPoint!).Port;config["Server"]!["GamePort"]=((IPEndPoint)gameLease.LocalEndPoint!).Port;SaveConfig();
                foreach(var entry in new[]{("stop","STOP.bat",""),("stop-server","STOP_SERVER.bat",""),("manage-stop","MANAGE.bat","-Action Stop")})
                {
                    var result=await Run(entry.Item1,entry.Item2,entry.Item3);Check.Equal(0,result.Exit);Check.Equal("",result.Error);
                    using var requested=JsonDocument.Parse(result.Output);Check.Equal("StopRequested",requested.RootElement.GetProperty("Outcome").GetString());
                    string actualStop=Path.GetFullPath(requested.RootElement.GetProperty("Path").GetString()!);
                    Check.True(string.Equals(stop,actualStop,StringComparison.OrdinalIgnoreCase),"Root STOP must address the exact Next stop path: "+actualStop);Check.Equal("stop\n",File.ReadAllText(stop));
                    Check.True(!Directory.Exists(Path.Combine(next,"runtime/data")) && !Directory.Exists(Path.Combine(next,"runtime/logs")),"STOP must not initialize SQLite or diagnostics");
                    Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(next)),"STOP must not start a listener or publish readiness");
                }
            }
            config["Server"]!["ChannelPort"]=0;config["Server"]!["GamePort"]=0;
            config["Storage"]!["Database"]="runtime/data/failed start.db";SaveConfig();
            foreach(var entry in new[]{("start-missing-pvf","START.bat"),("start-server-missing-pvf","START_SERVER.bat")})
            {
                var result=await Run(entry.Item1,entry.Item2);Check.Equal(1,result.Exit);
                Check.True(result.Error.Contains("StartupOrShutdownFailed",StringComparison.Ordinal) && result.Error.Contains("missing private resources",StringComparison.Ordinal),"Root START must enter the actual Next Host and report its missing resource: "+result.Output+result.Error);
                Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(next)) && !result.Output.Contains("FoundationReady",StringComparison.Ordinal));
            }
            using var synthetic=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"SyntheticPvf.json")));var resource=synthetic.RootElement;
            Check.Equal("Synthetic",resource.GetProperty("Origin").GetString());byte[] raw=Convert.FromHexString(resource.GetProperty("RawHex").GetString()!);
            pvfSha=Convert.ToHexString(SHA256.HashData(raw));Check.Equal(resource.GetProperty("Sha256").GetString(),pvfSha);
            string pvf=Path.Combine(next,"resources/synthetic root entry.pvf");Directory.CreateDirectory(Path.GetDirectoryName(pvf)!);File.WriteAllBytes(pvf,raw);
            config["Storage"]!["Database"]="runtime/data/root entry.db";config["Resources"]!["Pvf"]=pvf;
            config["Resources"]!["Probe"]=resource.GetProperty("ResourcePath").GetString();config["Resources"]!["ClientProfile"]="";SaveConfig();
            var lines=new ConcurrentQueue<string>();using var process=Start(Path.Combine(commands,"START.bat"),"",cwd);
            Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();string stderr="";bool hostNormal=false;int[] ports=[];JsonElement? readySnapshot=null;
            try
            {
                var watch=Stopwatch.StartNew();
                while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
                {if(process.HasExited)throw new InvalidOperationException("Root START Host exited: "+await errors+string.Join('\n',lines));if(watch.Elapsed>TimeSpan.FromSeconds(30))throw new TimeoutException("Root START Host readiness timeout");await Task.Delay(25);}
                byte[] readyBytes=File.ReadAllBytes(ClientLaunchPreparation.ReadyPath(next));File.WriteAllBytes(Path.Combine(audit,"normal-start.ready.json"),readyBytes);
                using(var ready=JsonDocument.Parse(readyBytes))readySnapshot=ready.RootElement.Clone();
                var metadata=readySnapshot.Value;ports=[metadata.GetProperty("ChannelPort").GetInt32(),metadata.GetProperty("GamePort").GetInt32()];
                Check.True(ports.All(port=>port>0 && port!=7001 && port!=10019));Check.Equal(false,metadata.GetProperty("LocalEntry").GetBoolean());
                Check.True(string.Equals(Path.GetFullPath(host),Path.GetFullPath(metadata.GetProperty("HostPath").GetString()!),StringComparison.OrdinalIgnoreCase),"Readiness must identify the exact copied Next Host path");
                Check.Equal(Program.Build.HostOutputAssemblies.Single(a=>a.Project=="Serve100.Host").Sha256,metadata.GetProperty("HostSha256").GetString());
                using(var channel=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                using(var game=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                {
                    await channel.ConnectAsync(IPAddress.Loopback,ports[0]);await game.ConnectAsync(IPAddress.Loopback,ports[1]);
                    await CounterTests.Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,11,new byte[32]));
                    await CounterTests.Write(game,PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,4,7,[0,0]));
                    await Check.Eventually(()=>PendingTraces(trace)>=2);
                    Check.Equal(0,(await Run("normal-manage-stop","MANAGE.bat","Stop")).Exit);
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    foreach(var client in new[]{channel,game})try{Check.Equal(0,await client.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}
                }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));await capture;stderr=await errors;
                Check.Equal(0,process.ExitCode);Check.Equal("",stderr);Check.True(lines.Any(line=>line.Contains("ServerStopped",StringComparison.Ordinal)));
                foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
                Check.True(File.Exists(stop) && !File.Exists(ClientLaunchPreparation.ReadyPath(next)));AssertReleasedFile(database);AssertReleasedFile(trace);
                Check.True(!Directory.Exists(Path.Combine(next,"runtime/test-modules")),"Root foundation regression must not enable test gameplay modules");hostNormal=true;normal=true;
            }
            finally
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stop)!);File.WriteAllText(stop,"stop\n");
                if(!process.HasExited){try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
                await capture;stderr=await errors;File.WriteAllLines(Path.Combine(audit,"normal-start.stdout.jsonl"),lines);File.WriteAllText(Path.Combine(audit,"normal-start.stderr.log"),stderr);
                started=new{NormalShutdown=hostNormal,ProcessId=process.Id,ExitCode=process.ExitCode,Ports=ports,Ready=readySnapshot,
                    ReadyPath=Path.Combine(audit,"normal-start.ready.json"),
                    ReadySha256=File.Exists(Path.Combine(audit,"normal-start.ready.json"))?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.ready.json")))):null,
                    Stdout=Path.Combine(audit,"normal-start.stdout.jsonl"),StdoutSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.stdout.jsonl")))),
                    Stderr=Path.Combine(audit,"normal-start.stderr.log"),StderrSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audit,"normal-start.stderr.log"))))};
            }
        }
        finally
        {
            File.WriteAllText(Path.Combine(audit,"receipt.json"),JsonSerializer.Serialize(new{Schema=1,Build=Program.Build,NormalShutdown=normal,
                Mode="NativeRootEntrySyntheticResources",FixtureRoot=fixture,NextRoot=next,WorkingDirectory=cwd,EntryBats=bats,SyntheticPvfSha256=pvfSha,
                ActualHostOutputAssemblies=dlls,Steps=steps,Started=started,ClientUI="NOT_OBSERVED",Launcher="NOT_RUN",FixtureRetained=true},new JsonSerializerOptions{WriteIndented=true}));
        }
    }
    private static int PendingTraces(string path)
    {
        if(!File.Exists(path))return 0;
        using var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));int pending=0;
        while(reader.ReadLine() is {} line)if(line.Contains("\"Outcome\":\"PENDING\"",StringComparison.Ordinal))pending++;
        return pending;
    }

    private static async Task LongNativeSqlite()
    {
        Check.True(OperatingSystem.IsWindows(),"This BAT/native-module regression is a Windows boundary");
        string temporary=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"Serve100.Next-long-sqlite-"+Guid.NewGuid().ToString("N")));
        string root=Path.Combine(temporary,"host root with spaces"),cwd=Path.Combine(temporary,"unrelated cwd");
        const string hostRelative="artifacts/bin/Serve100.Host/release/Serve100.Host.dll";
        while(Path.GetFullPath(hostRelative,root).Length<=270)root=Path.Combine(root,"long path segment");
        string host=Path.GetFullPath(hostRelative,root);
        string rid=RuntimeInformation.ProcessArchitecture switch {Architecture.X64=>"win-x64",Architecture.X86=>"win-x86",Architecture.Arm64=>"win-arm64",_=>throw new PlatformNotSupportedException("SQLite BAT test requires a supported Windows architecture")};
        string native=Path.GetFullPath(Path.Combine(root,"artifacts/bin/Serve100.Host/release/runtimes",rid,"native/e_sqlite3.dll"));
        const string foundationRelative="runtime/data/long sqlite database with spaces/foundation.db";
        const string counterRelative="runtime/test-modules/long sqlite database with spaces/counter.db";
        string foundation=Path.GetFullPath(foundationRelative,root),counter=Path.GetFullPath(counterRelative,root);
        string stopPath=Path.Combine(root,"runtime/stop.request"),pvf=Path.Combine(root,"resources/synthetic resources with spaces/Script.pvf");
        bool successful=false;var passes=new List<object>();string? nativeSha=null,pvfSha=null;
        try
        {
            Check.True(host.Length>260 && native.Length>260 && foundation.Length>260 && counter.Length>260,"Host, native DLL and both real database paths must exceed 260 characters");
            Check.True(native.Contains(' ') && counter.Contains(' '),"The regression must combine spaces and long paths");
            Check.True(Path.Combine(root,"START_SERVER.bat").Length<260 && Path.Combine(root,"STOP_SERVER.bat").Length<260 && cwd.Length<260,"BAT discovery is separate from native/database long-path loading");
            Directory.CreateDirectory(Path.Combine(root,"config"));Directory.CreateDirectory(Path.GetDirectoryName(pvf)!);Directory.CreateDirectory(cwd);
            CopyHost(root);
            foreach(string bat in new[]{"START_SERVER.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,bat),Path.Combine(root,bat));
            Check.True(File.Exists(host) && File.Exists(native),"The copied long Host and SQLite native DLL must exist");
            nativeSha=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(native)));
            using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"SyntheticPvf.json")));
            var row=fixture.RootElement;Check.Equal("Synthetic",row.GetProperty("Origin").GetString());
            byte[] raw=Convert.FromHexString(row.GetProperty("RawHex").GetString()!);pvfSha=Convert.ToHexString(SHA256.HashData(raw));
            Check.Equal(row.GetProperty("Sha256").GetString(),pvfSha);File.WriteAllBytes(pvf,raw);
            string probe=row.GetProperty("ResourcePath").GetString()!,bodySha=row.GetProperty("BodySha256").GetString()!;
            File.WriteAllText(Path.Combine(root,"config/server.json"),new JsonObject
            {
                ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0},
                ["TestModules"]=new JsonObject{["CounterEnabled"]=true,["SharedBoundaryEnabled"]=false},
                ["Storage"]=new JsonObject{["Database"]=foundationRelative,["TestDatabase"]=counterRelative},
                ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl"},
                ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"},
                ["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=probe,["ClientProfile"]=""}
            }.ToJsonString());
            Check.True(!File.Exists(foundation) && !File.Exists(counter),"First startup must create new independent databases");
            for(int pass=1;pass<=2;pass++)
            {
                passes.Add(await LongNativePass(root,cwd,native,probe,bodySha,stopPath,pass));
                Check.True(File.Exists(foundation) && File.Exists(counter),"Successful startup must create both long-path SQLite files");
                var counters=new SqliteStateStore(counter);var saved=await counters.ReadCounterAsync(83,default);
                Check.Equal(pass==1?40L:37L,saved!.Value);Check.Equal((long)pass,saved.Revision);Check.Equal(pass==1?101L:102L,saved.LastRequestId);
                Check.Equal(pass==1?40:-3,saved.LastDelta);Check.Equal((long)pass,saved.Epoch);
                var state=new SqliteStateStore(foundation);
                if(pass==1)
                {
                    await state.WriteBatchAsync([new("long-first","42"),new("long-second","43")],default);
                    await Check.ThrowsAsync<SqliteException>(()=>state.WriteBatchAsync([new("rollback-first","not committed"),new("","invalid key")],default));
                }
                Check.Equal("42",await state.ReadAsync("long-first",default));Check.Equal("43",await state.ReadAsync("long-second",default));
                Check.Equal<string?>(null,await state.ReadAsync("rollback-first",default));
                AssertReleasedFile(foundation);AssertReleasedFile(counter);AssertReleasedFile(pvf);AssertReleasedFile(native);
                string frames=Path.Combine(root,"runtime/logs/frames.jsonl");AssertReleasedFile(frames);
                Check.Equal(pass,File.ReadLines(frames).Count(line=>line.Contains("TestCounterCommitted",StringComparison.Ordinal)));
                Check.True(!Directory.EnumerateFiles(Path.GetDirectoryName(counter)!,"*journal").Any(),"No open transaction journal remains after normal shutdown");
                passes.Add(new {Pass=pass,Foundation=PreserveLongDatabase(foundation,"foundation-"+pass),Counter=PreserveLongDatabase(counter,"counter-"+pass),
                    DurableValue=saved.Value,DurableRevision=saved.Revision,DurableRequest=saved.LastRequestId,OwnerEpoch=saved.Epoch,RollbackFirstPresent=false,ExclusiveFilesReleased=true});
            }
            Check.Equal(pvfSha,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pvf))));
            successful=true;
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(Program.Work,"long-native-sqlite-result.json"),JsonSerializer.Serialize(new
                {Successful=successful,Root=root,Cwd=cwd,HostPath=host,HostLength=host.Length,NativePath=native,NativeLength=native.Length,NativeSha256=nativeSha,
                    FoundationPath=foundation,FoundationLength=foundation.Length,CounterPath=counter,CounterLength=counter.Length,SyntheticPvfSha256=pvfSha,Passes=passes,ClientUI="NOT_OBSERVED"},new JsonSerializerOptions{WriteIndented=true}));
            if(successful && Directory.Exists(temporary))
            {
                string allowed=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(!temporary.StartsWith(allowed,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(temporary).StartsWith("Serve100.Next-long-sqlite-",StringComparison.Ordinal))
                    throw new InvalidOperationException("Refusing to delete a directory outside the owned long-path SQLite sandbox");
                Directory.Delete(temporary,recursive:true);
            }
        }
    }
    private static async Task<object> LongNativePass(string root,string cwd,string native,string probe,string probeSha,string stopPath,int pass)
    {
        string prefix=Path.Combine(Program.Work,"long-native-start-"+pass);var lines=new ConcurrentQueue<string>();
        using var process=Start(Path.Combine(root,"START_SERVER.bat"),"",cwd);Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();
        bool normal=false;int[] ports=[];(int Pid,string Path)? module=null;CounterReply? opened=null,committed=null;
        try
        {
            var watch=Stopwatch.StartNew();
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {if(process.HasExited)throw new InvalidOperationException("Long-path Host exited early: "+await errors+string.Join('\n',lines));if(watch.Elapsed>TimeSpan.FromSeconds(30))throw new TimeoutException("Long-path Host readiness timed out");await Task.Delay(25);}
            Check.True(lines.Any(line=>line.Contains("ResourceReady",StringComparison.Ordinal) && line.Contains(probe,StringComparison.Ordinal) && line.Contains(probeSha,StringComparison.Ordinal)),"Host must actually probe the independent synthetic resource before READY");
            var endpoints=new Dictionary<string,int>();
            foreach(string line in lines)
            {
                using var document=JsonDocument.Parse(line);
                if(document.RootElement.TryGetProperty("State",out var state) && state.TryGetProperty("Port",out var port))endpoints.Add(state.GetProperty("Transport").GetString()!,port.GetInt32());
            }
            Check.Equal(2,endpoints.Count);ports=[endpoints["Channel"],endpoints["Game"]];Check.True(ports.All(port=>port>0));
            await Check.Eventually(()=> {module=FindNativeHost(native);return module!=null;},"The running Host must load its own SQLite DLL from the actual long path");
            Check.True(module!.Value.Path.Length>260 && module.Value.Path.Contains(' '));
            using(var channel=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
            {
                using var connectTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await channel.ConnectAsync(IPAddress.Loopback,ports[0],connectTimeout.Token);await client.ConnectAsync(IPAddress.Loopback,ports[1],connectTimeout.Token);
                opened=await CounterTests.Exchange(client,new(83,0,0,0,0),(ushort)(10*pass));
                Check.Equal((byte)CounterStatus.Opened,opened.Status);Check.Equal(83U,opened.CounterId);Check.Equal(pass==1?0L:40L,opened.Value);Check.Equal(pass==1?0UL:1UL,opened.Revision);
                committed=await CounterTests.Exchange(client,new(83,1,pass==1?101UL:102UL,pass==1?0UL:1UL,pass==1?40:-3),(ushort)(10*pass+1));
                Check.Equal((byte)CounterStatus.Committed,committed.Status);Check.Equal(83U,committed.CounterId);Check.Equal(pass==1?101UL:102UL,committed.RequestId);
                Check.Equal(pass==1?40L:37L,committed.Value);Check.Equal((ulong)pass,committed.Revision);
            }
            Check.Equal(0,(await ExitWithOutput(Path.Combine(root,"STOP_SERVER.bat"),"",cwd)).Exit);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));await capture;Check.Equal(0,process.ExitCode);Check.Equal("",await errors);
            Check.True(lines.Any(line=>line.Contains("ServerStopped",StringComparison.Ordinal)));Check.Equal("stop\n",File.ReadAllText(stopPath));
            foreach(int port in ports){using var bound=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bound.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            normal=true;
            return new {Pass=pass,NormalShutdown=true,PortsReleased=true,Ports=ports,CmdPid=process.Id,HostPid=module.Value.Pid,LoadedNativePath=module.Value.Path,
                LoadedNativeLength=module.Value.Path.Length,Opened=opened,Committed=committed,Stdout=prefix+".stdout.jsonl",Stderr=prefix+".stderr.log"};
        }
        finally
        {
            if(!process.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stopPath)!);File.WriteAllText(stopPath,"stop");
                try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
                catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            }
            await capture;string stderr=await errors;await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines);await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            await File.WriteAllTextAsync(prefix+".json",JsonSerializer.Serialize(new {Pass=pass,NormalShutdown=normal,Root=root,CmdPid=process.Id,ExitCode=process.ExitCode,
                NativePath=native,HostPid=module?.Pid,LoadedNativePath=module?.Path,Ports=ports,Opened=opened,Committed=committed,Stdout=prefix+".stdout.jsonl",Stderr=prefix+".stderr.log"}));
        }
    }
    private static (int Pid,string Path)? FindNativeHost(string native)
    {
        var processes=Process.GetProcessesByName("dotnet");
        try
        {
            foreach(var process in processes)
            {
                try
                {
                    foreach(ProcessModule module in process.Modules)
                    {
                        string actual=NormalizeNativePath(module.FileName);
                        if(string.Equals(actual,native,StringComparison.OrdinalIgnoreCase))return(process.Id,actual);
                    }
                }
                catch(Win32Exception) { } // Unrelated processes may be inaccessible or exit during the readonly snapshot.
                catch(InvalidOperationException) { }
            }
            return null;
        }
        finally {foreach(var process in processes)process.Dispose();}
    }
    private static string NormalizeNativePath(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
        return Path.GetFullPath(path);
    }
    private static object PreserveLongDatabase(string path,string name)
    {
        byte[] raw=File.ReadAllBytes(path);Check.True(raw.Length>=16);Check.Bytes("SQLite format 3\0"u8.ToArray(),raw[..16]);
        string snapshot=Path.Combine(Program.Work,"long-native-databases",name+".db");Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);File.WriteAllBytes(snapshot,raw);
        return new {OriginalPath=path,OriginalLength=path.Length,Path=snapshot,Bytes=raw.Length,Sha256=Convert.ToHexString(SHA256.HashData(raw))};
    }
    private static void AssertReleasedFile(string path)
    {using var exclusive=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(exclusive.Length>0,"Released file must be nonempty: "+path);}
    internal static async Task<int> Exit(string bat,string args,string cwd,IReadOnlyDictionary<string,string>? environment=null)
        => (await ExitWithOutput(bat,args,cwd,environment)).Exit;
    internal static async Task<(int Exit,string Output,string Error)> ExitWithOutput(string bat,string args,string cwd,IReadOnlyDictionary<string,string>? environment=null)
    {
        using var process=Start(bat,args,cwd,environment);
        Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
        string stdout="",stderr="";bool completed=false;
        string prefix=Path.Combine(Program.Work,"bat-exits",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.GetDirectoryName(prefix)!);
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));completed=true;}
        finally
        {
            if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            stdout=await output;stderr=await error;
            await File.WriteAllTextAsync(prefix+".stdout.log",stdout);await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            await File.WriteAllTextAsync(prefix+".json",JsonSerializer.Serialize(new {Bat=bat,Arguments=args,WorkingDirectory=cwd,Completed=completed,
                ExitCode=process.ExitCode,Stdout=prefix+".stdout.log",Stderr=prefix+".stderr.log"}));
        }
        return(process.ExitCode,stdout,stderr);
    }
    private static JsonNode EffectiveJson(EffectiveConfiguration config)
    {
        var options=new JsonNodeOptions{PropertyNameCaseInsensitive=true};var root=new JsonObject(options);
        foreach(var pair in config.Settings.AsEnumerable().Where(p=>p.Value!=null))
        {
            string[] parts=pair.Key.Split(':');JsonObject node=root;
            foreach(string part in parts[..^1])
            {if(node[part] is not JsonObject)node[part]=new JsonObject(options);node=(JsonObject)node[part]!;}
            node[parts[^1]]=pair.Value;
        }
        return root;
    }
    private static async Task Failures()
    {
        string identity=Path.Combine(Program.Root,"artifacts/build/identity.json"),receipt=Path.Combine(AppContext.BaseDirectory,"build-verified.json");
        byte[]? beforeIdentity=File.Exists(identity)?File.ReadAllBytes(identity):null,beforeReceipt=File.Exists(receipt)?File.ReadAllBytes(receipt):null;
        string empty=Path.Combine(Program.Work,"missing build");Directory.CreateDirectory(empty);File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),Path.Combine(empty,"START_SERVER.bat"));
        File.Copy(Path.Combine(Program.Root,"STOP_SERVER.bat"),Path.Combine(empty,"STOP_SERVER.bat"));
        Check.Equal(1,await Exit(Path.Combine(empty,"START_SERVER.bat"),"",Program.Work));
        Check.Equal(1,await Exit(Path.Combine(empty,"STOP_SERVER.bat"),"",Program.Work));
        string invalid=Path.Combine(Program.Work,"invalid argument build");CopyHost(invalid);
        string invalidBat=Path.Combine(invalid,"START_SERVER.bat");File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),invalidBat);
        var rejected=await ExitWithOutput(invalidBat,"--invalid-argument",Program.Work);Check.Equal(1,rejected.Exit);
        using(var error=JsonDocument.Parse(rejected.Error))
        {
            Check.Equal("StartupOrShutdownFailed",error.RootElement.GetProperty("Outcome").GetString());
            Check.True(error.RootElement.GetProperty("Error").GetString()!.Contains("Supported arguments:",StringComparison.Ordinal),"The actual Host must reject the argument, not fail to find its DLL");
        }
        Check.True(await Exit(Path.Combine(Program.Root,"BUILD.bat"),"--not-a-valid-build-option",Program.Work)!=0);
        if(beforeIdentity!=null)Check.Bytes(beforeIdentity,File.ReadAllBytes(identity));
        if(beforeReceipt!=null)Check.Bytes(beforeReceipt,File.ReadAllBytes(receipt));
        // Invalid test args exit before running tests: verifies TEST.bat without recursive test execution.
        Check.Equal(2,await Exit(Path.Combine(Program.Root,"TEST.bat"),"--invalid-argument",Program.Work));
    }
    private static async Task UnsafeCounterConfiguration()
    {
        foreach(string scenario in new[]{"fixed ports","shared database","external database"})
        {
            string root=Path.Combine(Program.Work,"unsafe counter "+scenario);Directory.CreateDirectory(Path.Combine(root,"config"));
            using var effective=EffectiveConfiguration.Load(Program.Root);var config=EffectiveJson(effective);
            config["Gameplay"]=new JsonObject {["LocalAccountEnabled"]=false};
            config["TestModules"]!["CounterEnabled"]=true;
            config["TestModules"]!["SharedBoundaryEnabled"]=false;
            config["Storage"]!["Database"]="runtime/data/foundation.db";config["Storage"]!["TestDatabase"]="runtime/test-modules/counter.db";
            config["Diagnostics"]!["Frames"]="runtime/logs/frames.jsonl";config["Lifecycle"]!["StopFile"]="runtime/stop.request";
            if(scenario=="fixed ports"){config["Server"]!["ChannelPort"]=17001;config["Server"]!["GamePort"]=20019;}
            if(scenario!="fixed ports") {config["Server"]!["ChannelPort"]=0;config["Server"]!["GamePort"]=0;}
            if(scenario=="shared database")config["Storage"]!["TestDatabase"]=config["Storage"]!["Database"]!.GetValue<string>();
            if(scenario=="external database")config["Storage"]!["TestDatabase"]="../forbidden.db";
            File.WriteAllText(Path.Combine(root,"config/server.json"),config.ToJsonString());
            CopyHost(root);string bat=Path.Combine(root,"START_SERVER.bat");File.Copy(Path.Combine(Program.Root,"START_SERVER.bat"),bat);
            var rejected=await ExitWithOutput(bat,"",Program.Work);Check.Equal(1,rejected.Exit);
            string expected=scenario switch
            {
                "fixed ports"=>"Test counter requires independent OS-assigned loopback ports",
                "shared database"=>"Test counter database must be separate and under Next/runtime/test-modules",
                _=>"Storage:TestDatabase must be under Next/runtime"
            };
            using(var error=JsonDocument.Parse(rejected.Error))
            {
                Check.Equal("StartupOrShutdownFailed",error.RootElement.GetProperty("Outcome").GetString());
                Check.True(error.RootElement.GetProperty("Error").GetString()!.Contains(expected,StringComparison.Ordinal),"The actual Host must reject "+scenario+", not fail to find its DLL");
            }
            Check.True(!Directory.Exists(Path.Combine(root,"runtime")),"Invalid mode config must fail before database/output initialization");
        }
    }
}
