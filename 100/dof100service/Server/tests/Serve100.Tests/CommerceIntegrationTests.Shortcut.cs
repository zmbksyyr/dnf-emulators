using System.IO.Pipes;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> ShortcutCases()
    {
        yield return("Shortcut gear sells and disassembles only selected untouched equipment without an NPC",ShortcutGear);
        yield return("Self-loop ping answers the owning session over the game connection without touching the save",SelfLoopPing);
    }
    private static async Task SelfLoopPing()
    {
        string path=Path.Combine(Program.Work,"self-loop-ping.db");await Seed(path);
        var store=new SqliteStateStore(path);var catalog=CommerceTests.FixtureCatalog();
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),new Items())));
        bool enabled=true;var sent=new List<byte[]>();
        var context=new RouteContext(owner,(raw,_)=>{sent.Add(raw);return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var route=LocalSelfLoopModule.Routes(()=>enabled).Single();
        Check.Equal((ushort)0x7F44,route.Key.Opcode);
        static WirePacket Packet(byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,7,false,body,body);
        byte[] ping=new PacketWriter(8).U32(LocalSelfLoopPackets.PingMagic).U32(1).Bytes();
        Check.Equal("SelfLoopPingIgnored",(await route.Value.HandleAsync(Packet(ping),context,default)).Outcome);Check.Equal(0,sent.Count);
        await Enter(owner);
        var before=owner.Snapshot;
        Check.Equal("SelfLoopPing",(await route.Value.HandleAsync(Packet(ping),context,default)).Outcome);
        Check.Equal(1,sent.Count);Check.Equal(LocalServerNoticePackets.Opcode,BitConverter.ToUInt16(sent[0],1));Check.True(ReferenceEquals(before,owner.Snapshot));
        enabled=false;await route.Value.HandleAsync(Packet(ping),context,default);Check.Equal(2,sent.Count);Check.True(!sent[0].SequenceEqual(sent[1]));
        // 客户端补零到加密块长后，必须仍能挑出 8 字节的真实包体。
        byte[] padded=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,7,ping.Concat(new byte[8]).ToArray());
        var probe=BodyProbes.For(LocalSelfLoopPackets.Opcode)!;
        var picked=Serve100.Protocol.Native.NativeGameCodec.LengthCandidates(padded).Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer)).First(probe.Accepts);
        Check.True(picked.Body.ToArray().SequenceEqual(ping));
        foreach(byte[] bad in new[]{Array.Empty<byte>(),ping[..7],ping.Append((byte)0).ToArray(),new byte[8]})Check.True(!probe.Accepts(Packet(bad)));
    }
    private static async Task ShortcutGear()
    {
        // 装备锁由原生 players.sqlite3 的 native_item_protection 保存，旧版单库不支持。
        string folder=Path.Combine(Program.Work,"shortcut-gear");Directory.CreateDirectory(folder);
        string seed=Path.Combine(folder,"commerce.db"),path=Path.Combine(folder,"players.sqlite3");
        await Seed(seed);
        Sql(seed,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        await SqliteStateStore.CreatePlayersAsync(path,seed,null,default);
        var store=SqliteStateStore.OpenPlayers(path,folder);await store.InitializeLocalEntryAsync(default);
        var catalog=CommerceTests.FixtureCatalog(equipment:true);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),new Items())));await Enter(owner);
        bool enabled=true;
        var sent=new List<ushort>();var address=IPAddress.Loopback;int? grade=1;
        var replies=new List<WirePacket>();
        RouteContext Route(GameSession session)=>new(session,(raw,_)=>{
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            sent.Add(frame.Opcode);replies.Add(frame);return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask)
            {RemoteEndPoint=new(address,5000)};
        // 用独立管道名，不能连到本机正在运行的服务端。
        string pipeName="Serve100.Shortcut.Test."+Guid.NewGuid().ToString("N");
        using var service=new LocalShortcutService(()=>[owner],Route,_=>null,catalog,_=>grade,NullLogger<LocalShortcutService>.Instance,()=>enabled,pipeName);
        enabled=false;Check.True((await service.RunAsync("sell 2",default)) is {Ok:false} closed&&closed.Text.Contains("GM 工具",StringComparison.Ordinal));enabled=true;
        var saved=new GmOperationsStore(path);Check.True(saved.AssistEnabled());saved.SaveAssistEnabled(false);
        Check.True(!saved.AssistEnabled()&&!new GmOperationsStore(path).AssistEnabled());
        async Task Buy(ushort seq)
        {
            var bought=await Run(owner,new LocalNpcBuyCommand(seq,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,bought.Result);
            Check.True(LocalSelfLoopRules.Untouched(LocalItemRules.All(bought.Assets!).Single(r=>r.Slot==9)));
        }
        int Gear()=>LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count(r=>r.Slot==9);
        await Buy(60);
        // 直接发普通命令仍要核对 NPC，内部标记不影响原来的限制。
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalSellCommand(61,0,0,[new(0,9,1)]))).Result);
        Check.True(!(await service.RunAsync("sell 0",default)).Ok);
        Check.True(!(await service.RunAsync("sell 253",default)).Ok); // 没选品质 1
        grade=null;Check.True(!(await service.RunAsync("sell 255",default)).Ok);grade=1;
        address=IPAddress.Parse("192.168.1.9");Check.True(!(await service.RunAsync("sell 2",default)).Ok);address=IPAddress.Loopback;
        Check.True(!(await service.RunAsync("pickup",default)).Ok);Check.True(!(await service.RunAsync("left",default)).Ok);
        Check.Equal(1,Gear());Check.Equal(0,sent.Count);
        long gold=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold;
        var sold=await service.RunAsync("sell 2",default);Check.True(sold.Ok,sold.Text);Check.Equal(0,Gear());
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold>gold);Check.True(sent.SequenceEqual(new ushort[]{13,14}));
        // 同一格子再放一件：不能被当成上一批的重放。
        await Buy(62);sold=await service.RunAsync("sell 2",default);Check.True(sold.Ok,sold.Text);Check.Equal(0,Gear());
        await Buy(63);
        async Task Lock(bool unlock)
        {
            var result=await owner.SubmitAsync(new LocalItemProtectionCommand(0,9,LocalItemProtectionKind.EquipmentLock,unlock),default);
            Check.True(result.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.Protected},(result.Outcome as LocalAssetsOutcome)?.Reason??"Expected equipment lock");
        }
        await Lock(false);
        sent.Clear();replies.Clear();
        var locked=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(!(await service.RunAsync("disjoint 2",default)).Ok);Check.Equal(1,Gear());
        Check.True(sent.SequenceEqual(new ushort[]{488}));
        Check.Bytes(LocalServerNoticePackets.Announcement("目前无法分解"),replies.Single().Body);
        Check.True(LocalItemRules.SameAssets(locked,await store.ReadAssetsAsync(Account(owner),default)));
        var second=await Run(owner,new LocalNpcBuyCommand(64,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,second.Result);
        sent.Clear();replies.Clear();
        var parts=await service.RunAsync("disjoint 2",default);Check.True(parts.Ok,parts.Text);Check.Equal(1,Gear());
        Check.True(sent.SequenceEqual(new ushort[]{26,13,14,251,488}));
        Check.Equal((byte)1,replies[0].Class);
        var material=LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(r=>r.Template.TemplateId==10);
        Check.Bytes(LocalCommercePackets.Disassembled(0,ushort.MaxValue,[10],[(material.Slot,10u,1u)]),replies[0].Body);
        Check.Bytes(LocalItemProtectionPackets.EquipmentLocked(0,9),replies[3].Body);
        await Lock(true);sent.Clear();replies.Clear();
        parts=await service.RunAsync("disjoint 2",default);Check.True(parts.Ok,parts.Text);Check.Equal(0,Gear());
        Check.True(sent.SequenceEqual(new ushort[]{26,13,14}));
        Check.Bytes(LocalCommercePackets.Disassembled(0,ushort.MaxValue,[9],[(material.Slot,10u,1u)]),replies[0].Body);
        Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await store.ReadAssetsAsync(Account(owner),default)));
        if(!OperatingSystem.IsWindows())return;
        await service.StartAsync(default);
        try
        {
            for(int i=0;i<2;i++)
            {
                using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000);await pipe.WriteAsync(Encoding.ASCII.GetBytes("sell 2\n"));
                using var reader=new StreamReader(pipe,Encoding.UTF8);
                Check.True((await reader.ReadLineAsync())!.StartsWith("warn\t",StringComparison.Ordinal));
            }
        }
        finally{await service.StopAsync(default);}
    }
}
