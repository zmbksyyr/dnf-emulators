using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ancient hero lucky box host committed inventories precede result and failure has notice",Opening);
        yield return("Ancient hero lucky box N86 named prize after commit deduplicates ten results and skips replay",NamedPrize);
        yield return("Ancient hero lucky box native ten-open publishes merged stacks and source clear before ACK1829",NativeDelta);
        yield return("Ancient hero lucky box finish is read-only and existing heartbeat restores gauge",FinishAndHeartbeat);
        yield return("Ancient hero lucky box1831 TCP reads the current gauge without opening or replaying a reward",GaugeQuery);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand;
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town,true)];}
    private sealed class Executor:ICommandExecutor
    {
        public LocalAncientHeroLuckyBoxStatus Status=LocalAncientHeroLuckyBoxStatus.Opened;
        public string? Reason;
        public int Opens;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("Seed",new Boot(seed.Account,seed.Assets)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalHeartbeatCommand)
                return ValueTask.FromResult(new CommandEffect("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Heartbeat,account)));
            if(command is not LocalAncientHeroLuckyBoxOpenCommand)throw new InvalidOperationException("Unexpected host command");
            Opens++;
            return ValueTask.FromResult(new CommandEffect("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(Status,
                account,context.Snapshot.Get<LocalAssetsSnapshot>(),[new(1,1,490709560,2,0,0)],Reason)));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static RouteContext Context(GameSession owner,List<WirePacket> frames)=>new(owner,(raw,_)=>
    {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);

    private static async Task Opening()
    {
        var f=await QuestCinematicTests.Fixture.Create("ancient-hero-host");var executor=new Executor();
        await using var owner=new GameSession(8,executor);await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new Seed(f.Account,f.Assets with {TreasureGauge=990}));
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(x=>x.Key.Opcode==1829).Value;
        var request=Packet(1829,Convert.FromHexString("8819D1840000000060C9DC6900006600A79C3F1D00000000"));
        await handler.HandleAsync(request,context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(0,13),(1,1829),(0,1987)}));
        Check.Equal(194,frames[2].Body.Length);Check.Equal((byte)1,frames[2].Body[0]);Check.Bytes([222,3,0,0],frames[3].Body);
        foreach(var status in new[]{LocalAncientHeroLuckyBoxStatus.Rejected,LocalAncientHeroLuckyBoxStatus.PersistenceFailure,LocalAncientHeroLuckyBoxStatus.Replay})
        {
            executor.Status=status;executor.Reason="Asset destination category is full";frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.Bytes([0,210,0],frames.Single(x=>x.Class==1).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("圣者遗物箱开启失败：物品栏对应分类空间不足，请整理背包后再开启。"),frames.Last().Body);
            Check.Equal((ushort)488,frames.Last().Opcode);
        }
        executor.Status=LocalAncientHeroLuckyBoxStatus.LeaseLost;frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));Check.Equal(0,frames.Count);
    }

    private static async Task NamedPrize()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();
        await using var owner=new GameSession(8,new LocalAncientHeroLuckyBoxExecutor(f.Store,
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),new Executor(),random:_=>0));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new Seed(f.Account,f.Assets));
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        using var notices=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
        notices.Register(owner);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([],notices).Single(x=>x.Key.Opcode==1829).Value;
        ushort source=LocalAncientHeroLuckyBoxTests.Request(f.Assets).SourceSlot;
        var request=Packet(1829,new PacketWriter().Raw(new byte[13]).U8(1).U16(source).U32(490708135).I32(9).Bytes());
        await handler.HandleAsync(request,context,default);
        Check.True(frames.TakeLast(3).Select(x=>x.Opcode).SequenceEqual(new ushort[]{1829,1987,86}));
        Check.Bytes(LocalGiftNoticePackets.NamedGift(f.Account.Selected!.Name,490708135,30),frames.Single(x=>x.Opcode==86).Body);
        frames.Clear();await handler.HandleAsync(request,context,default);
        Check.True(!frames.Any(x=>x.Opcode==86));
    }

    private static async Task NativeDelta()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();
        await using var owner=new GameSession(8,new LocalAncientHeroLuckyBoxExecutor(f.Store,
            new LocalAncientHeroLuckyBoxTests.Catalog(),new LocalAncientHeroLuckyBoxTests.Towns(),new Executor(),random:n=>n-1));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new Seed(f.Account,f.Assets));
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(x=>x.Key.Opcode==1829).Value;
        ushort source=LocalAncientHeroLuckyBoxTests.Request(f.Assets).SourceSlot;
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            for(int run=0;run<2;run++)
            {
                frames.Clear();
                var request=new PacketWriter().Raw(new byte[13]).U8(1).U16(source).U32(490708135).I32(9-run).Bytes();
                await handler.HandleAsync(Packet(1829,request),context,default);
                Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(1,1829),(0,1987)}));
                var delta=frames[0].Body;
                Check.Equal(3+2*153,delta.Length);Check.Bytes([0,2,0],delta[..3]);
                Check.Equal(source,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3)));
                Check.Equal(run==0?490708135u:uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5)));
                Check.Equal(run==0?10u:0u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(9)));
                Check.Equal(22u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(5+153)));
                Check.Equal(run==0?33u:66u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(9+153)));
                Check.Equal(194,frames[1].Body.Length);Check.Equal((byte)1,frames[1].Body[0]);
                Check.Equal((run+1)*100,BinaryPrimitives.ReadInt32LittleEndian(frames[2].Body));
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task GaugeQuery()
    {
        var f=await LocalAncientHeroLuckyBoxTests.Create();var executor=new Executor();
        await using var owner=new GameSession(8,new LocalAssetsExecutor(f.Store,executor));
        await f.Reconnect(owner.Id);
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var request=Packet(1831,new byte[13]);
        var routes=new RouteRegistry(LocalAncientHeroLuckyBoxModule.Routes([]));
        Check.True(routes.TryGet(request.Key,out var handler));
        await owner.SubmitAsync(new Seed(f.Account with {Phase=LocalEntryPhase.TownLoading},f.Assets));
        await handler.HandleAsync(request,context,default);
        Check.Equal(0,frames.Count);
        await owner.SubmitAsync(new Seed(f.Account,f.Assets));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},routes,new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        foreach(var gauge in new[]{0,900,990,990})
        {
            // Change the fixture independently of the window request and the cached projection.
            f.Sql($"UPDATE local_entry_accounts SET treasure_gauge={gauge}");
            var before=await f.Store.ReadAssetsAsync(f.Account,default);
            await LocalEntryTests.Send(socket,1831,request.Body,request.Sequence);
            var notice=await LocalEntryTests.ReadExpected(socket,0,1987,request.Sequence);
            Check.Bytes([(byte)(gauge&255),(byte)(gauge>>8),0,0],notice.Body);
            var after=await f.Store.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(before,after));Check.Equal(before.AccountRevision,after.AccountRevision);
            Check.Equal(before.Revision,after.Revision);Check.Equal((uint)gauge,after.TreasureGauge);
        }
        // The next response must be the finish confirmation, with no extra query ACK or inventory updates.
        await LocalEntryTests.Send(socket,1830,new byte[13],124);
        Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,1830,124)).Body);
        Check.Equal(0,executor.Opens);
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(Packet(1831,new byte[12]),context,default));
        await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));
        Check.Equal(0,frames.Count);
    }

    private sealed class Ping:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1715,packet.Sequence,
                LocalEntryPackets.PingAccepted(123)),token);
            return new("LocalPing");
        }
    }
    private static async Task FinishAndHeartbeat()
    {
        var f=await QuestCinematicTests.Fixture.Create("ancient-hero-heartbeat");var executor=new Executor();
        await using var owner=new GameSession(8,executor);await f.Reconnect(owner.Id);
        await owner.SubmitAsync(new Seed(f.Account,f.Assets with {TreasureGauge=730}));
        var routes=LocalAncientHeroLuckyBoxModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715),new Ping())]).ToArray();
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var finish=routes.Single(x=>x.Key.Opcode==1830).Value;
        await finish.HandleAsync(Packet(1830,Enumerable.Repeat((byte)0xAA,13).ToArray()),context,default);
        Check.Equal(0,executor.Opens);Check.Equal(1,frames.Count);Check.Bytes([1],frames[0].Body);
        var ping=routes.Single(x=>x.Key.Opcode==1715).Value;frames.Clear();
        await ping.HandleAsync(Packet(1715,[]),context,default);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1715}));
        // A selected character has no openable town UI; don't project before town ready.
        await owner.SubmitAsync(new Seed(f.Account with {Phase=LocalEntryPhase.Selected},f.Assets with {TreasureGauge=730}));
        frames.Clear();await ping.HandleAsync(Packet(1715,[]),context,default);Check.Equal(1,frames.Count);Check.Equal(0,executor.Opens);
    }
}
