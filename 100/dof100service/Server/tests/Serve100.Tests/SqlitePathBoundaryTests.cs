using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SqlitePathBoundaryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Windows SQLite journal boundary 251-260: actual apphost and BAT commit rollback reconnect and stop",Matrix);
    }

    private static async Task Matrix()
    {
        Check.True(OperatingSystem.IsWindows(),"This regression covers Windows apphost and SQLite sidecar paths");
        string temporary=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"NextSqliteBoundary-"+Guid.NewGuid().ToString("N")));
        string binaries=Path.Combine(temporary,"binaries with spaces"),cwd=Path.Combine(temporary,"unrelated cwd");
        string output=Path.GetFullPath(Path.Combine(binaries,"artifacts/bin/Serve100.Host/release"));
        string exe=Path.Combine(output,"Serve100.Host.exe"),dll=Path.Combine(output,"Serve100.Host.dll");
        string rid=RuntimeInformation.ProcessArchitecture switch
        {Architecture.X64=>"win-x64",Architecture.X86=>"win-x86",Architecture.Arm64=>"win-arm64",_=>throw new PlatformNotSupportedException("Unsupported Windows SQLite architecture")};
        string native=Path.GetFullPath(Path.Combine(output,"runtimes",rid,"native/e_sqlite3.dll"));
        string receipts=Path.Combine(Program.Work,"sqlite-journal-boundary");Directory.CreateDirectory(receipts);
        var results=new List<object>();bool successful=false;var elapsed=Stopwatch.StartNew();
        // The generic runner's timeout does not cancel its underlying task. Reserve
        // thirty seconds here to join this case's owned processes before that limit.
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            budget.Token.ThrowIfCancellationRequested();Directory.CreateDirectory(cwd);BatTests.CopyHost(binaries);budget.Token.ThrowIfCancellationRequested();
            foreach(string bat in new[]{"START_SERVER.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,bat),Path.Combine(binaries,bat));
            Check.True(Path.Combine(binaries,"START_SERVER.bat").Length<260 && Path.Combine(binaries,"STOP_SERVER.bat").Length<260,"This test isolates database sidecars from CMD's BAT discovery limit");
            using var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(Program.Fixtures,"SyntheticPvf.json")));
            var resource=fixture.RootElement;Check.Equal("Synthetic",resource.GetProperty("Origin").GetString());
            byte[] raw=Convert.FromHexString(resource.GetProperty("RawHex").GetString()!);
            Check.Equal(resource.GetProperty("Sha256").GetString(),Hash(raw));
            string probe=resource.GetProperty("ResourcePath").GetString()!,probeSha=resource.GetProperty("BodySha256").GetString()!;
            string exeSha=Hash(File.ReadAllBytes(exe)),dllSha=Hash(File.ReadAllBytes(dll)),nativeSha=Hash(File.ReadAllBytes(native));
            foreach(bool apphost in new[]{true,false})
            foreach(int length in Enumerable.Range(251,10))
            {
                budget.Token.ThrowIfCancellationRequested();
                string entry=apphost?"AppHost":"DotnetBat",root=Path.Combine(temporary,entry+" "+length);
                string main=ExactDatabase(root,"runtime/data",length),counter=ExactDatabase(root,"runtime/test-modules",length);
                string pvf=Path.Combine(root,"resources/synthetic.pvf");Directory.CreateDirectory(Path.GetDirectoryName(pvf)!);File.WriteAllBytes(pvf,raw);
                Directory.CreateDirectory(Path.Combine(root,"config"));
                File.WriteAllText(Path.Combine(root,"config/server.json"),new JsonObject
                {
                    ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0},
                    ["TestModules"]=new JsonObject{["CounterEnabled"]=true,["SharedBoundaryEnabled"]=false},
                    ["Storage"]=new JsonObject{["Database"]=Path.GetRelativePath(root,main),["TestDatabase"]=Path.GetRelativePath(root,counter)},
                    ["Diagnostics"]=new JsonObject{["Frames"]="runtime/logs/frames.jsonl"},
                    ["Lifecycle"]=new JsonObject{["StopFile"]="runtime/stop.request"},
                    ["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=probe,["ClientProfile"]=""}
                }.ToJsonString());
                Check.True(!File.Exists(main) && !File.Exists(counter),"Each entry and length must start with fresh independent databases");
                results.Add(await Run(apphost,binaries,cwd,root,exe,dll,native,exeSha,dllSha,nativeSha,main,counter,pvf,probe,probeSha,receipts,budget.Token));
            }
            Check.Equal(20,results.Count);successful=true;
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(receipts,"result.json"),JsonSerializer.Serialize(new
                {Successful=successful,Build=Program.Build,TemporaryRoot=temporary,Milliseconds=elapsed.ElapsedMilliseconds,ExecutionBudgetSeconds=90,BudgetExpired=budget.IsCancellationRequested,
                    ExpectedEntries=2,ExpectedLengths=Enumerable.Range(251,10),Results=results,ClientUI="NOT_OBSERVED"},new JsonSerializerOptions{WriteIndented=true}));
            if(successful)
            {
                string allowed=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if(!temporary.StartsWith(allowed,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(temporary).StartsWith("NextSqliteBoundary-",StringComparison.Ordinal))
                    throw new InvalidOperationException("Refusing to delete a directory outside the owned SQLite boundary sandbox");
                Directory.Delete(temporary,recursive:true);
            }
        }
    }

    private static async Task<object> Run(bool apphost,string binaries,string cwd,string root,string exe,string dll,string native,
        string exeSha,string dllSha,string nativeSha,string main,string counter,string pvf,string probe,string probeSha,string receipts,CancellationToken budget)
    {
        string prefix=Path.Combine(receipts,(apphost?"apphost-":"bat-")+main.Length);
        string stopPath=Path.Combine(root,"runtime/stop.request"),frames=Path.Combine(root,"runtime/logs/frames.jsonl");
        budget.ThrowIfCancellationRequested();var lines=new ConcurrentQueue<string>();using var process=Start(apphost,binaries,exe,root,cwd,false);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();
        var result=new Dictionary<string,object?>
        {
            ["Entry"]=apphost?"Serve100.Host.exe":"START_SERVER.bat -> dotnet Serve100.Host.dll",["Root"]=root,["WorkingDirectory"]=cwd,
            ["LauncherPid"]=process.Id,["HostExe"]=exe,["HostExeSha256"]=exeSha,["HostDll"]=dll,["HostDllSha256"]=dllSha,
            ["NativeDll"]=native,["NativeDllSha256"]=nativeSha,["FoundationPath"]=main,["FoundationLength"]=main.Length,
            ["CounterPath"]=counter,["CounterLength"]=counter.Length,["JournalLength"]=main.Length+"-journal".Length,
            ["Stdout"]=prefix+".stdout.jsonl",["Stderr"]=prefix+".stderr.log",["NormalShutdown"]=false
        };
        try
        {
            var watch=Stopwatch.StartNew();
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {
                budget.ThrowIfCancellationRequested();
                if(process.HasExited)throw new InvalidOperationException("SQLite boundary Host exited early: "+await errors+string.Join('\n',lines));
                if(watch.Elapsed>TimeSpan.FromSeconds(15))throw new TimeoutException("SQLite boundary Host readiness timed out");
                await Task.Delay(20,budget);
            }
            Check.True(lines.Any(line=>line.Contains("ResourceReady",StringComparison.Ordinal) && line.Contains(probe,StringComparison.Ordinal) && line.Contains(probeSha,StringComparison.Ordinal)),"Actual Host must read the independent synthetic PVF before readiness");
            Check.Equal(1L,Scalar(main,"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='foundation_state'",budget));
            result["FoundationSchemaCreatedByHost"]=true;
            var endpoints=new Dictionary<string,int>();
            foreach(string line in lines)
            {
                using var document=JsonDocument.Parse(line);
                if(document.RootElement.TryGetProperty("State",out var state) && state.TryGetProperty("Port",out var port))endpoints.Add(state.GetProperty("Transport").GetString()!,port.GetInt32());
            }
            Check.Equal(2,endpoints.Count);int[] ports=[endpoints["Channel"],endpoints["Game"]];Check.True(ports.All(port=>port>0));result["Ports"]=ports;
            (int Pid,string Native,string Executable)? loaded=null;
            await Check.Eventually(()=>{budget.ThrowIfCancellationRequested();loaded=FindHost(apphost,process,native);return loaded!=null;},"Actual Host must load the copied native SQLite module");
            result["HostPid"]=loaded!.Value.Pid;result["LoadedNativePath"]=loaded.Value.Native;result["LoadedExecutablePath"]=loaded.Value.Executable;
            if(apphost){Check.Equal(process.Id,loaded.Value.Pid);Check.Equal(Path.GetFullPath(exe),loaded.Value.Executable);}
            else Check.Equal("dotnet.exe",Path.GetFileName(loaded.Value.Executable).ToLowerInvariant());
            using var channel=await Connect(ports[0],budget);
            using(var client=await Connect(ports[1],budget))
            {
                Reply(await Exchange(client,new(84,0,0,0,0),1,budget),CounterStatus.Opened,0,0);
                Reply(await Exchange(client,new(84,1,101,0,40),2,budget),CounterStatus.Committed,40,1);
                var committed=ReadCounter(counter,budget);result["FirstCommit"]=committed;
                Check.Equal(40L,committed.Value);Check.Equal(1L,committed.Revision);Check.Equal(101L,committed.Request);
                Check.Equal(40,committed.Delta);Check.Equal(1L,committed.Epoch);Check.Equal(1L,committed.Receipts);
                Reply(await Exchange(client,new(84,1,102,1,101),3,budget),CounterStatus.Invalid,40,1);Check.Equal(committed,ReadCounter(counter,budget));
                Reply(await Exchange(client,new(84,1,102,2,7),4,budget),CounterStatus.RevisionConflict,40,1);Check.Equal(committed,ReadCounter(counter,budget));
                // The failure occurs inside this actual Host after its state UPDATE, before receipt INSERT commits.
                const string trigger="CREATE TRIGGER boundary_rollback BEFORE INSERT ON test_counter_commits WHEN NEW.request_id=102 BEGIN SELECT RAISE(ABORT,'boundary rollback'); END;";
                Sql(counter,trigger,budget);result["InjectedRollbackSql"]=trigger;
                Check.Equal(1L,Scalar(counter,"SELECT count(*) FROM sqlite_master WHERE type='trigger' AND name='boundary_rollback'",budget));
                var failed=await Exchange(client,new(84,1,102,1,7),5,budget);Reply(failed,CounterStatus.PersistenceFailure,40,1);Check.Equal(102UL,failed.RequestId);
                Check.Equal(committed,ReadCounter(counter,budget));result["FailedTransactionReply"]=failed;result["AfterRollback"]=ReadCounter(counter,budget);
                Reply(await Exchange(client,new(84,1,101,0,40),6,budget),CounterStatus.Duplicate,40,1);
                Sql(counter,"DROP TRIGGER boundary_rollback;",budget);
            }
            using(var reconnected=await Connect(ports[1],budget))
            {
                var restored=await Exchange(reconnected,new(84,0,0,0,0),7,budget);Reply(restored,CounterStatus.Opened,40,1);result["Restored"]=restored;
                Reply(await Exchange(reconnected,new(84,1,102,1,-3),8,budget),CounterStatus.Committed,37,2);
                Reply(await Exchange(reconnected,new(84,1,102,1,-3),9,budget),CounterStatus.Duplicate,37,2);
            }
            var final=ReadCounter(counter,budget);result["FinalCounter"]=final;
            Check.Equal(37L,final.Value);Check.Equal(2L,final.Revision);Check.Equal(102L,final.Request);
            Check.Equal(-3,final.Delta);Check.Equal(2L,final.Epoch);Check.Equal(2L,final.Receipts);
            budget.ThrowIfCancellationRequested();using(var stop=Start(apphost,binaries,exe,root,cwd,true))
            {
                Task<string> stopOutput=stop.StandardOutput.ReadToEndAsync(),stopErrors=stop.StandardError.ReadToEndAsync();
                try{await stop.WaitForExitAsync(budget).WaitAsync(TimeSpan.FromSeconds(10));}
                finally{if(!stop.HasExited){stop.Kill(entireProcessTree:true);await stop.WaitForExitAsync();}await stopOutput;await stopErrors;}
                string output=await stopOutput,error=await stopErrors;
                await File.WriteAllTextAsync(prefix+".stop.stdout.log",output);await File.WriteAllTextAsync(prefix+".stop.stderr.log",error);
                result["StopPid"]=stop.Id;result["StopExitCode"]=stop.ExitCode;Check.Equal(0,stop.ExitCode);Check.Equal("",error);Check.True(output.Contains("StopRequested",StringComparison.Ordinal));
            }
            budget.ThrowIfCancellationRequested();await process.WaitForExitAsync(budget).WaitAsync(TimeSpan.FromSeconds(15));await capture;Check.Equal(0,process.ExitCode);Check.Equal("",await errors);
            Check.True(lines.Any(line=>line.Contains("ServerStopped",StringComparison.Ordinal)));Check.Equal("stop\n",File.ReadAllText(stopPath));
            foreach(int port in ports){using var bound=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bound.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using(var end=CancellationTokenSource.CreateLinkedTokenSource(budget)){end.CancelAfter(TimeSpan.FromSeconds(5));byte[] one=new byte[1];Check.Equal(0,await channel.ReceiveAsync(one,SocketFlags.None,end.Token));}
            Check.Equal(1,File.ReadLines(frames).Count(line=>line.Contains("TestCounterPersistenceFailure",StringComparison.Ordinal) && line.Contains("phase=Prepare",StringComparison.Ordinal)));
            Check.Equal(2,File.ReadLines(frames).Count(line=>line.Contains("TestCounterCommitted",StringComparison.Ordinal)));
            using(var trace=JsonDocument.Parse(File.ReadLines(frames).Single(line=>line.Contains("TestCounterPersistenceFailure",StringComparison.Ordinal))))
                Check.Bytes(CounterTests.Frame(new(84,1,102,1,7),5),Convert.FromHexString(trace.RootElement.GetProperty("RawHex").GetString()!));
            Check.Equal(9,File.ReadLines(frames).Count(line=>{using var trace=JsonDocument.Parse(line);return trace.RootElement.GetProperty("Outcome").GetString()=="Sent";}));
            File.Copy(frames,prefix+".frames.jsonl");
            result["Frames"]=prefix+".frames.jsonl";result["FramesSha256"]=Hash(File.ReadAllBytes(frames));
            // Supplementary foundation API checks run in Tests; actual apphost transaction/rollback is proven above through TCP.
            budget.ThrowIfCancellationRequested();var foundation=new SqliteStateStore(main);
            await foundation.WriteBatchAsync([new("boundary-first","42"),new("boundary-second","43")],budget);
            await Check.ThrowsAsync<SqliteException>(()=>foundation.WriteBatchAsync([new("rollback-first","absent"),new("","invalid key")],budget));
            Check.Equal("42",await foundation.ReadAsync("boundary-first",budget));Check.Equal("43",await foundation.ReadAsync("boundary-second",budget));Check.Equal<string?>(null,await foundation.ReadAsync("rollback-first",budget));
            result["SupplementalFoundationChecksEntry"]=Environment.ProcessPath;result["SupplementalFoundationRollbackPassed"]=true;
            budget.ThrowIfCancellationRequested();foreach(string path in new[]{main,counter,pvf,frames}){using var exclusive=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(exclusive.Length>0);}
            foreach(string path in new[]{main,counter})Check.True(!File.Exists(path+"-journal"),"No transaction journal remains after normal shutdown");
            result["FoundationSnapshot"]=Snapshot(main,prefix+".foundation.db");result["CounterSnapshot"]=Snapshot(counter,prefix+".counter.db");
            result["PortsReleased"]=true;result["FilesReleased"]=true;result["NormalShutdown"]=true;return result;
        }
        catch(Exception ex){result["Error"]=ex.ToString();throw;}
        finally
        {
            if(!process.HasExited)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(stopPath)!);File.WriteAllText(stopPath,"stop");
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch(Exception ex) when(ex is TimeoutException or IOException or UnauthorizedAccessException){result["CleanupStopRequestError"]=ex.ToString();}
                finally{if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
            }
            await capture;await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines);await File.WriteAllTextAsync(prefix+".stderr.log",await errors);
            result["ExitCode"]=process.ExitCode;await File.WriteAllTextAsync(prefix+".json",JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
        }
    }

    private static Process Start(bool apphost,string binaries,string exe,string root,string cwd,bool stop)
    {
        if(!apphost)return BatTests.Start(Path.Combine(binaries,stop?"STOP_SERVER.bat":"START_SERVER.bat"),"--root \""+root+"\"",cwd);
        var info=new ProcessStartInfo(exe){WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add("--root");info.ArgumentList.Add(root);if(stop)info.ArgumentList.Add("--request-stop");
        foreach(string key in info.Environment.Keys.Where(key=>key.StartsWith(EffectiveConfiguration.EnvironmentPrefix,StringComparison.OrdinalIgnoreCase)).ToArray())info.Environment.Remove(key);
        return Process.Start(info) ?? throw new InvalidOperationException("Cannot start the isolated Host apphost");
    }
    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines)
    {while(await reader.ReadLineAsync() is { } line)lines.Enqueue(line);}
    private static string ExactDatabase(string root,string relative,int length)
    {
        string directory=Path.GetFullPath(relative,root);int count=length-directory.Length-1-3;
        Check.True(count>0 && count+3<=255,"The owned database filename must fit one component and have the requested absolute length");
        string path=Path.Combine(directory,new string('x',count)+".db");Check.Equal(length,path.Length);Check.True(path.Contains(' '));return path;
    }
    private static async Task<Socket> Connect(int port,CancellationToken budget)
    {
        var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(budget);timeout.CancelAfter(TimeSpan.FromSeconds(10));await client.ConnectAsync(IPAddress.Loopback,port,timeout.Token);return client;}
        catch{client.Dispose();throw;}
    }
    private static void Reply(CounterReply reply,CounterStatus status,long value,ulong revision)
    {Check.Equal(84U,reply.CounterId);Check.Equal((byte)status,reply.Status);Check.Equal(value,reply.Value);Check.Equal(revision,reply.Revision);}
    private static async Task<CounterReply> Exchange(Socket client,CounterRequest request,ushort sequence,CancellationToken budget)
    {
        budget.ThrowIfCancellationRequested();
        // Existing helper owns a ten-second reply timeout; join it before checking
        // the total budget, so cancellation cannot leave an abandoned receive task.
        var reply=await CounterTests.Exchange(client,request,sequence);budget.ThrowIfCancellationRequested();return reply;
    }
    private sealed record DurableCounter(long Value,long Revision,long Request,int Delta,long Epoch,string Owner,long Receipts);
    private static DurableCounter ReadCounter(string path,CancellationToken budget)
    {
        budget.ThrowIfCancellationRequested();using var db=Open(path);using var command=db.CreateCommand();
        command.CommandText="SELECT value,revision,last_request,last_delta,epoch,owner,(SELECT count(*) FROM test_counter_commits) FROM test_counter_state WHERE id=84";
        using var reader=command.ExecuteReader();Check.True(reader.Read());budget.ThrowIfCancellationRequested();
        return new(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetInt32(3),reader.GetInt64(4),reader.GetString(5),reader.GetInt64(6));
    }
    private static SqliteConnection Open(string path)
    {
        // Independent observer/trigger connection: do not borrow the production path conversion under test.
        string absolute=Path.GetFullPath(path),extended=absolute.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+absolute[2..]:@"\\?\"+absolute;
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=extended,Pooling=false,ForeignKeys=true}.ToString());
        db.DefaultTimeout=2;try{db.Open();return db;}catch{db.Dispose();throw;}
    }
    private static long Scalar(string path,string sql,CancellationToken budget)
    {budget.ThrowIfCancellationRequested();using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;long value=(long)command.ExecuteScalar()!;budget.ThrowIfCancellationRequested();return value;}
    private static void Sql(string path,string sql,CancellationToken budget)
    {budget.ThrowIfCancellationRequested();using var db=Open(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();budget.ThrowIfCancellationRequested();}
    private static object Snapshot(string path,string target)
    {
        byte[] bytes=File.ReadAllBytes(path);Check.True(bytes.Length>=16);Check.Bytes("SQLite format 3\0"u8.ToArray(),bytes[..16]);File.WriteAllBytes(target,bytes);
        return new {OriginalPath=path,OriginalLength=path.Length,Path=target,Bytes=bytes.Length,Sha256=Hash(bytes)};
    }
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static (int Pid,string Native,string Executable)? FindHost(bool apphost,Process launcher,string native)
    {
        Process[] processes=apphost?[Process.GetProcessById(launcher.Id)]:Process.GetProcessesByName("dotnet");
        try
        {
            foreach(var process in processes)
            {
                try
                {
                    foreach(ProcessModule module in process.Modules)
                        if(string.Equals(Normalize(module.FileName),native,StringComparison.OrdinalIgnoreCase))
                            return(process.Id,Normalize(module.FileName),Normalize(process.MainModule!.FileName));
                }
                catch(Win32Exception){ } // Readonly observation of unrelated dotnet processes may race their exit.
                catch(InvalidOperationException){ }
            }
            return null;
        }
        finally{foreach(var process in processes)process.Dispose();}
    }
    private static string Normalize(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
        return Path.GetFullPath(path);
    }
}
