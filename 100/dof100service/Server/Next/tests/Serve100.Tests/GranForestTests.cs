using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class GranForestTests
{
    // Independent synthetic resource grammar, not an original capture or production output.
    private const string Town="""
        [area]
        0 `synthetic/outdoor.map`
        [need level]
        1
        `[normal]`
        [/area]
        [area]
        1 `synthetic/seria_room.map`
        [need level]
        1
        `[gate]` 450 234
        [/area]
        [area]
        2 `synthetic/entrance.map`
        [need level]
        1
        `[dungeon gate]` 2
        [/area]
        """;
    private const string Outdoor="[town movable area]\n10 196 90 142 38 2 622 196 0 0 38 1\n[/town movable area]";
    private const string Room="[town movable area]\n858 103 30 300 38 0 433 311 0 0 -1 -1\n[/town movable area]";
    private const string Entrance="[town movable area]\n1 193 80 160 -1 -1 1040 157 90 185 38 0\n[/town movable area]";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gran synthetic route validates entrance selector and return without granting other regions",RouteRules);
        yield return("Gran native dungeon fields independently consume entry info map actors and display",WireFields);
        yield return("Gran real TCP entrance selector entry load duplicate and motion preserve durable return point",EntryLoop);
        yield return("Gran replacement owner cannot inherit an earlier selector or dungeon run",Replacement);
        yield return("Gran loaded run disconnect and normal server restart recover the entrance without inherited permission",Reconnect);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Gran actual PVF worldmap2 and real TCP entry use the actual initial map and monster rows",ActualResources);}
    private static LocalTownRoutes Routes()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance);
    private static Task RouteRules()
    {
        var r=Routes();Check.Equal(3,r.Prepare());Check.Equal((int?)2,r.DungeonGate(38,2));
        Check.True(r.AllowsTransition(new(38,0,104,227,5),new(38,2,1085,249,5),1));
        Check.True(r.AllowsTransition(new(38,2,1085,249,5),new(38,0,104,227,5),1));
        Check.True(!r.AllowsTransition(new(38,1,450,234,5),new(38,2,1085,249,5),1));
        Check.True(!r.AllowsTransition(new(38,0,104,227,5),new(38,3,1085,249,5),1));
        Check.True(!r.AllowsTransition(new(38,0,104,227,5),new(38,2,1085,249,5),0));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance.Replace("38 0","38 3",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance.Replace("-1 -1","-1 0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room,Entrance+Entrance));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town,Outdoor,Room));
        Check.Throws<InvalidDataException>(()=>LocalTownRoutes.Parse(Town.Replace("`[dungeon gate]` 2","`[dungeon gate]` 3",StringComparison.Ordinal),Outdoor,Room,Entrance));
        return Task.CompletedTask;
    }
    private static Task WireFields()
    {
        var run=new LocalDungeonWireRun(3,0,3,0,0,1,58548,0x11223344,[new(1,5,0),new(2,5,3)]);
        byte[] info=LocalDungeonPackets.Info(run);
        Check.Bytes(Convert.FromHexString("03000000000000000300FFFF000000000C000000FFFFFFFF000000000000000000000000"),info);
        byte[] map=LocalDungeonPackets.Start(run);Check.Equal(65,map.Length);
        Check.Equal((byte)0,map[0]);Check.Equal((byte)1,map[1]);Check.Equal(0x11223344U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(3)));
        Check.Equal((byte)2,map[7]);Check.Equal((byte)1,map[13]);Check.Equal(58548U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(14)));
        Check.Equal((byte)2,map[18]);Check.Equal((ushort)402,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(25)));
        Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(27)));Check.Equal((byte)5,map[31]);Check.Equal((byte)0,map[32]);
        Check.Equal((ushort)403,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(46)));Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(48)));
        Check.Equal((byte)3,map[53]);Check.Bytes([0,0,0,255],map[61..]);
        Check.Bytes([1,3,7,0],LocalDungeonPackets.EntryAccepted(7));Check.Bytes([0,4,0,0],LocalDungeonPackets.EntryRejected());
        Check.Equal(87,LocalDungeonPackets.Loaded(1,0).Length);
        Check.True(LocalDungeonPackets.NormalOptions(RequestParser.Enter(EntryBody())));
        var special=EntryBody();special[4]=1;Check.True(!LocalDungeonPackets.NormalOptions(RequestParser.Enter(special)));
        Check.Throws<ProtocolException>(()=>LocalDungeonPackets.ReadLoaded(new byte[7]));
        var view=LocalEntryModule.View(new(7,0,"测试",0,1,0,0,new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,38,2,1085,249,5,0,new string('A',64)));
        byte[] add=LocalEntryPackets.ActorDisplayAdd(view);
        Check.Equal((byte)0,add[9]);uint size=BinaryPrimitives.ReadUInt32LittleEndian(add.AsSpan(12));Check.Equal(4U,size);
        Check.Bytes(Encoding.GetEncoding("GB18030").GetBytes("测试"),add.AsSpan(16,(int)size).ToArray());
        Check.Equal((byte)0,add[20]);Check.Equal((byte)1,add[21]);Check.Equal(38,add.Length);
        return Task.CompletedTask;
    }
    private static async Task EntryLoop()
    {
        await using var f=await Fixture.Create();using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"GRANLOOP",2);
        await Ready(socket,3);await LocalEntryTests.Send(socket,15,new byte[4],10);
        Check.Bytes([0,4],(await LocalEntryTests.ReadExpected(socket,1,15,10)).Body);
        await EntranceReady(socket,id);
        var before=f.Account;await Selector(socket,20);
        await LocalEntryTests.Send(socket,16,EntryBody(99),21);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(socket,1,16,21)).Body);
        await LocalEntryTests.Send(socket,16,EntryBody(),22);
        await EntryReplies(socket,22,id);uint seed=f.Owner.Snapshot.Get<LocalDungeonState>()!.Seed;
        Check.Equal(LocalDungeonPhase.Loading,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,16,EntryBody(),23);
        Check.Bytes([1,3,(byte)id,(byte)(id>>8)],(await LocalEntryTests.ReadExpected(socket,1,16,23)).Body);
        await LocalEntryTests.Send(socket,120,[],24);await LocalEntryTests.ReadExpected(socket,1,120,24);
        Check.Equal(seed,f.Owner.Snapshot.Get<LocalDungeonState>()!.Seed);
        await LocalEntryTests.Send(socket,37,new byte[8],25);
        await LocalEntryTests.ReadExpected(socket,1,37,25);Check.Equal(87,(await LocalEntryTests.ReadExpected(socket,0,37,25)).Body.Length);
        foreach(ushort opcode in new ushort[]{30,120,36,3})await LocalEntryTests.ReadExpected(socket,0,opcode,25);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(socket,37,new byte[16],26);await LocalEntryTests.ReadExpected(socket,1,37,26);
        await LocalEntryTests.Send(socket,35,LocalEntryTests.Position(999,300),27);
        await LocalEntryTests.Send(socket,120,[],28);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(socket,1,120,28)).Body);
        Check.Equal(before.Selected,f.Account.Selected);
        var durable=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.True(durable.Selected is not null);
        Check.Equal(before.Selected! with { Stats=durable.Selected!.Stats },durable.Selected);
        Check.True(before.Selected.Stats.Values.OrderBy(x=>x.Key).SequenceEqual(durable.Selected.Stats.Values.OrderBy(x=>x.Key)));
        Check.Equal((ushort)2,durable.Selected.Area);
    }
    private static async Task Replacement()
    {
        await using var f=await Fixture.Create();using var old=await f.Open();
        await LocalEntryTests.List(old);ushort id=await LocalEntryTests.Create(old,"GRANOWNER",2);await Ready(old,3);
        await EntranceReady(old,id);await Selector(old,20);
        using var replacement=await f.Open();await LocalEntryTests.List(replacement);await Ready(replacement,30);
        Check.Equal(LocalDungeonPhase.Idle,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await LocalEntryTests.Send(replacement,16,EntryBody(),34);
        Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(replacement,1,16,34)).Body);
        await Selector(replacement,35);await LocalEntryTests.Send(replacement,16,EntryBody(),36);await EntryReplies(replacement,36,id);
        Check.True(f.Owner.Snapshot.Active);
    }
    private static async Task Reconnect()
    {
        string folder=Path.Combine(Program.Work,"gran-restart-"+Guid.NewGuid().ToString("N"));ushort id;
        await using(var first=await Fixture.Create(folder:folder))
        {
            using(var s=await first.Open())
            {
                await LocalEntryTests.List(s);id=await LocalEntryTests.Create(s,"GRANRESTORE",2);await Ready(s,3);
                await EntranceReady(s,id);await Selector(s,20);await LocalEntryTests.Send(s,16,EntryBody(),21);await EntryReplies(s,21,id);
                await LocalEntryTests.Send(s,37,new byte[8],22);await Until(s,0,3);
                Check.Equal(LocalDungeonPhase.Ready,first.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            }
            using var reconnect=await first.Open();await LocalEntryTests.List(reconnect);await Ready(reconnect,30);
            Check.Equal((ushort)2,first.Account.Selected!.Area);Check.Equal((ushort)1085,first.Account.Selected.X);
            Check.Equal(LocalDungeonPhase.Idle,first.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            await LocalEntryTests.Send(reconnect,16,EntryBody(),34);
            Check.Bytes([0,4,0,0],(await LocalEntryTests.ReadExpected(reconnect,1,16,34)).Body);
        }
        await using var restarted=await Fixture.Create(folder:folder);using var after=await restarted.Open();
        await LocalEntryTests.List(after);await Ready(after,40);
        Check.Equal((ushort)2,restarted.Account.Selected!.Area);Check.Equal((ushort)1085,restarted.Account.Selected.X);
        Check.Equal(LocalDungeonPhase.Idle,restarted.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        await Selector(after,44);await LocalEntryTests.Send(after,16,EntryBody(),45);await EntryReplies(after,45,id);
    }
    private static async Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var p=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalDungeonCatalog(p);
        Check.True(catalog.Available(2,1).Contains(3));Check.True(!catalog.Available(2,1).Contains(5));
        Check.True(catalog.Available(1,100).IsEmpty);Check.True(catalog.Get(2,5,1) is null);
        var d=catalog.Get(2,3,1)!;Check.Equal((byte)1,d.MinimumLevel);Check.Equal((byte)0,d.MazeIndex);
        Check.Equal(58548U,d.Start.MapId);Check.Equal((byte)0,d.Start.X);Check.Equal((byte)1,d.Start.Y);
        Check.True(d.Start.Monsters.Length>0);Check.True(d.Start.Monsters.All(m=>m.Level==5));
        var routes=new LocalTownRoutes(p);routes.Prepare();var templates=new LocalCharacterTemplates(p);templates.Prepare();
        await using var f=await Fixture.Create(routes,catalog,templates);using var s=await f.Open();
        await LocalEntryTests.List(s);ushort id=await LocalEntryTests.Create(s,"ACTUALGRAN",2);await Ready(s,3);
        await EntranceReady(s,id);await Selector(s,20);await LocalEntryTests.Send(s,16,EntryBody(),21);
        await EntryReplies(s,21,id,checked((byte)d.Start.Monsters.Length));
        await LocalEntryTests.Send(s,37,new byte[8],22);await Until(s,0,3);
        Check.Equal(LocalDungeonPhase.Ready,f.Owner.Snapshot.Get<LocalDungeonState>()!.Phase);
    }
    private static byte[] EntryBody(uint id=3)
    {var b=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(b,id);b[9]=255;b[10]=255;return b;}
    private static async Task Ready(Socket s,ushort sequence)
    {
        await LocalEntryTests.Send(s,4,[0,0],sequence);await LocalEntryTests.ReadExpected(s,1,4,sequence);await LocalEntryTests.ReadExpected(s,0,1378,sequence);
        await LocalEntryTests.Send(s,120,[],++sequence);await Until(s,0,24);
        await LocalEntryTests.Send(s,120,[],++sequence);await LocalEntryTests.ReadExpected(s,1,120,sequence);await LocalEntryTests.ReadExpected(s,0,2,sequence);
    }
    private static async Task EntranceReady(Socket s,ushort id)
    {
        await LocalEntryTests.Send(s,1418,[],11);await LocalEntryTests.ReadExpected(s,1,1418,11);await Until(s,0,24);
        // Source-observed failure fields, encoded as an independent synthetic request; not a raw capture.
        var b=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(b,38);b[4]=2;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(5),1085);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7),249);
        b[9]=5;BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(10),38);
        await LocalEntryTests.Send(s,36,b,12);var area=await LocalEntryTests.ReadExpected(s,0,23,12);
        Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(area.Body));Check.Equal((byte)2,area.Body[6]);await LocalEntryTests.ReadExpected(s,0,24,12);
    }
    private static async Task Selector(Socket s,ushort seq)
    {
        await LocalEntryTests.Send(s,15,new byte[4],seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(s,1,15,seq)).Body);
        await LocalEntryTests.ReadExpected(s,0,36,seq);Check.Bytes([1,0,3,0,0,0,1],(await LocalEntryTests.ReadExpected(s,0,5,seq)).Body);
        Check.Equal(47,(await LocalEntryTests.ReadExpected(s,0,27,seq)).Body.Length);
    }
    private static async Task EntryReplies(Socket s,ushort seq,ushort actor,byte monsterCount=2)
    {
        foreach(var pair in new (byte Class,ushort Op)[]{(0,9),(1,16),(0,5),(0,2),(0,2),(0,28),(0,29),(0,36),(0,2),(0,9),(0,120)})
        {
            var p=await LocalEntryTests.ReadExpected(s,pair.Class,pair.Op,seq);
            if(pair.Op==28){Check.Equal(36,p.Body.Length);Check.Equal(3U,BinaryPrimitives.ReadUInt32LittleEndian(p.Body));}
            if(pair.Op==29){Check.Equal(58548U,BinaryPrimitives.ReadUInt32LittleEndian(p.Body.AsSpan(14)));Check.Equal(monsterCount,p.Body[18]);Check.Equal(23+21*monsterCount,p.Body.Length);}
            if(pair.Class==1)Check.Bytes([1,3,(byte)actor,(byte)(actor>>8)],p.Body);
        }
    }
    private static async Task Until(Socket s,byte cls,ushort op)
    {for(int i=0;i<20;i++){var p=await LocalEntryTests.Read(s);if(p.Class==cls && p.Opcode==op)return;}throw new InvalidOperationException("Expected packet was not received");}
    private sealed class SyntheticCatalog : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2 && level>=1 ? [3U] : [];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>Available(gate,level).Contains(id)
            ? new(3,1,0,3,0,new(0,1,58548,[new(1,5,0),new(2,5,3)])) : null;
    }
    internal sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}
        public required TcpServer Server {get;init;}
        public required LocalEntryModule Module {get;init;}
        public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];
        public GameSession Owner=>Sessions.Last(s=>s.Snapshot.Get<LocalAccountSnapshot>() is not null);
        public LocalAccountSnapshot Account=>Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(ILocalTownRoutes? routes=null,ILocalDungeonCatalog? catalog=null,
            ILocalCharacterTemplates? templates=null,string? folder=null)
        {
            folder??=Path.Combine(Program.Work,"gran-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            var store=new SqliteStateStore(Path.Combine(folder,"gran.db"));await store.InitializeLocalEntryAsync(default);
            var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));routes??=Routes();
            catalog??=new SyntheticCatalog();templates??=new LocalEntryTests.SyntheticTemplates();
            TcpServer? server=null;Fixture? fixture=null;
            var module=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n"),()=>server!.GamePort);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(module.Routes(),false),sink,NullLogger.Instance,
                ()=>{var session=new GameSession(8,new ChannelEntryExecutor(new LocalDungeonExecutor(store,routes,catalog,
                    new LocalEntryExecutor(store,templates,routes))));fixture!.Sessions.Add(session);return session;},module);
            fixture=new(){Store=store,Server=server,Module=module,Sink=sink};await server.StartAsync();return fixture;
        }
        public async Task<Socket> Open()
        {var s=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await s.ConnectAsync(IPAddress.Loopback,Server.GamePort);await LocalEntryTests.ReadLogin(s,Server.GamePort);return s;}
        public async ValueTask DisposeAsync(){await Server.DisposeAsync();Module.Dispose();await Sink.DisposeAsync();}
    }
}
