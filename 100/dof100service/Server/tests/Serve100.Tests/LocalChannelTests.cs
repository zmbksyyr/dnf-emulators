using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalChannelTests
{
    private const string Prefix="[dungeon]\n`[pvp]`\n`Synthetic duel`\n[/dungeon]\n";
    private const string Town="19 `Synthetic town` 1 `[town]` 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 ``";
    private const string Free="501 `Synthetic free` 13 `[pvp]` 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 ``";
    // Distinct opaque fields catch off-by-one edits around the native min/max columns.
    private const string Ranked="252 `Synthetic ranked` 8 `[pvp]` 1 2 3 4 5 50 90 8 9 10 11 ``";
    private const string RankedPublished="252 `无双决斗场` 8 `[none]` 1 2 3 4 5 50 100 8 9 10 11 ``";
    private static string Script=>Prefix+"[server] 1\n"+Town+"\n251 `Synthetic unused` 40 `[crack]` 0\n"+Free+"\n"+Ranked+"\n[/server]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Local channel catalog preserves confirmed ids and types and refuses invalid source rows",Catalog);
        yield return("Published full channel catalog lists all confirmed rows with distinct actual endpoints",FullCatalog);
        yield return("Native restricted channel fallback offers ordinary game endpoints to the character selector",RestrictedChannelFallback);
        yield return("CH34 TCP two accounts receive each other's town actors and movement",TownPeers);
        yield return("CH251 TCP lobby peers see chat and free rooms, with room messages isolated until exit",FreeDuelPeers);
        yield return("Evildom War channel 62 real TCP admits type 54 and serves the roster",EvildomWar);
        yield return("Semi-raid channel TCP login and selection use Black Crow, Exile and Evildom recruiting towns",SemiRaidChannels);
        if(File.Exists(Path.Combine(Program.Root,"Data/Pvf/Script.pvf")))
            yield return("Wuling channel 55 TCP admits type 56 and selects PVF 117/0 without leaking into CH69; both room exits reach 117/1",Wuling);
        yield return("Native channel script uses GBK labels, separate categories and real town and raid identities",NativeNames);
        yield return("Local channel directory has independent fixed byte fields and distinct actual ports",DirectoryBytes);
        yield return("GM channel settings filter directory and reconnect lists and refuse disabled channel connections",ChannelAvailability);
        yield return("Local channel endpoints reject duplicate configured ports",EndpointConfiguration);
        yield return("Local legacy501 configuration preserves endpoint and rejects ambiguous aliases",LegacyConfiguration);
        yield return("Real TCP legacy501 configuration starts published251 listener only",LegacyEndpoint);
        yield return("Real TCP local channel endpoints retain their identities and disposal releases every listener",Endpoints);
    }

    private static Task Catalog()
    {
        var catalog=LocalChannelCatalog.Parse(Script);
        Check.True(catalog.Entries.Select(c=>(c.Id,c.Type)).SequenceEqual(new (ushort,byte)[]{(19,22),(251,13),(252,8)}));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string published=Encoding.GetEncoding(936).GetString(catalog.ChannelScript);
        Check.Equal("[dungeon]\n  `[south_bel_myre]` `贝尔玛尔公国南部`\n[/dungeon]\n[dungeon]\n  `[none]` `自由练习场`\n[/dungeon]\n[server]\n0\n"
            +Town.Replace("19 `Synthetic town` 1 `[town]`","19 `贝尔玛尔公国南部` 22 `[south_bel_myre]`",StringComparison.Ordinal)+"\n"
            +Free.Replace("501 `Synthetic free` 13 `[pvp]`","251 `自由练习场` 13 `[none]`",StringComparison.Ordinal)+"\n"+RankedPublished+"\n[/server]\n",published);
        // Independently read the native level columns; the old 50..90 row must
        // reject level100 while the published row admits both supported edges.
        var fields=published.Split('\n').Single(line=>line.StartsWith("252 ",StringComparison.Ordinal))
            .Split("`[none]`",StringSplitOptions.None)[1].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        int minimum=int.Parse(fields[5]),maximum=int.Parse(fields[6]);
        int legacyMaximum=int.Parse(Ranked.Split("`[pvp]`",StringSplitOptions.None)[1]
            .Split(' ',StringSplitOptions.RemoveEmptyEntries)[6]);
        Check.True(100>legacyMaximum && 50>=minimum && 50<=maximum && 100>=minimum && 100<=maximum);
        Check.True(49<minimum && 101>maximum);
        Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Parse(published).ChannelScript);
        var mutable=catalog.ChannelScript;mutable[0]=0;Check.Equal((byte)'[',catalog.ChannelScript[0]);
        foreach(string invalid in new[]{Script.Replace(Free+"\n","",StringComparison.Ordinal),
            Script.Replace(Free,Free+"\n"+Free,StringComparison.Ordinal),
            Script.Replace("13 `[pvp]`","8 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("8 `[pvp]`","15 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("1 `[town]`","8 `[town]`",StringComparison.Ordinal),
            Script.Replace(Free,"501 malformed",StringComparison.Ordinal),
            Script.Replace(Ranked,"252 `ranked` 8 `[pvp]`",StringComparison.Ordinal),
            Script.Replace("50 90","50 bad",StringComparison.Ordinal),
            Script.Replace("[/server]","",StringComparison.Ordinal),Script+"[server] 2\n[/server]\n"})
            Check.Throws<InvalidDataException>(()=>LocalChannelCatalog.Parse(invalid));
        string path=Path.Combine(Program.Work,"synthetic-channel-"+Guid.NewGuid().ToString("N")+".etc");
        File.WriteAllText(path,Script,new UTF8Encoding(false));Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Read(path).ChannelScript);
        File.WriteAllBytes(path,[0xFF]);Check.Throws<DecoderFallbackException>(()=>LocalChannelCatalog.Read(path));
        Check.Throws<InvalidDataException>(()=>LocalChannelCatalog.Parse(new string('x',65537)));
        return Task.CompletedTask;
    }

    private static Task NativeNames()
    {
        string source=Script.Replace("Synthetic town","<4::channel_info_dname_0>",StringComparison.Ordinal)
            .Replace("Synthetic ranked","<chn_channel_info_045>",StringComparison.Ordinal);
        var catalog=LocalChannelCatalog.Parse(source,includeOculus:true,includeRaids:true,includeTowns:true);
        var bytes=catalog.ChannelScript;
        Check.True(bytes.AsSpan().IndexOf(Convert.FromHexString("B6B4B2ECD6AED1DB"))>=0);
        Check.True(bytes.AsSpan().IndexOf(Convert.FromHexString("B0C2D7C8C2EAB9A5BCE1D5BD28B5A5C8CB29"))>=0);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string text=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetString(bytes);
        Check.True(!text.Contains("#ch.",StringComparison.Ordinal)&&!text.Contains("<",StringComparison.Ordinal));
        Check.Equal(12,catalog.Entries.Count);
        var primary=text.Split('\n').Single(line=>line.StartsWith("19 ",StringComparison.Ordinal));
        var levels=primary.Split("`[south_bel_myre]`",StringSplitOptions.None)[1].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        Check.Equal("0",levels[5]);Check.Equal("100",levels[6]);
        var complete=catalog.Directory(id=>10000+id);
        Check.Bytes(ChannelDirectoryPackets.Directory([new(19,10019)]),
            catalog.Directory(id=>id==19?10019:throw new InvalidOperationException("Unexpected initial port"),localStartup:true));
        Check.Bytes(complete,catalog.Directory(id=>10000+id));
        var options=new ServerOptions();
        options.ConfigureLocalGameChannels(true,true);
        Check.Equal(10069,options.AdditionalGameChannels[LocalChannelCatalog.WeiyangId]);
        var admission=LocalEntryPackets.Login(10069,catalog.Entries.Single(row=>row.Id==69).Type);
        Check.Bytes(Convert.FromHexString("01010145"),admission.AsSpan(0,4).ToArray());
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10070,70));
        foreach(var (id,type,name,category) in new (ushort,byte,string,string)[]{
            (8,22,"皇都","ispin_island"),(24,22,"中央公园","central_park"),(150,22,"哈林","new_harlem"),
            (69,69,"云上长安","miang"),
            (63,63,"洞察之眼","oculus"),(67,67,"希洛克攻坚战","siroco_raid"),(68,68,"希洛克攻坚战(单人)","siroco_guide"),
            (76,76,"奥兹玛攻坚战","ozma_raid"),(78,78,"奥兹玛攻坚战(单人)","ozma_raid_single")})
        {
            Check.True(catalog.Entries.Single(row=>row.Id==id).Type==type);
            Check.True(text.Contains($"[dungeon]\n  `[{category}]` `{name}`\n[/dungeon]",StringComparison.Ordinal));
            Check.True(text.Contains($"\n{id} `{name}` {type} `[{category}]` 0 0 0 0 0 {(type==22?0:100)} 100 ",StringComparison.Ordinal));
        }
        Check.Bytes(bytes,LocalChannelCatalog.Parse(text,includeOculus:true,includeRaids:true,includeTowns:true).ChannelScript);
        return Task.CompletedTask;
    }

    private static Task RestrictedChannelFallback()
    {
        var server=new ServerOptions {NativeGameCodec=true,AliasAddresses=["127.0.0.2"]};
        Check.Equal("127.0.0.2",server.GameChannelAddress);
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        var previous=ChannelDirectoryPackets.AdvertisedAddress;
        try
        {
            ChannelDirectoryPackets.AdvertisedAddress=server.GameChannelAddress;
            var directory=catalog.Directory(LocalChannelCatalog.DefaultPort);
            int width=ChannelDirectoryPackets.AddressWidth;
            var normal=new HashSet<ushort>();
            for(int i=0;i<catalog.Entries.Count;i++)
            {
                int start=12+i*(32+width);
                var row=catalog.Entries[i];
                if(row.Type!=22)continue;
                Check.Equal("127.0.0.2",Encoding.ASCII.GetString(directory,start+28,width).TrimEnd('\0'));
                Check.Equal((uint)LocalChannelCatalog.DefaultPort(row.Id),BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(start+28+width)));
                normal.Add(row.Id);
            }
            Check.True(normal.Count>1&&normal.Contains(19)&&!normal.Contains(73)&&!normal.Contains(80));
        }
        finally{ChannelDirectoryPackets.AdvertisedAddress=previous;}
        server.NativeGameCodec=false;
        Check.Equal("127.0.0.1",server.GameChannelAddress);
        server.NativeGameCodec=true;server.AliasAddresses=[];
        Check.Equal("127.0.0.1",server.GameChannelAddress);
        server.AliasAddresses=["127.0.0.2"];server.RemoteAccess=true;server.AdvertisedAddress="192.0.2.9";
        Check.Equal("192.0.2.9",server.GameChannelAddress);
        return Task.CompletedTask;
    }

    private static Task FullCatalog()
    {
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),
            includeOculus:true,includeRaids:true,includeTowns:true,publishAll:true);
        Check.Equal(50,catalog.Entries.Count);
        ushort[] expected=[1,3,4,5,6,7,8,9,10,11,15,20,24,28,19,30,31,32,33,34,35,39,40,41,42,43,
            251,252,45,49,150,52,50,55,57,62,64,65,69,167,67,68,71,72,73,76,78,80,180,181];
        Check.True(catalog.Entries.Select(row=>row.Id).SequenceEqual(expected));
        Check.Equal((byte)22,catalog.Entries.Single(row=>row.Id==11).Type);
        Check.Equal((byte)34,catalog.Entries.Single(row=>row.Id==39).Type);
        Check.Equal((byte)56,catalog.Entries.Single(row=>row.Id==55).Type);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10055,55));
        Check.Equal((byte)69,catalog.Entries.Single(row=>row.Id==69).Type);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string text=Encoding.GetEncoding(936).GetString(catalog.ChannelScript);
        Check.True(text.Contains("[dungeon]\n  `[sujue]` `虚祖`\n[/dungeon]",StringComparison.Ordinal));
        Check.True(text.Contains("\n11 `虚祖` 22 `[sujue]` 0 0 0 0 0 0 100 0 0 0 0 ``\n",StringComparison.Ordinal));
        Check.True(text.Contains("\n251 `自由练习场` 13 `[none]` 0 0 0 0 0 50 100 0 0 0 0 ``\n",StringComparison.Ordinal));
        Check.Bytes(catalog.ChannelScript,LocalChannelCatalog.Parse(text,publishAll:true).ChannelScript);
        byte[] directory=catalog.Directory(id=>10000+id);
        Check.Equal(12+50*48+8,directory.Length);
        Check.Equal(50u,BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(8)));
        for(int index=0;index<50;index++)
        {
            int offset=12+index*48;
            Check.Equal("#ch."+expected[index],Encoding.ASCII.GetString(directory,offset,20).TrimEnd('\0'));
            Check.Equal(600u,BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(offset+20)));
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(offset+24)));
            Check.Equal((uint)(10000+expected[index]),BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(offset+44)));
        }
        var options=new ServerOptions{ChannelPort=7101,GamePort=11019};
        options.ConfigureLocalGameChannels(includeRaids:true,includeTowns:true,includeCatalog:true);
        Check.Equal(50,options.AdditionalGameChannels.Count+1);
        Check.Equal(10501,options.AdditionalGameChannels[251]);
        Check.Equal(10003,options.AdditionalGameChannels[3]);
        Check.Equal(10011,options.AdditionalGameChannels[11]);
        return Task.CompletedTask;
    }

    private static async Task TownPeers()
    {
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        string path=Path.Combine(Program.Work,"town-peers.db");
        var db=new SqliteStateStore(path);
        await db.InitializeLocalEntryAsync(default);
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[34]=0}};
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},options,NullLogger.Instance,catalog);
        var presence=System.Threading.Channels.Channel.CreateUnbounded<(ushort Actor,bool Online)>();
        world.PresenceChanged=(actor,_,online,_)=>presence.Writer.WriteAsync((actor,online));
        TcpServer? listener=null;
        using var module=new LocalEntryModule(db,catalog.ChannelScript,()=>listener!.GamePort,catalog,
            id=>listener!.GameChannelPort(id),world:world);
        var sink=new MemorySink();
        int serial=0;
        await using var server=new TcpServer(options,RouteRegistry.Foundation(module.Routes(),preserveEntryEvidence:false),
            sink,NullLogger.Instance,()=>new GameSession(8,new ChannelEntryExecutor(new LocalEntryExecutor(db,
                new LocalEntryTests.SyntheticTemplates()))){Account="town"+(Interlocked.Increment(ref serial)%2)},
            module,nativePartyNotices:true,nativeChannelInformation:true);
        listener=server;
        await server.StartAsync();
        ushort one=await Seed(server,"TownA"),two=await Seed(server,"TownB");
        await Check.Eventually(()=>server.ActiveConnections==0);
        // 新角色站在按角色独立的赛丽亚房间 38/1；同一公开区域 38/0 才互相可见。
        await UpdateSeeds(path,"area=0",2);
        async Task<(ushort Id,byte[] Profile)> Enter(Socket socket,ushort id)
        {
            await socket.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(34));
            await LocalEntryTests.ReadExpected(socket,0,1,0);
            Check.Equal((byte)22,(await LocalEntryTests.ReadExpected(socket,1,1,0)).Body[3]);
            await LocalEntryTests.List(socket);
            await LocalEntryTests.Send(socket,4,[0,0],3);
            await LocalEntryTests.ReadExpected(socket,1,4,3);
            await LocalEntryTests.ReadExpected(socket,0,1378,3);
            await LocalEntryTests.Send(socket,120,[],4);
            await LocalEntryTests.ReadExpected(socket,1,120,4);
            await LocalEntryTests.ReadExpected(socket,0,376,4);
            var profile=await LocalEntryTests.ReadExpected(socket,0,2,4);
            await LocalEntryTests.ReadExpected(socket,0,2,4);
            Check.Equal((byte)34,profile.Body[4]);
            foreach(ushort op in new ushort[]{124,120,22,23,53,24})await LocalEntryTests.ReadExpected(socket,0,op,4);
            await LocalEntryTests.ReadExpected(socket,0,3,0);
            return (id,profile.Body);
        }
        async Task Confirm(Socket socket)
        {
            await LocalEntryTests.Send(socket,120,[],5);
            await LocalEntryTests.ReadExpected(socket,1,120,5);
            await LocalEntryTests.ReadExpected(socket,0,2,5);
        }
        using var a=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var b=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        var first=await Enter(a,one);
        Check.True(!presence.Reader.TryPeek(out _));
        await Confirm(a);
        Check.Equal((first.Id,true),await presence.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        var second=await Enter(b,two);
        Check.True(first.Id!=second.Id);
        foreach(var (socket,other) in new[]{(a,second),(b,first)})
        {
            Check.Bytes(other.Profile,(await LocalEntryTests.ReadExpected(socket,0,2,0)).Body);
            // The plain test codec has no native Mode1 binding. PartyWorldTests covers native Mode1.
            await LocalEntryTests.ReadExpected(socket,0,3,0);
            var placement=await LocalEntryTests.ReadExpected(socket,0,23,0);
            Check.Equal(other.Id,BinaryPrimitives.ReadUInt16LittleEndian(placement.Body));
            Check.Bytes([38,0,0,0,0],placement.Body[2..7]);
        }
        await Confirm(b);
        Check.Equal((second.Id,true),await presence.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        foreach(var (source,target,id,x) in new[]{(a,b,first.Id,350),(b,a,second.Id,550)})
        {
            byte[] motion=LocalEntryTests.Position((ushort)x,234);
            await LocalEntryTests.Send(source,35,motion,6);
            Check.Bytes(new PacketWriter().U16(id).Raw(motion).Bytes(),(await LocalEntryTests.ReadExpected(target,0,22,0)).Body);
        }
        b.Dispose();
        Check.Equal(second.Id,BinaryPrimitives.ReadUInt16LittleEndian((await LocalEntryTests.ReadExpected(a,0,6,0)).Body));
        Check.Equal((second.Id,false),await presence.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task EvildomWar()
    {
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        const int id=62;
        Check.Equal((byte)54,catalog.Entries.Single(row=>row.Id==id).Type);
        Check.True(Encoding.GetEncoding(936).GetString(catalog.ChannelScript)
            .Contains("62 `魔界大战` 54 `[evildom_war]` ",StringComparison.Ordinal));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10062,62));
        var db=new SqliteStateStore(Path.Combine(Program.Work,"evildom-war.db"));
        await db.InitializeLocalEntryAsync(default);
        TcpServer? listener=null;
        using var module=new LocalEntryModule(db,catalog.ChannelScript,()=>listener!.GamePort,catalog,
            channel=>listener!.GameChannelPort(channel));
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[id]=0}},
            RouteRegistry.Foundation(module.Routes(),preserveEntryEvidence:false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new ChannelEntryExecutor(new LocalEntryExecutor(db,new LocalEntryTests.SyntheticTemplates()))),module);
        listener=server;
        await server.StartAsync();
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        var port=server.GameChannelPort(id);
        await client.ConnectAsync(IPAddress.Loopback,port);
        var login=await LocalEntryTests.ReadExpected(client,1,1,0);
        Check.Bytes([1,1,1,54,1],login.Body[..5]);
        Check.Equal((uint)port,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22)));
        await LocalEntryTests.List(client);
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task SemiRaidChannels()
    {
        var seed=await LocalGmGameTests.New("semi-raid-channels");
        await seed.Save(seed.Account.Selected! with {Level=100},seed.Assets);
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        TcpServer? listener=null;
        using var module=new LocalEntryModule(seed.Store,catalog.ChannelScript,()=>listener!.GamePort,catalog,
            channel=>listener!.GameChannelPort(channel));
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[73]=0,[71]=0,[62]=0,[49]=0,[52]=0,[167]=0,[80]=0}},
            RouteRegistry.Foundation(module.Routes(),preserveEntryEvidence:false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new ChannelEntryExecutor(new LocalEntryExecutor(seed.Store,new LocalEntryTests.SyntheticTemplates()))),module);
        listener=server;
        await server.StartAsync();
        // 未登记的频道类型拒绝登录。CH71 的类型是 72，不等于频道号；CH19 切回普通城镇，不能继承专线的初始城镇。
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Login(10071,70));
        foreach(var (id,type,town) in new (int,byte,uint)[]{(73,73,85),(71,72,93),(62,54,67),(49,39,48),(52,51,115),(167,71,79),(80,75,47),(19,1,0)})
        {
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            int port=server.GameChannelPort(id);
            await client.ConnectAsync(IPAddress.Loopback,port);
            var login=await LocalEntryTests.ReadExpected(client,1,1,0);
            Check.Equal(type,login.Body[3]);
            Check.Equal((uint)port,BinaryPrimitives.ReadUInt32LittleEndian(login.Body.AsSpan(22)));
            await LocalEntryTests.List(client);
            await LocalEntryTests.Send(client,4,[0,0],3);
            var select=await LocalEntryTests.ReadExpected(client,1,4,3);
            Check.Equal(town,BinaryPrimitives.ReadUInt32LittleEndian(select.Body.AsSpan(206)));
            await LocalEntryTests.ReadExpected(client,0,1378,3);
            await LocalEntryTests.Send(client,3,[1],4);
            await LocalEntryTests.ReadExpected(client,1,3,4);
            client.Dispose();await Check.Eventually(()=>server.ActiveConnections==0);
        }
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task Wuling()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);
        var seed=await LocalGmGameTests.New("ch55");
        await seed.Save(seed.Account.Selected! with {Level=100},seed.Assets);
        Check.True(towns.AllowsPosition(seed.Account.Selected!,new(117,0,474,234,0)),"CH55 PVF spawn 117/0");
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        TcpServer? listener=null;
        using var module=new LocalEntryModule(seed.Store,catalog.ChannelScript,()=>listener!.GamePort,catalog,
            channel=>listener!.GameChannelPort(channel));
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[55]=0,[69]=0}},
            RouteRegistry.Foundation(module.Routes(),preserveEntryEvidence:false),sink,NullLogger.Instance,
            ()=>new GameSession(8,new ChannelEntryExecutor(new LocalEntryExecutor(seed.Store,new LocalEntryTests.SyntheticTemplates(),towns))),module);
        listener=server;
        await server.StartAsync();
        foreach(var (channel,type,town,area) in new (int,byte,byte,byte)[]{(55,56,117,0),(69,69,38,1)})
        {
            using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            await client.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(channel));
            Check.Equal(type,(await LocalEntryTests.ReadExpected(client,1,1,0)).Body[3]);
            await LocalEntryTests.List(client);
            await LocalEntryTests.Send(client,4,[0,0],3);
            var selected=await LocalEntryTests.ReadExpected(client,1,4,3);
            Check.Equal(town,selected.Body[222]);
            await LocalEntryTests.ReadExpected(client,0,1378,3);
            await LocalEntryTests.Send(client,120,[],4);
            await LocalEntryTests.ReadExpected(client,1,120,4);
            foreach(ushort op in new ushort[]{376,2,2,124,9,120,22})await LocalEntryTests.ReadExpected(client,0,op,4);
            var position=await LocalEntryTests.ReadExpected(client,0,23,4);
            Check.Equal((uint)town,BinaryPrimitives.ReadUInt32LittleEndian(position.Body.AsSpan(2)));
            Check.Equal(area,position.Body[6]);
            await LocalEntryTests.ReadExpected(client,0,53,4);
            var scene=await LocalEntryTests.ReadExpected(client,0,24,4);
            Check.Bytes([town,area],scene.Body[..2]);
            if(channel==55)
            {
                Check.Bytes([0xDA,1,0xEA,0,0],position.Body[7..12]);
                Check.Bytes([0xDA,1,0xEA,0,0],scene.Body[6..11]);
            }
            await LocalEntryTests.Send(client,120,[],5);
            await LocalEntryTests.ReadExpected(client,1,120,5);
            await LocalEntryTests.ReadExpected(client,0,2,5);
            if(channel==55)
            {
                // chn_Gate_xian.map's door declares 1/1. Do not send the player to the old town.
                byte[] door=Convert.FromHexString("0100000001C201EA00057500000000000000000000");
                await LocalEntryTests.Send(client,36,door,6);
                await Scene(6,117,1,898,255);
                await LocalEntryTests.Send(client,36,door,7);
                await Scene(7,117,1,898,255);
                await LocalEntryTests.Send(client,36,Convert.FromHexString("2600000001C201EA00057500000001000000000000"),8);
                await Scene(8,38,1,450,234);
            }
            await LocalEntryTests.Send(client,1418,[],9);
            Check.Bytes([1,255,255,255,255],(await LocalEntryTests.ReadExpected(client,1,1418,9)).Body);
            if(channel==55)await Scene(9,117,1,898,255);
            else
            {
                var normal=towns.RoomExit(38,1,100)!;
                await Scene(9,(byte)normal.Town,(byte)normal.Area,normal.X,normal.Y);
            }
            await LocalEntryTests.Send(client,3,[1],10);
            await LocalEntryTests.ReadExpected(client,1,3,10);
            client.Dispose();await Check.Eventually(()=>server.ActiveConnections==0);

            async Task Scene(ushort sequence,byte expectedTown,byte expectedArea,ushort x,ushort y)
            {
                var p=(await LocalEntryTests.ReadExpected(client,0,23,sequence)).Body;
                Check.Equal((uint)expectedTown,BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(2)));
                Check.Equal(expectedArea,p[6]);
                Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(7)));
                Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(9)));
                var t=(await LocalEntryTests.ReadExpected(client,0,24,sequence)).Body;
                Check.Bytes([expectedTown,expectedArea],t[..2]);
                Check.Bytes(p[7..12],t[6..11]);
            }
        }
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static async Task ChannelAvailability()
    {
        string file=Path.Combine(Program.Work,"channel-settings-"+Guid.NewGuid().ToString("N")+".json");
        ushort[] published=[8,19,24,39,251,252];
        var settings=new LocalChannelSettings(file,published);
        Check.Equal(6,settings.EnabledCount);
        Check.True(settings.IsEnabled(19)&&settings.IsEnabled(251)&&!settings.IsEnabled(999)&&!settings.IsEnabled(0));
        Check.Throws<InvalidDataException>(()=>settings.Save([8,65000]));
        var (count,total)=settings.Save([8]);
        Check.Equal(2,count);Check.Equal(6,total);
        Check.True(settings.IsEnabled(8)&&settings.IsEnabled(19)&&!settings.IsEnabled(24)&&!settings.IsEnabled(252));
        Check.True(File.Exists(file));
        var reopened=new LocalChannelSettings(file,published);
        Check.Equal(2,reopened.EnabledCount);
        Check.True(reopened.IsEnabled(8)&&reopened.IsEnabled(19)&&!reopened.IsEnabled(24));
        File.WriteAllText(file,"not json");
        var recovered=new LocalChannelSettings(file,published);
        Check.Equal(6,recovered.EnabledCount);
        // 只留主入口时 19 自动保留；空列表不会把频道全关掉。
        Check.Equal(1,recovered.Save([]).Enabled);
        Check.True(recovered.IsEnabled(19)&&!recovered.IsEnabled(8));
        recovered.Save([19,251]);

        // 目录与重连目录都按已开放频道过滤；重连只保留开放的城镇线。
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        Check.Equal(50,catalog.Rows.Count);
        var allowed=new HashSet<ushort>{19,30,39,67};
        Check.Bytes(ChannelDirectoryPackets.Directory([new(19,10019),new(30,10030),new(39,10039),new(67,10067)]),
            catalog.Directory(id=>10000+id,allow:allowed.Contains));
        Check.Bytes(ChannelDirectoryPackets.Directory([new(19,10019),new(30,10030)]),
            catalog.ReconnectDirectory(id=>10000+id,allow:allowed.Contains));

        // 真实 TCP：关闭的频道连上即断开；开放的频道仍完成身份握手。
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        var routes=new RouteRegistry([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,37),lifecycle)]);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0}},
            routes,sink,NullLogger.Instance,lifecycle:lifecycle,gameChannelAllowed:recovered.IsEnabled);
        await server.StartAsync(timeout.Token);
        using(var closedTimeout=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
        {
            closedTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var denied=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            await denied.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(252),timeout.Token);
            try
            {
                int read=await denied.ReceiveAsync(new byte[16],closedTimeout.Token);
                Check.Equal(0,read);
            }
            catch(SocketException) { /* 对端关闭也可能表现为连接重置 */ }
        }
        using var open=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        await open.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(251),timeout.Token);
        await IdentityReply(open,251,1,0,timeout.Token);
        Check.True(!lifecycle.Opened.ContainsKey(252));
        Check.True(lifecycle.Opened.ContainsKey(251));
        await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private static Task DirectoryBytes()
    {
        // Independent synthetic plaintext: server0 with three rows plus empty selectable region1, Fixed20 name,
        // capacity/load U32, Fixed16 loopback, actual-port U32. No production builder for the expected bytes.
        byte[] expected=Convert.FromHexString("020000000000000003000000"+
            "2363682e3139000000000000000000000000000058020000000000003132372e302e302e310000000000000023270000"+
            "2363682e3235310000000000000000000000000058020000000000003132372e302e302e310000000000000005290000"+
            "2363682e3235320000000000000000000000000058020000000000003132372e302e302e31000000000000000c280000"+
            "0100000000000000");
        var catalog=LocalChannelCatalog.Parse(Script);
        Check.Bytes(expected,catalog.Directory(id=>id switch {19=>10019,251=>10501,252=>10252,_=>throw new InvalidOperationException()}));
        Check.Throws<ProtocolException>(()=>catalog.Directory(_=>0));
        Check.Throws<ProtocolException>(()=>catalog.Directory(_=>65536));
        Check.Throws<ProtocolException>(()=>ChannelDirectoryPackets.Directory([new(19,10019),new(19,10501)]));
        return Task.CompletedTask;
    }

    private static Task EndpointConfiguration()
    {
        new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0}}.Validate();
        foreach(var invalid in new[]{
            new ServerOptions{ChannelPort=7001,GamePort=10019,AdditionalGameChannels=new(){[251]=10019}},
            new ServerOptions{ChannelPort=7001,GamePort=10019,AdditionalGameChannels=new(){[251]=7001}},
            new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=10501,[252]=10501}},
            new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[19]=0}}})
            Check.Throws<InvalidOperationException>(invalid.Validate);
        return Task.CompletedTask;
    }

    private static Task LegacyConfiguration()
    {
        foreach(int port in new[]{10501,12501,0})
        {
            var options=new ServerOptions{AdditionalGameChannels=new(){[501]=port,[63]=12063}};
            options.Validate(); // The same initial validation as the real startup path.
            options.ConfigureLocalGameChannels();
            Check.True(!options.AdditionalGameChannels.ContainsKey(501));
            Check.Equal(port,options.AdditionalGameChannels[251]);
            Check.Equal(12063,options.AdditionalGameChannels[63]);
            Check.Equal(3,options.AdditionalGameChannels.Count);
            options.ConfigureLocalGameChannels();
            Check.Equal(port,options.AdditionalGameChannels[251]);
            Check.Equal(3,options.AdditionalGameChannels.Count);
        }
        var current=new ServerOptions{AdditionalGameChannels=new(){[251]=12501}};
        current.ConfigureLocalGameChannels();Check.Equal(12501,current.AdditionalGameChannels[251]);
        foreach(int port in new[]{10501,12501})
        {
            var ambiguous=new ServerOptions{AdditionalGameChannels=new(){[501]=10501,[251]=port}};
            Check.Throws<InvalidOperationException>(ambiguous.ConfigureLocalGameChannels);
            Check.Equal(2,ambiguous.AdditionalGameChannels.Count);
            Check.Equal(10501,ambiguous.AdditionalGameChannels[501]);
            Check.Equal(port,ambiguous.AdditionalGameChannels[251]);
        }
        Check.Throws<InvalidOperationException>(()=>new ServerOptions{AdditionalGameChannels=new(){[501]=10019}}.ConfigureLocalGameChannels());
        return Task.CompletedTask;
    }

    private static async Task LegacyEndpoint()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[501]=0}};
        options.Validate();options.ConfigureLocalGameChannels();
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        await using var server=new TcpServer(options,new RouteRegistry([]),sink,NullLogger.Instance,
            lifecycle:lifecycle,nativeChannelInformation:true);
        await server.StartAsync(timeout.Token);
        int[] ports=[server.ChannelPort,server.GamePort,server.GameChannelPort(251),server.GameChannelPort(252),server.GameChannelPort(63)];
        Check.Equal(5,ports.Distinct().Count());
        Check.Throws<InvalidOperationException>(()=>server.GameChannelPort(501));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await client.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(251),timeout.Token);
        await IdentityReply(client,251,1,0,timeout.Token);
        await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
        Check.Equal(0,server.ActiveConnections);
        foreach(int port in ports)
        {
            using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            released.Bind(new IPEndPoint(IPAddress.Loopback,port));
        }
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }

    private sealed class IdentityLifecycle:IConnectionLifecycle,IFrameHandler
    {
        public ConcurrentDictionary<int,Guid> Opened { get; }=new();
        public ConcurrentDictionary<Guid,bool> Closed { get; }=new();
        public ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {
            if(transport!=TransportKind.Game)return ValueTask.CompletedTask;
            Check.True(Opened.TryAdd(context.ChannelId,context.Session.Id));
            return Reply(context,1,0,token);
        }
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)
        {
            if(transport==TransportKind.Game)Closed.TryAdd(session.Id,!session.Snapshot.Active && session.Completion.IsCompleted);
            return ValueTask.CompletedTask;
        }
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            Check.Equal(Opened[context.ChannelId],context.Session.Id);
            await Reply(context,packet.Opcode,packet.Sequence,token);return new("SyntheticChannelIdentity");
        }
        private static ValueTask Reply(RouteContext context,ushort opcode,ushort sequence,CancellationToken token)
        {
            var body=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(body,context.ChannelId);
            return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
        }
    }

    private static async Task Endpoints()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var lifecycle=new IdentityLifecycle();var sink=new MemorySink();
        var routes=new RouteRegistry([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,37),lifecycle)]);
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[251]=0,[252]=0}},
            routes,sink,NullLogger.Instance,lifecycle:lifecycle);
        var clients=new List<Socket>();
        try
        {
            await server.StartAsync(timeout.Token);
            int[] ids=[19,251,252];int[] ports=ids.Select(server.GameChannelPort).ToArray();
            Check.Equal(server.GamePort,ports[0]);Check.Equal(4,ports.Append(server.ChannelPort).Distinct().Count());Check.True(ports.All(p=>p>0));
            Check.Throws<InvalidOperationException>(()=>server.GameChannelPort(999));
            byte[] directory=LocalChannelCatalog.Parse(Script).Directory(id=>server.GameChannelPort(id));
            for(int index=0;index<ids.Length;index++)
            {
                Check.Equal((uint)ports[index],BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(12+index*48+44,4)));
                var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};clients.Add(client);
                await client.ConnectAsync(IPAddress.Loopback,ports[index],timeout.Token);
                await IdentityReply(client,ids[index],1,0,timeout.Token);
                byte[] request=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,37,7,[]);
                int sent=0;
                while(sent<request.Length)
                {
                    int count=await client.SendAsync(request.AsMemory(sent),SocketFlags.None,timeout.Token);
                    Check.True(count>0);sent+=count;
                }
                await IdentityReply(client,ids[index],37,7,timeout.Token);
            }
            Check.Equal(3,lifecycle.Opened.Count);Check.Equal(3,lifecycle.Opened.Values.Distinct().Count());
            await server.DisposeAsync().AsTask().WaitAsync(timeout.Token);
            Check.Equal(0,server.ActiveConnections);Check.Equal(3L,server.ClosedConnections);
            Check.Equal(3,lifecycle.Closed.Count);Check.True(lifecycle.Closed.Values.All(value=>value));
            foreach(int port in ports.Append(server.ChannelPort))
            {
                using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                released.Bind(new IPEndPoint(IPAddress.Loopback,port));Check.True(true);
            }
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
        finally {timeout.Cancel();foreach(var client in clients)client.Dispose();}
    }

    private static async Task IdentityReply(Socket client,int channelId,ushort opcode,ushort sequence,CancellationToken token)
    {
        byte[] raw=new byte[WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient)+4];int received=0;
        while(received<raw.Length)
        {
            int count=await client.ReceiveAsync(raw.AsMemory(received),SocketFlags.None,token);
            Check.True(count>0,"Channel endpoint closed before its identity reply");received+=count;
        }
        var reply=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((byte)1,reply.Class);Check.Equal(opcode,reply.Opcode);Check.Equal(sequence,reply.Sequence);
        Check.Equal(channelId,BinaryPrimitives.ReadInt32LittleEndian(reply.Body));
    }
}
