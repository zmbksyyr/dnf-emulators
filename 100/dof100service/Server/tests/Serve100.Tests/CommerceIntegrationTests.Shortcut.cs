using System.Collections.Immutable;
using System.Diagnostics;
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
        yield return("Shortcut authenticated game connection enforces grades, switch, replay and concurrent actions",ShortcutConnected);
        yield return("Shortcut clear kills the live room through the server and stops when the dungeon clears",ShortcutClear);
        yield return("Shortcut pet equipment sells and disassembles by its own grades and the key picks the bound client",ShortcutPetGear);
        yield return("Self-loop ping answers the owning session over the game connection without touching the save",SelfLoopPing);
    }
    private static async Task ShortcutConnected()
    {
        string path=Path.Combine(Program.Work,"shortcut-connected.db");await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=new SqliteStateStore(path);var catalog=CommerceTests.FixtureCatalog(equipment:true);
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new Characters()),new Items())));
        bool enabled=true;
        using var service=new LocalShortcutService(()=>throw new InvalidOperationException("No local lookup"),
            _=>throw new InvalidOperationException("No pipe route"),_=>null,catalog,_=>1,NullLogger<LocalShortcutService>.Instance);
        var route=LocalSelfLoopModule.Routes(()=>enabled,shortcuts:service).Single().Value;
        var sent=new List<WirePacket>();
        var sending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context=new RouteContext(owner,async (raw,token)=>{
            var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
            sent.Add(frame);
            if(frame.Opcode==13&&sending.TrySetResult())await resume.Task.WaitAsync(token);
        },(_,_)=>ValueTask.CompletedTask){RemoteEndPoint=new(IPAddress.Parse("203.0.113.8"),5000)};
        static byte[] Body(uint id,byte action,byte mask=0,byte pet=0)=>new PacketWriter(12)
            .U32(0x31414C53).U32(id).U8(action).U8(mask).U8(pet).U8(0).Bytes();
        static WirePacket Packet(byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,8,false,body,body);
        async Task<string> Send(byte[] body)=>(await route.HandleAsync(Packet(body),context,default)).Outcome;
        byte[] sell=Body(1,2,2);
        var probe=BodyProbes.For(LocalSelfLoopPackets.Opcode)!;
        Check.Equal(new LocalShortcutRequest(1,LocalShortcutAction.Sell,2,0),LocalSelfLoopPackets.ReadShortcut(sell));
        foreach(byte action in new byte[]{1,2,3,4,5,6,7})Check.True(probe.Accepts(Packet(Body(1,action))));
        foreach(var bad in new[]{Body(0,2,2),Body(2,0),Body(2,8),Body(2,255),Body(2,1,2),Body(2,4,0,1),
            sell[..11],sell.Append((byte)1).ToArray(),sell[..11].Append((byte)1).ToArray()})Check.True(!probe.Accepts(Packet(bad)));
        var padded=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,LocalSelfLoopPackets.Opcode,8,[..sell,0,0,0,0]);
        var decoded=Serve100.Protocol.Native.NativeGameCodec.LengthCandidates(padded)
            .Select(raw=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer)).First(probe.Accepts);
        Check.Bytes(sell,decoded.Body);
        Check.Equal("SelfLoopPingIgnored",await Send(sell));Check.Equal(0,sent.Count);
        await Enter(owner);
        Check.Equal("ShortcutBindIgnored",await Send(new PacketWriter(8).U32(LocalSelfLoopPackets.BindMagic).U32(123).Bytes()));
        Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(10,20,0,1,2))).Result);
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        enabled=false;Check.Equal("SelfLoopClosed",await Send(sell));enabled=true;
        Check.Equal((ushort)488,sent.Single().Opcode);Check.True(ReferenceEquals(before,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        sent.Clear();
        var sale=Send(sell);
        try
        {
            await sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal("ShortcutRejected",await Send(Body(2,3,2)));
        }
        finally{resume.SetResult();}
        Check.Equal("ShortcutApplied",await sale);
        Check.True(owner.Snapshot.Get<LocalAssetsSnapshot>()!.Gold>before.Gold);
        Check.Equal((ushort)488,sent[^1].Opcode);
        Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(11,20,0,1,2))).Result);
        var next=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal("ShortcutRejected",await Send(sell));
        Check.Equal("ShortcutRejected",await Send(Body(2,3,2)));
        Check.Equal("ShortcutRejected",await Send(Body(3,3,0,2)));
        Check.Equal("ShortcutRejected",await Send(Body(4,4)));
        Check.True(ReferenceEquals(next,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        sent.Clear();Check.Equal("ShortcutApplied",await Send(Body(5,3,2)));
        Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{26,13,14}));
        Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await store.ReadAssetsAsync(Account(owner),default)));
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
    private sealed record RoomStart : SessionCommand;
    private sealed record RoomStarted(ImmutableArray<IModuleState> States) : IModuleOutcome
    {public string Status=>"SyntheticRoom";public ImmutableArray<IModuleState> StateChanges=>States;}
    private sealed class RoomExecutor : ICommandExecutor
    {
        public ImmutableArray<IModuleState> States;public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is RoomStart?ValueTask.FromResult(new CommandEffect("SyntheticRoom",new RoomStarted(States))):Inner.ExecuteAsync(command,context,token);
    }
    private static async Task ShortcutClear()
    {
        var executor=new RoomExecutor();await using var owner=new GameSession(8,executor);
        var f=await LocalGmGameTests.New("shortcut-clear",owner.Id);var quests=new LocalGameplayRulesTests.QuestCatalog();
        var room=new LocalDungeonRoom(0,0,76126,[new(1,5,3),new(2,3,0,false)]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3u],
            new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],ResourceHash=new('A',64)})
            {RunId=Guid.NewGuid(),RewardLevel=1,Room=room,StartedAtTimestamp=Stopwatch.GetTimestamp(),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        // 内辅清房不看 GM 名单：名单为空也要能清。
        executor.States=[f.Account,f.Assets,run];executor.Inner=f.Executor(quests,new LocalGmPolicy([]),drops:new LocalGmGameTests.Drops());
        await owner.SubmitAsync(new RoomStart());
        var sent=new List<ushort>();
        using var service=new LocalShortcutService(()=>[owner],session=>new(session,(raw,_)=>{sent.Add(BitConverter.ToUInt16(raw,1));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){RemoteEndPoint=new(IPAddress.Loopback,5000)},_=>null,CommerceTests.FixtureCatalog(),_=>1,
            NullLogger<LocalShortcutService>.Instance,pipeName:"Serve100.Shortcut.Test."+Guid.NewGuid().ToString("N"),quests:quests);
        var cleared=await service.RunAsync("clear",default);Check.True(cleared.Ok,cleared.Text);Check.True(cleared.Text.Contains(" 2 只",StringComparison.Ordinal),cleared.Text);
        var after=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(after.DungeonCleared);Check.True(after.DeadActors.SetEquals(new ushort[]{402,403}));Check.Equal(2,after.GroundDrops.Count);
        Check.Equal(2,sent.Count(opcode=>opcode==38));Check.Equal(50u,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Experience);
        int packets=sent.Count;Check.True((await service.RunAsync("clear",default)).Ok);Check.Equal(packets,sent.Count);
    }
    private static async Task ShortcutPetGear()
    {
        var executor=new RoomExecutor();await using var owner=new GameSession(8,executor);await using var other=new GameSession(8,executor);
        var f=await LocalGmGameTests.New("shortcut-pet",owner.Id);
        LocalGiftSpecialProduct? Product(uint id)=>id==20?LocalGmSpecialTests.Product(LocalGmSpecialTests.Artifact)! with
            {Template=SpecialAssetsTests.Template(LocalSpecialItemKind.PetArtifact,id:20)}:null;
        for(int i=0;i<3;i++)
            Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)f.Apply(await f.Executor(specialItems:Product).ExecuteAsync(
                new LocalGmCommand("//item 20 1",Guid.NewGuid().ToString("N")),f.Context,default)).Outcome!).Result);
        var catalog=CommerceTests.FixtureCatalog(equipment:true);
        executor.States=[f.Account,f.Assets];executor.Inner=new LocalCommerceExecutor(f.Store,catalog,new Items(),new FoundationExecutor());
        await owner.SubmitAsync(new RoomStart());
        LocalSpecialAsset[] Pets()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.ToArray();
        LocalAssetsSnapshot Assets()=>owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var sent=new List<ushort>();var sessions=new List<GameSession>{owner};
        using var service=new LocalShortcutService(()=>sessions,session=>new(session,(raw,_)=>{sent.Add(BitConverter.ToUInt16(raw,1));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){RemoteEndPoint=new(IPAddress.Loopback,5000)},_=>null,catalog,_=>1,
            NullLogger<LocalShortcutService>.Instance,pipeName:"Serve100.Shortcut.Test."+Guid.NewGuid().ToString("N"));
        // 只勾了装备品质时不碰宠物装备。
        Check.True(!(await service.RunAsync("sell 2",default)).Ok);Check.Equal(3,Pets().Length);
        Check.True(!(await service.RunAsync("sell 0 253",default)).Ok);Check.Equal(3,Pets().Length);Check.Equal(0,sent.Count);
        var done=await service.RunAsync("disjoint 0 2",default);Check.True(done.Ok,done.Text);Check.Equal(0,Pets().Length);
        Check.True(sent.SequenceEqual(new ushort[]{13,13,14}));Check.Equal(3u,LocalItemRules.All(Assets()).Single(r=>r.Template.TemplateId==10).Count);
        var saved=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);Check.True(saved.Selected!.Gameplay.SpecialAssets.Items.IsEmpty);
        // 出售走同一套核对，重新发三件。
        f=await LocalGmGameTests.New("shortcut-pet-sale",owner.Id);
        for(int i=0;i<2;i++)f.Apply(await f.Executor(specialItems:Product).ExecuteAsync(new LocalGmCommand("//item 20 1",Guid.NewGuid().ToString("N")),f.Context,default));
        executor.States=[f.Account,f.Assets];executor.Inner=new LocalCommerceExecutor(f.Store,catalog,new Items(),new FoundationExecutor());
        await owner.SubmitAsync(new RoomStart());sent.Clear();long gold=Assets().Gold;
        done=await service.RunAsync("sell 0 2",default);Check.True(done.Ok,done.Text);Check.Equal(0,Pets().Length);
        Check.Equal(gold+2L*catalog.SalePrice(20),Assets().Gold);Check.True(sent.SequenceEqual(new ushort[]{13,13,14}));
        // 两个窗口：没认领时不猜，认领后只用对应的那个。
        var g=await LocalGmGameTests.New("shortcut-second",other.Id);executor.States=[g.Account,g.Assets];await other.SubmitAsync(new RoomStart());
        sessions.Add(other);
        Check.True((await service.RunAsync("pickup",default)).Text.Contains("再按一次",StringComparison.Ordinal));
        LocalShortcutService.Bind(owner,77);LocalShortcutService.Bind(other,78);
        Check.True((await service.RunAsync("pickup #99",default)).Text.Contains("再按一次",StringComparison.Ordinal));
        Check.True((await service.RunAsync("pickup #77",default)).Text.Contains("副本房间",StringComparison.Ordinal));
        Check.True(!(await service.RunAsync("pickup #x",default)).Ok);
        byte[] bind=new PacketWriter(8).U32(LocalSelfLoopPackets.BindMagic).U32(9).Bytes();
        LocalSelfLoopPackets.Validate(bind);Check.Equal(9u,LocalSelfLoopPackets.ReadBind(bind));
        byte[] warp=new PacketWriter(20).U32(LocalSelfLoopPackets.WarpMagic).U32(39).U32(0).U32(582).U32(177).Bytes();
        LocalSelfLoopPackets.Validate(warp);Check.Equal(new LocalTeleportRequest(0,0,0,39,0,582,177),LocalSelfLoopPackets.ReadWarp(warp));
        Check.Throws<ProtocolException>(()=>LocalSelfLoopPackets.Validate(warp[..^1]));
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
        // 商店编号不参与出售，仍按实际库存核对数量。
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalSellCommand(61,0,0,[new(0,9,2)]))).Result);
        Check.True(!(await service.RunAsync("sell 0",default)).Ok);
        Check.True(!(await service.RunAsync("sell 253",default)).Ok); // 没选品质 1
        grade=null;Check.True(!(await service.RunAsync("sell 255",default)).Ok);grade=1;
        address=IPAddress.Parse("192.168.1.9");Check.True(!(await service.RunAsync("sell 2",default)).Ok);address=IPAddress.Loopback;
        Check.True(!(await service.RunAsync("pickup",default)).Ok);Check.True(!(await service.RunAsync("left",default)).Ok);
        Check.True((await service.RunAsync("clear",default)) is {Ok:false} town&&town.Text.Contains("副本房间",StringComparison.Ordinal));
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
        Check.Bytes(LocalServerNoticePackets.SystemLine("目前无法分解"),replies.Single().Body);
        Check.True(LocalItemRules.SameAssets(locked,await store.ReadAssetsAsync(Account(owner),default)));
        var second=await Run(owner,new LocalNpcBuyCommand(64,20,0,1,2));Check.Equal(LocalCommerceStatus.Bought,second.Result);
        sent.Clear();replies.Clear();
        var parts=await service.RunAsync("disjoint 2",default);Check.True(parts.Ok,parts.Text);Check.Equal(1,Gear());
        Check.True(sent.SequenceEqual(new ushort[]{26,13,251,14,488}));
        Check.Equal((byte)1,replies[0].Class);
        var material=LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(r=>r.Template.TemplateId==10);
        Check.Bytes(LocalCommercePackets.Disassembled(0,ushort.MaxValue,[10],[(material.Slot,10u,1u)]),replies[0].Body);
        Check.Bytes(LocalItemProtectionPackets.EquipmentLocked(0,9),replies[2].Body);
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
