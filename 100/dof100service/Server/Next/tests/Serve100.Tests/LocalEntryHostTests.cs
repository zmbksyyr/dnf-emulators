using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>Full-only external resource and independent Generic Host process verification. No client UI is launched.</summary>
internal static class LocalEntryHostTests
{
    // Independent synthetic reference fields. Full still reads actual PVF and
    // starts a real Host; original capture correspondence stays in external tests.
    // Reference sequence/CRC differ from each live request. Headers, reserved
    // bytes and bodies are checked independently of the production writer.
    private static readonly byte[] SyntheticSceneIndexFrame=ProtocolTests.Sample("synthetic_S2C_scene_index.bin");
    private static readonly byte[] SyntheticSceneCompleteFrame=ProtocolTests.Sample("synthetic_S2C_scene_complete.bin");
    private static readonly byte[] SyntheticActorDisplayFrame=ProtocolTests.Sample("synthetic_S2C_actor_remove.bin");
    private static readonly byte[] SyntheticQuestBody=ProtocolTests.Sample("synthetic_C2S_quest.bin")[13..];
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Local entry actual PVF templates and spaced START STOP BAT TCP restart recovery",ActualResourcesAndHost);
    }
    private static async Task ActualResourcesAndHost()
    {
        Check.True(OperatingSystem.IsWindows(),"Full BAT integration is a Windows entry; portable excludes this case");
        using var effective=EffectiveConfiguration.Load(Program.Root);
        string pvf=effective.PvfPath,profile=effective.ClientProfilePath
            ?? throw new InvalidOperationException("Full local entry requires explicit external Resources:ClientProfile");
        string configuredScript=effective.Settings["Gameplay:ChannelScript"]
            ?? throw new InvalidOperationException("Full local entry requires external Gameplay:ChannelScript");
        if(string.IsNullOrWhiteSpace(configuredScript))throw new InvalidOperationException("Full local entry external Gameplay:ChannelScript is empty");
        string channelScript=Path.GetFullPath(configuredScript,Program.Root);
        Check.True(File.Exists(pvf) && File.Exists(profile) && File.Exists(channelScript),"Full inputs must exist; synthetic data cannot replace missing external PVF/profile/channel script");
        var inputs=new[]{pvf,profile,channelScript}.Select(path=>new InputIdentity(path,new FileInfo(path).Length,Hash(path))).ToArray();
        byte[] boundedScript=LocalEntryModule.ReadChannelScript(channelScript);Check.True(boundedScript.Length>0);
        using var resources=new PvfResourceProvider(pvf,profile);
        var resourceProbe=resources.Probe(effective.PvfProbe);
        var templates=new LocalCharacterTemplates(resources);int prepared=templates.Prepare();
        var template=templates.Get(0) ?? throw new InvalidDataException("Actual matching PVF has no job0 template");
        var characterIndex=resources.ReadIndex("character",1024*1024);
        byte[] indexRaw=resources.Read(characterIndex.SourcePath,1024*1024);
        string list=resources.ReadText(characterIndex.SourcePath,1024*1024);
        var independentIndex=new Dictionary<long,string>();
        bool fullPaths=characterIndex.SourcePath.Equals("list/character.lst",StringComparison.OrdinalIgnoreCase);
        foreach(Match row in Regex.Matches(list,@"(-?\d+)\s+`([^`\r\n]+)`"))
        {
            long id=long.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            string path=row.Groups[2].Value.Replace('\\','/');
            if(!fullPaths && !path.StartsWith("character/",StringComparison.OrdinalIgnoreCase))path="character/"+path;
            independentIndex.TryAdd(id,path);
        }
        Check.Equal(independentIndex.Count,characterIndex.Entries.Count);
        foreach(var row in independentIndex)Check.Equal(row.Value,characterIndex.Entries[row.Key]);
        var tree=new List<object>();
        foreach(var row in characterIndex.Entries.OrderBy(row=>row.Key))
        {
            if(row.Key is <0 or >15)continue;byte job=checked((byte)row.Key);
            string path=row.Value;
            string text=resources.ReadText(path,1024*1024);byte[] raw=resources.Read(path,1024*1024);
            string sourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
            Check.Equal(sourceHash,templates.Get(job)!.SourceHash);
            tree.Add(new{Job=job,Path=path,RawBytes=raw.Length,RawSha256=Convert.ToHexString(SHA256.HashData(raw)),SourceHash=sourceHash});
        }
        Check.Equal(prepared,tree.Count);Check.Equal(64,template.SourceHash.Length);
        var local=new LocalCharacter(1,0,"HOSTENTRY",0,1,1,0,template.Stats,38,1,450,234,5,3,template.SourceHash);
        var view=LocalEntryModule.View(local);Check.Equal(92,view.Stats.Length);
        Check.Equal(checked((uint)template.Stats.Get("hp_max")),BinaryPrimitives.ReadUInt32LittleEndian(view.Stats));
        Check.Equal(checked((uint)template.Stats.Get("mp_max")),BinaryPrimitives.ReadUInt32LittleEndian(view.Stats.AsSpan(4)));

        string root=Path.Combine(Program.Work,"formal local host with spaces"),cwd=Path.Combine(Program.Work,"formal unrelated cwd");
        Directory.CreateDirectory(Path.Combine(root,"config"));Directory.CreateDirectory(cwd);BatTests.CopyHost(root);
        foreach(string bat in new[]{"START_SERVER.bat","STOP_SERVER.bat"})File.Copy(Path.Combine(Program.Root,bat),Path.Combine(root,bat));
        const string databaseRelative="runtime/data/formal isolated.db",traceRelative="runtime/logs/formal frames.jsonl",stopRelative="runtime/requests/formal stop.request";
        string database=Path.GetFullPath(databaseRelative,root),trace=Path.GetFullPath(traceRelative,root),stop=Path.GetFullPath(stopRelative,root);
        File.WriteAllText(Path.Combine(root,"config/server.json"),new JsonObject
        {
            ["Server"]=new JsonObject{["Address"]="127.0.0.1",["ChannelPort"]=0,["GamePort"]=0,["ReceiveQueueCapacity"]=1,["SendQueueCapacity"]=1,["SessionQueueCapacity"]=1},
            ["Gameplay"]=new JsonObject{["LocalAccountEnabled"]=true,["ChannelScript"]=channelScript},
            ["TestModules"]=new JsonObject{["CounterEnabled"]=false,["SharedBoundaryEnabled"]=false},
            ["Storage"]=new JsonObject{["Database"]=databaseRelative,["TestDatabase"]="runtime/test-modules/unused.db"},
            ["Diagnostics"]=new JsonObject{["Frames"]=traceRelative},["Lifecycle"]=new JsonObject{["StopFile"]=stopRelative},
            ["Resources"]=new JsonObject{["Pvf"]="missing default/Script.pvf",["Probe"]="missing/default",["ClientProfile"]=""}
        }.ToJsonString());
        File.WriteAllText(Path.Combine(root,"config/local.json"),new JsonObject
        {["Resources"]=new JsonObject{["Pvf"]=pvf,["Probe"]=effective.PvfProbe,["ClientProfile"]=profile}}.ToJsonString());
        Check.True(!File.Exists(Path.GetFullPath("missing default/Script.pvf",root)),"The default PVF must actually be absent");
        Check.True(!File.Exists(database),"Formal process test must begin with an independent new database");
        var passes=new List<object>();bool normal=false;
        string receipt=Path.Combine(root,"actual-local-entry.json");
        try
        {
            for(int pass=1;pass<=2;pass++)passes.Add(await RunPass(root,cwd,database,trace,stop,pass,template,resourceProbe));
            Check.Equal(1L,Scalar(database,"SELECT count(*) FROM local_entry_characters"));
            Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters"));Check.Equal(247L,Scalar(database,"SELECT y FROM local_entry_characters"));
            Check.Equal(template.SourceHash,Text(database,"SELECT resource_hash FROM local_entry_characters"));
            var saved=JsonSerializer.Deserialize<LocalCharacterStats>(Text(database,"SELECT stats_json FROM local_entry_characters"))!;
            foreach(var pair in template.Stats.Values)Check.Equal(pair.Value,saved.Get(pair.Key));
            var records=File.ReadLines(trace).Select(line=>JsonDocument.Parse(line)).ToArray();
            try
            {
                Check.Equal(1,records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="LocalEntryCreated")
                    .Select(d=>d.RootElement.GetProperty("Connection").GetString()+":"+d.RootElement.GetProperty("RawHex").GetString()).Distinct().Count());
                Check.Equal(6,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TownSynchronizationConfirmed"));
                Check.Equal(6,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TownProjectionSent"));
                var indexNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==376).ToArray();
                Check.Equal(6,indexNotifications.Length);
                foreach(var notification in indexNotifications)
                {
                    var raw=Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!);
                    Check.Equal(19,raw.Length);Check.Equal((byte)0,raw[0]);Check.Bytes([0,0,0],raw[16..]);
                }
                var sceneNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                    && d.RootElement.GetProperty("Opcode").GetInt32()==124).ToArray();
                var displayNotifications=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Transport").GetString()=="Game" && d.RootElement.GetProperty("Class").GetInt32()==0
                    && d.RootElement.GetProperty("Opcode").GetInt32()==9).ToArray();
                Check.Equal(6,sceneNotifications.Length);Check.Equal(6,displayNotifications.Length);
                ushort persistedId=checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters"));
                foreach(var notification in sceneNotifications)
                    AssertSceneCompleteFrame(Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!));
                foreach(var notification in displayNotifications)
                    AssertActorDisplayFrame(Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!),persistedId);
                foreach(var notification in sceneNotifications.Concat(displayNotifications))
                    Check.True(BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(notification.RootElement.GetProperty("RawHex").GetString()!).AsSpan(11)) is 5 or 11 or 22,
                        "Scene completion/display must belong to initial town entry, never a repeated synchronization");
                var unselectedConnections=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Received"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==120)
                    .Where(d=>BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(d.RootElement.GetProperty("RawHex").GetString()!).AsSpan(11)) is 81 or 82)
                    .Select(d=>d.RootElement.GetProperty("Connection").GetString()).Distinct().ToArray();
                Check.Equal(2,unselectedConnections.Length);
                Check.True(!indexNotifications.Any(d=>unselectedConnections.Contains(d.RootElement.GetProperty("Connection").GetString())),
                    "An unselected owner must not receive scene index initialization");
                Check.True(!sceneNotifications.Concat(displayNotifications).Any(d=>unselectedConnections.Contains(d.RootElement.GetProperty("Connection").GetString())),
                    "An unselected owner must not receive scene completion or display lifecycle messages");
                var questReplies=records.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent"
                    && d.RootElement.GetProperty("Opcode").GetInt32()==31).ToArray();
                Check.Equal(12,questReplies.Length);
                Check.Equal(12,records.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="PENDING_QuestRejected"));
                foreach(var reply in questReplies)
                {
                    var raw=Convert.FromHexString(reply.RootElement.GetProperty("RawHex").GetString()!);
                    Check.Equal(18,raw.Length);Check.Equal((byte)1,raw[0]);Check.Bytes([0,0],raw[16..]);
                }
                Check.True(records.Any(d=>d.RootElement.GetProperty("Outcome").GetString()=="LocalEntryPositionSaved"));
                Check.True(records.Any(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent" && d.RootElement.GetProperty("Opcode").GetInt32()==5));
            }
            finally{foreach(var record in records)record.Dispose();}
            foreach(var input in inputs)Check.Equal(input.Sha256,Hash(input.Path));
            normal=true;
        }
        finally
        {
            File.WriteAllText(receipt,JsonSerializer.Serialize(new
            {
                Schema=1,NormalShutdown=normal,Mode="FullExternalReadonly",ClientUI="NOT_OBSERVED",VisualLoadingBarrier="PENDING",
                Build=Program.Build,Root=root,Database=database,Trace=trace,TraceSha256=File.Exists(trace)?Hash(trace):null,
                Inputs=inputs,ResourceProbe=resourceProbe,
                ActualCharacterIndex=new{characterIndex.SourcePath,Entries=characterIndex.Entries,RawBytes=indexRaw.Length,
                    RawSha256=Convert.ToHexString(SHA256.HashData(indexRaw)),TextSha256=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(list)))},
                TemplateCount=prepared,ActualTemplateTree=tree,Job0SourceHash=template.SourceHash,StatsBytes=view.Stats.Length,
                SceneIndexEvidence=new{ReferenceOrigin="Synthetic",ReferenceFrameHex=Convert.ToHexString(SyntheticSceneIndexFrame),
                    SourceRule="InitialTown sends376 zero flags before actor modes; original wire validation is external",
                    InitialOrder="ACK120 -> class0/376/000000 -> Mode0 -> Mode1 -> class0/124/empty -> class0/9/remove -> town notices",NativeLauncherOpcode=362},
                SceneCompletionEvidence=new{ReferenceOrigin="Synthetic",ReferenceCompleteHex=Convert.ToHexString(SyntheticSceneCompleteFrame),
                    ReferenceDisplayHex=Convert.ToHexString(SyntheticActorDisplayFrame),
                    SceneCompleteRawBytes=16,ActorDisplayRawBytes=26,IndependentCrcVerifiedOnTcpRead=true,ClientUI="NOT_OBSERVED"},
                QuestRejectionEvidence=new{RequestOrigin="Synthetic",RequestBodyHex=Convert.ToHexString(SyntheticQuestBody),
                    WireReplyBody="0000",NativeReplyBody="000000",Status="PENDING_NotAccepted"},Passes=passes
            },new JsonSerializerOptions{WriteIndented=true}));
        }
    }

    private static async Task<object> RunPass(string root,string cwd,string database,string trace,string stop,int pass,LocalCharacterTemplate template,ResourceProbe resourceProbe)
    {
        string prefix=Path.Combine(root,"pass-"+pass);var lines=new ConcurrentQueue<string>();DateTimeOffset passStarted=DateTimeOffset.UtcNow;
        using var process=BatTests.Start(Path.Combine(root,"START_SERVER.bat"),"",cwd);
        Task capture=Capture(process.StandardOutput,lines);Task<string> errors=process.StandardError.ReadToEndAsync();
        bool normal=false;JsonElement? readySnapshot=null;int[] ports=[];string stderr="";var townEntries=new List<object>();var questRejections=new List<object>();
        ushort unselectedSequence=checked((ushort)(80+pass));
        try
        {
            var timer=Stopwatch.StartNew();
            while(!lines.Any(line=>line.Contains("FoundationReady",StringComparison.Ordinal)))
            {
                if(process.HasExited)throw new InvalidOperationException("Formal Host exited before readiness: "+await errors+string.Join('\n',lines));
                if(timer.Elapsed>TimeSpan.FromSeconds(70))throw new TimeoutException("Formal Host readiness timeout");await Task.Delay(50);
            }
            Check.True(lines.Any(line=>line.Contains("LocalEntryReady",StringComparison.Ordinal)));
            using(var actualResource=JsonDocument.Parse(lines.First(line=>line.Contains("ResourceReady",StringComparison.Ordinal))))
            {
                var state=actualResource.RootElement.GetProperty("State");
                Check.Equal(resourceProbe.Sha256,state.GetProperty("Sha256").GetString());
                Check.Equal(resourceProbe.Path,state.GetProperty("Path").GetString());
                Check.Equal(resourceProbe.FileCount,state.GetProperty("Count").GetInt32());
            }
            byte[] readyBytes=await File.ReadAllBytesAsync(ClientLaunchPreparation.ReadyPath(root));
            await File.WriteAllBytesAsync(prefix+".ready.json",readyBytes);
            using(var ready=JsonDocument.Parse(readyBytes))readySnapshot=ready.RootElement.Clone();
            var metadata=readySnapshot.Value;ports=[metadata.GetProperty("ChannelPort").GetInt32(),metadata.GetProperty("GamePort").GetInt32()];
            Check.True(ports.All(port=>port>0 && port!=7001 && port!=10019),"Formal test must use actual independent loopback ports");
            string host=Path.Combine(root,"artifacts/bin/Serve100.Host/release/Serve100.Host.dll");
            // Use the existing native-module assertion policy: an extended
            // drive/UNC prefix names the same deployed file; retain its SHA checks.
            Check.Equal(NormalizeHostPath(host),NormalizeHostPath(metadata.GetProperty("HostPath").GetString()!));
            Check.Equal(Program.Build.HostOutputAssemblies.Single(a=>a.Project=="Serve100.Host").Sha256,metadata.GetProperty("HostSha256").GetString());
            Check.Equal(Hash(host),metadata.GetProperty("HostSha256").GetString());
            foreach(var assembly in Program.Build.HostOutputAssemblies)
                Check.Equal(assembly.Sha256,Hash(Path.Combine(root,"artifacts/bin/Serve100.Host/release",assembly.File)));
            using(var unselected=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await unselected.ConnectAsync(IPAddress.Loopback,ports[1]);await LocalEntryTests.ReadLogin(unselected,ports[1]);
                LocalEntryTests.AssertRoster(await LocalEntryTests.List(unselected),pass==1?(byte)0:(byte)1,pass==1?null:"HOSTENTRY");
                await LocalEntryTests.Send(unselected,120,[],unselectedSequence);
                // This phase has no proven success/failure ACK. Rejection closes
                // the connection without writing any scene notification bytes.
                await Eof(unselected);
                Check.Equal(pass==1?0L:1L,Scalar(database,"SELECT count(*) FROM local_entry_characters"));
            }
            using(var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await client.ConnectAsync(IPAddress.Loopback,ports[1]);await LocalEntryTests.ReadLogin(client,ports[1]);
                var roster=await LocalEntryTests.List(client);LocalEntryTests.AssertRoster(roster,pass==1?(byte)0:(byte)1,pass==1?null:"HOSTENTRY");
                if(pass==1)
                {
                    await LocalEntryTests.Send(client,692,LocalEntryTests.NameBody("HOSTENTRY"),2);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,692,2)).Body);
                    await LocalEntryTests.Create(client,"HOSTENTRY",3);
                }
                ushort characterId=checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters"));
                await LocalEntryTests.Send(client,4,[0,0],4);var selected=await LocalEntryTests.ReadExpected(client,1,4,4);
                Check.Equal((byte)1,selected.Body[0]);await LocalEntryTests.ReadExpected(client,0,1378,4);
                await LocalEntryTests.Send(client,120,[],5);
                townEntries.Add(await ReadInitialTown(client,5,characterId,pass==1?(ushort)450:(ushort)519,pass==1?(ushort)234:(ushort)247,template,"FirstSelection"));
                questRejections.Add(await RejectQuest(client,70,database,trace,LocalEntryPhase.TownLoading,"FirstSelectionLoading",5,passStarted));
                for(ushort sequence=50;sequence<=51;sequence++)
                {
                    await LocalEntryTests.Send(client,143,[0,0,0,0,0,0],sequence);
                    Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(client,1,143,sequence)).Body);
                }
                await LocalEntryTests.Send(client,120,[],6);await ReadTownConfirmation(client,6,characterId,template);
                questRejections.Add(await RejectQuest(client,71,database,trace,LocalEntryPhase.TownReady,"FirstSelectionReady",6,passStarted));
                await LocalEntryTests.Send(client,120,[],52);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,52)).Body);
                await LocalEntryTests.Send(client,143,[0,0,0,0,0,0],53);Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(client,1,143,53)).Body);
                // The following reply is also a send-queue barrier: a repeated
                // 120/143 must not leave another 376/Mode0/Mode1/124/9 ahead of it.
                await HeartbeatBarrier(client,54);
                if(pass==1)await LocalEntryTests.Send(client,35,LocalEntryTests.Position(519,247),7);
                await HeartbeatBarrier(client,8);
                Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters"));
                await LocalEntryTests.Send(client,7,[],9);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,7,9)).Body);
                LocalEntryTests.AssertRoster(await LocalEntryTests.ReadExpected(client,0,2,9),1,"HOSTENTRY");
                await LocalEntryTests.Send(client,4,[0,0],10);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(client,1,4,10)).Body[0]);
                await LocalEntryTests.ReadExpected(client,0,1378,10);
                await LocalEntryTests.Send(client,120,[],11);townEntries.Add(await ReadInitialTown(client,11,characterId,519,247,template,"ReturnAndReselect"));
                questRejections.Add(await RejectQuest(client,72,database,trace,LocalEntryPhase.TownLoading,"ReturnAndReselectLoading",11,passStarted));
                await LocalEntryTests.Send(client,120,[],12);await ReadTownConfirmation(client,12,characterId,template);
                questRejections.Add(await RejectQuest(client,73,database,trace,LocalEntryPhase.TownReady,"ReturnAndReselectReady",12,passStarted));
                await LocalEntryTests.Send(client,120,[],13);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,13)).Body);
                await HeartbeatBarrier(client,14);
                // Ordinary exit proves the preceding owner command committed before its ACK.
                await LocalEntryTests.Send(client,3,[0],15);Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,3,15)).Body);
                Check.Equal(519L,Scalar(database,"SELECT x FROM local_entry_characters"));
            }
            using(var reconnect=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true})
            {
                await reconnect.ConnectAsync(IPAddress.Loopback,ports[1]);await LocalEntryTests.ReadLogin(reconnect,ports[1]);
                LocalEntryTests.AssertRoster(await LocalEntryTests.List(reconnect,20),1,"HOSTENTRY");
                ushort characterId=checked((ushort)Scalar(database,"SELECT id FROM local_entry_characters"));
                await LocalEntryTests.Send(reconnect,4,[0,0],21);Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(reconnect,1,4,21)).Body[0]);
                await LocalEntryTests.ReadExpected(reconnect,0,1378,21);
                await LocalEntryTests.Send(reconnect,120,[],22);townEntries.Add(await ReadInitialTown(reconnect,22,characterId,519,247,template,"NewSessionRestore"));
                questRejections.Add(await RejectQuest(reconnect,74,database,trace,LocalEntryPhase.TownLoading,"NewSessionRestoreLoading",22,passStarted));
                await LocalEntryTests.Send(reconnect,120,[],23);await ReadTownConfirmation(reconnect,23,characterId,template);
                questRejections.Add(await RejectQuest(reconnect,75,database,trace,LocalEntryPhase.TownReady,"NewSessionRestoreReady",23,passStarted));
                await HeartbeatBarrier(reconnect,24);
                await LocalEntryTests.Send(reconnect,3,[0],25);Check.Bytes([1],(await LocalEntryTests.ReadExpected(reconnect,1,3,25)).Body);
                var stopped=await BatTests.ExitWithOutput(Path.Combine(root,"STOP_SERVER.bat"),"",cwd);
                Check.True(stopped.Exit==0,"STOP failed: "+stopped.Output+stopped.Error);
                await Eof(reconnect);
            }
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));await capture;stderr=await errors;
            Check.True(process.ExitCode==0,"START exit: "+process.ExitCode+" "+stderr);Check.Equal("",stderr);
            Check.True(File.Exists(stop));Check.True(!File.Exists(ClientLaunchPreparation.ReadyPath(root)));
            foreach(int port in ports){using var bind=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);bind.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            foreach(string path in new[]{database,trace}){using var file=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length>0);}
            await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines);await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            normal=true;
            return new{Pass=pass,NormalShutdown=normal,StartExitCode=process.ExitCode,StartPid=process.Id,Ready=readySnapshot,Ports=ports,
                ReadyPath=prefix+".ready.json",ReadySha256=Hash(prefix+".ready.json"),
                Stdout=prefix+".stdout.jsonl",StdoutSha256=Hash(prefix+".stdout.jsonl"),Stderr=prefix+".stderr.log",StderrSha256=Hash(prefix+".stderr.log"),
                DatabaseSha256=Hash(database),TraceSha256=Hash(trace),UnselectedSequence=unselectedSequence,TownEntries=townEntries,QuestRejections=questRejections};
        }
        finally
        {
            if(!process.HasExited)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(stop)!);await File.WriteAllTextAsync(stop,"stop\n");
                try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));}
                catch(TimeoutException){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}
            }
            await capture;stderr=await errors;await File.WriteAllLinesAsync(prefix+".stdout.jsonl",lines);await File.WriteAllTextAsync(prefix+".stderr.log",stderr);
            await File.WriteAllTextAsync(prefix+".result.json",JsonSerializer.Serialize(new{Pass=pass,NormalShutdown=normal,StartExitCode=process.ExitCode,StartPid=process.Id,
                Ready=readySnapshot,Ports=ports,ClientUI="NOT_OBSERVED",UnselectedSequence=unselectedSequence,TownEntries=townEntries,QuestRejections=questRejections,
                Stdout=prefix+".stdout.jsonl",Stderr=prefix+".stderr.log"}));
        }
    }
    private static async Task<object> ReadInitialTown(Socket socket,ushort sequence,ushort id,ushort x,ushort y,LocalCharacterTemplate template,string entry)
    {
        var ack=await LocalEntryTests.ReadExpected(socket,1,120,sequence);Check.Bytes([0,0],ack.Body);
        var index=await LocalEntryTests.ReadExpected(socket,0,376,sequence);
        byte[] reference=SyntheticSceneIndexFrame;
        Check.Equal(reference.Length,index.Raw.Length);Check.Bytes(reference[..7],index.Raw[..7]);Check.Bytes(reference[13..],index.Raw[13..]);
        Check.Bytes([0,0,0],index.Body);
        var mode0=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)0,mode0.Body[0]);
        var mode1=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)1,mode1.Body[0]);
        LocalEntryTests.AssertEmptyActorBody(mode0.Body,0,id,"HOSTENTRY");
        LocalEntryTests.AssertEmptyActorBody(mode1.Body,1,id,hp:checked((uint)template.Stats.Get("hp_max")),mp:checked((uint)template.Stats.Get("mp_max")));
        Check.Equal(92U,BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(27)));
        Check.Equal(checked((uint)template.Stats.Get("hp_max")),BinaryPrimitives.ReadUInt32LittleEndian(mode1.Body.AsSpan(31)));
        // ReadExpected checks sequence and an independent bitwise CRC over each
        // actual TCP frame before decoding. Field expectations come from the
        // original complete pair and fixed native builder, not the Next writer.
        var completed=await LocalEntryTests.ReadExpected(socket,0,124,sequence);AssertSceneCompleteFrame(completed.Raw);
        var display=await LocalEntryTests.ReadExpected(socket,0,9,sequence);AssertActorDisplayFrame(display.Raw,id);
        var scene=await LocalEntryTests.ReadExpected(socket,0,120,sequence);Check.Equal(18,scene.Raw.Length);Check.Bytes([0,0],scene.Body);
        await LocalEntryTests.ReadExpected(socket,0,22,sequence);await LocalEntryTests.ReadExpected(socket,0,23,sequence);
        var wallet=await LocalEntryTests.ReadExpected(socket,0,53,sequence);Check.Equal(13,wallet.Body.Length);Check.Bytes([1,0,0,0,0,0,0,0,0,0,0,0,0],wallet.Body);
        var town=await LocalEntryTests.ReadExpected(socket,0,24,sequence);Check.Equal(12,town.Body.Length);
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
        Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
        return new{Entry=entry,Sequence=sequence,InitialOrder=new[]{"ACK120","376","Mode0","Mode1","124","9","120","22","23","53","24"},
            AckRawHex=Convert.ToHexString(ack.Raw),IndexRawHex=Convert.ToHexString(index.Raw),
            Mode0RawHex=Convert.ToHexString(mode0.Raw),Mode1RawHex=Convert.ToHexString(mode1.Raw),
            SceneCompleteRawHex=Convert.ToHexString(completed.Raw),ActorDisplayRawHex=Convert.ToHexString(display.Raw),
            ActorDisplayId=id,TownRawHex=Convert.ToHexString(town.Raw)};
    }
    private static void AssertSceneCompleteFrame(byte[] raw)
    {
        byte[] reference=SyntheticSceneCompleteFrame;
        Check.Equal(16,raw.Length);Check.Bytes(reference[..7],raw[..7]);Check.Bytes(reference[13..],raw[13..]);
    }
    private static void AssertActorDisplayFrame(byte[] raw,ushort id)
    {
        byte[] reference=SyntheticActorDisplayFrame;
        Check.Equal(26,raw.Length);Check.Bytes(reference[..7],raw[..7]);Check.Bytes(reference[13..16],raw[13..16]);
        var body=raw.AsSpan(16);Check.Equal(10,body.Length);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body));
        Check.Equal((ushort)9999,BinaryPrimitives.ReadUInt16LittleEndian(body[2..]));
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(body[4..]));
        Check.Bytes([0,0,0],body[6..9].ToArray());Check.Equal((byte)3,body[9]);
    }
    private static async Task ReadTownConfirmation(Socket socket,ushort sequence,ushort id,LocalCharacterTemplate template)
    {
        Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,sequence)).Body);
        var mode3=await LocalEntryTests.ReadExpected(socket,0,2,sequence);Check.Equal((byte)3,mode3.Body[0]);
        Check.Equal(92U,BinaryPrimitives.ReadUInt32LittleEndian(mode3.Body.AsSpan(19)));
        LocalEntryTests.AssertEmptyActorBody(mode3.Body,3,id,hp:checked((uint)template.Stats.Get("hp_max")),mp:checked((uint)template.Stats.Get("mp_max")));
    }
    private static async Task HeartbeatBarrier(Socket socket,ushort sequence)
    {
        byte[] body=new byte[17];uint tick=0xA0B00000U+sequence;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),tick);
        await LocalEntryTests.Send(socket,1715,body,sequence);var reply=await LocalEntryTests.ReadExpected(socket,1,1715,sequence);
        Check.Equal(5,reply.Body.Length);Check.Equal((byte)1,reply.Body[0]);Check.Equal(tick,BinaryPrimitives.ReadUInt32LittleEndian(reply.Body.AsSpan(1)));
    }
    private static async Task<object> RejectQuest(Socket socket,ushort sequence,string database,string trace,LocalEntryPhase phase,string boundary,
        ushort previousSyncSequence,DateTimeOffset passStarted)
    {
        // A heartbeat is only an owner/send queue barrier. The diagnostic sink
        // enqueues records asynchronously, so wait separately for a complete
        // matching sync outcome from this process pass before reading its state.
        await HeartbeatBarrier(socket,checked((ushort)(sequence+200)));
        ObservedLocalState? beforeCandidate=null;
        await Check.Eventually(()=>
        {
            beforeCandidate=TryReadObservedState(trace,"LocalEntry"+phase,120,previousSyncSequence,passStarted);
            return beforeCandidate!=null;
        },"Actual Host sync outcome did not reach the diagnostic file");
        var before=beforeCandidate ?? throw new InvalidDataException("Actual Host sync state is missing");
        string databaseBefore=DatabaseSnapshot(database);
        Check.Equal((int)phase,before.Phase);Check.True(before.Character!=null && before.CharacterRevision!=null);
        await LocalEntryTests.Send(socket,31,SyntheticQuestBody,sequence);
        var reply=await LocalEntryTests.ReadExpected(socket,1,31,sequence);
        Check.Equal(18,reply.Raw.Length);Check.Bytes([0,0],reply.Body);
        var native=LauncherCompatibility.ReceiveView(reply);Check.Equal((ushort)31,native.NativeOpcode);Check.Bytes([0,0,0],native.Body);
        var result=RequestParser.NativeResult(native.Body);Check.Equal((byte)0,result.Result);Check.Equal((ushort?)0,result.Error);Check.Equal(0,result.Payload.Length);
        await HeartbeatBarrier(socket,checked((ushort)(sequence+300)));
        ObservedLocalState? afterCandidate=null;
        await Check.Eventually(()=>
        {
            afterCandidate=TryReadObservedState(trace,"LocalEntryPendingQuestRejected",31,sequence,passStarted,before.Connection);
            return afterCandidate!=null;
        },"Actual Host quest rejection outcome did not reach the diagnostic file");
        var after=afterCandidate ?? throw new InvalidDataException("Actual Host rejected quest state is missing");
        string databaseAfter=DatabaseSnapshot(database);
        // These are the real Host's existing outcome diagnostics, not remote
        // memory inspection. The in-process tests separately prove owner identity.
        Check.Equal(before,after);Check.Equal(databaseBefore,databaseAfter);
        return new{Boundary=boundary,Sequence=sequence,PreviousSyncSequence=previousSyncSequence,PassStarted=passStarted,Status="PENDING_NotAccepted",RequestBodyHex=Convert.ToHexString(SyntheticQuestBody),RequestOrigin="Synthetic",
            ReplyRawHex=Convert.ToHexString(reply.Raw),NativeReplyBodyHex=Convert.ToHexString(native.Body),Result=result.Result,Error=result.Error,
            ObservedStateBefore=before,ObservedStateAfter=after,DatabaseBefore=databaseBefore,DatabaseAfter=databaseAfter,
            DatabaseUnchanged=true,ObservableStateUnchanged=true,MemoryEvidence="Existing Host outcome fields; no whole-process memory read"};
    }
    private sealed record ObservedLocalState(string Connection,string Account,long Epoch,int Phase,long? Character,
        long? CharacterRevision,long? X,long? Y,long? Town,long? Area,long? Direction);
    private static ObservedLocalState? TryReadObservedState(string trace,string outcome,ushort opcode,ushort sequence,DateTimeOffset notBefore,string? connection=null)
    {
        using var input=new FileStream(trace,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);using var reader=new StreamReader(input);
        string text=reader.ReadToEnd();string[] lines=text.Split('\n');ObservedLocalState? last=null;
        // Only an incomplete final line may be pending in the live writer.
        int complete=text.EndsWith('\n')?lines.Length:lines.Length-1;
        for(int index=0;index<complete;index++)
        {
            if(string.IsNullOrWhiteSpace(lines[index]))continue;using var row=JsonDocument.Parse(lines[index]);var value=row.RootElement;
            string actualConnection=value.GetProperty("Connection").GetString()!;
            if(value.GetProperty("Outcome").GetString()!=outcome || value.GetProperty("Opcode").GetInt32()!=opcode
                || (connection!=null && connection!=actualConnection)
                || value.GetProperty("Time").GetDateTimeOffset()<notBefore
                || BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromHexString(value.GetProperty("RawHex").GetString()!).AsSpan(11))!=sequence)continue;
            // Dispatch also records the same outcome with null Detail; it is
            // not the module's state diagnostic and cannot satisfy this wait.
            if(value.GetProperty("Detail").ValueKind==JsonValueKind.Null)continue;
            // A complete module diagnostic must contain its required fields.
            // Malformed JSON or missing fields fail instead of being retried.
            string detail=value.GetProperty("Detail").GetString()!;
            using var state=JsonDocument.Parse(detail);var fields=state.RootElement;var account=fields.GetProperty("Account");
            long? Optional(string name)=>fields.GetProperty(name).ValueKind==JsonValueKind.Null?null:fields.GetProperty(name).GetInt64();
            last=new(actualConnection,account.GetString()!,fields.GetProperty("Epoch").GetInt64(),fields.GetProperty("Phase").GetInt32(),
                Optional("Character"),Optional("CharacterRevision"),Optional("X"),Optional("Y"),Optional("Town"),Optional("Area"),Optional("Direction"));
        }
        return last;
    }
    private static string DatabaseSnapshot(string path)
    {
        // Test-owned isolated database only. Include every actual table row and
        // schema object so a rejection cannot silently create quest persistence.
        using var db=Database(path);using var transaction=db.BeginTransaction(deferred:true);var schema=new List<object?[]>();var names=new List<string>();
        using(var command=db.CreateCommand())
        {
            command.Transaction=transaction;command.CommandText="SELECT type,name,tbl_name,sql FROM sqlite_master ORDER BY type,name";
            using var reader=command.ExecuteReader();while(reader.Read())
            {
                schema.Add(Enumerable.Range(0,reader.FieldCount).Select(at=>reader.IsDBNull(at)?null:reader.GetValue(at)).ToArray());
                if(reader.GetString(0)=="table")names.Add(reader.GetString(1));
            }
        }
        var tables=new List<object>();foreach(string name in names)
        {
            using var command=db.CreateCommand();command.Transaction=transaction;command.CommandText="SELECT * FROM \""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
            using var reader=command.ExecuteReader();string[] columns=Enumerable.Range(0,reader.FieldCount).Select(reader.GetName).ToArray();var rows=new List<string>();
            while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(at=>reader.IsDBNull(at)?null:reader.GetValue(at)).ToArray()));
            rows.Sort(StringComparer.Ordinal);tables.Add(new{Name=name,Columns=columns,Rows=rows});
        }
        transaction.Rollback();return JsonSerializer.Serialize(new{Schema=schema,Tables=tables});
    }
    private static async Task Eof(Socket socket)
    {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}catch(SocketException){Check.True(true);}}
    private static async Task Capture(StreamReader reader,ConcurrentQueue<string> lines){while(await reader.ReadLineAsync() is {} line)lines.Enqueue(line);}
    private static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    private static string NormalizeHostPath(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path[4..];
        return Path.GetFullPath(path);
    }
    private sealed record InputIdentity(string Path,long Bytes,string Sha256);
    private static SqliteConnection Database(string path)
    {path=Path.GetFullPath(path);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();return db;}
    private static long Scalar(string path,string sql){using var db=Database(path);using var command=db.CreateCommand();command.CommandText=sql;return (long)command.ExecuteScalar()!;}
    private static string Text(string path,string sql){using var db=Database(path);using var command=db.CreateCommand();command.CommandText=sql;return (string)command.ExecuteScalar()!;}
}
