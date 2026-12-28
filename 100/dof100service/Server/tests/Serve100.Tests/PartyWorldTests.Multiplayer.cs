using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PartyWorldTests
{
    public static IEnumerable<(string,Func<Task>)> MultiplayerCases()
    {
        yield return("TCP relay admits only issued keys and forwards discovery and data inside one party",TcpRelayScope);
        yield return("Party world keeps ordinary, semi-raid and raid channels apart",ChannelScope);
        yield return("Party applications through a member reach the current leader and cross-area refusals resolve both actors",PartyApplications);
        yield return("Party directory updates preserve each viewer's search until cleared or a new character enters",PartyDirectorySearch);
        yield return("Concurrent invites survive first join and dungeon chat respects party, guild and block scope",SocialScope);
        yield return("Semi-raid party joins by invitation and leaves control to the leader",SemiRaidParty);
        yield return("Raid squad with two online members becomes one party and dissolves back to solo",RaidSquad);
        yield return("Blacklist packets keep the native add, remove, note and dated list bodies",BlacklistVectors);
        yield return("Blacklisted speaker reaches neither whisper, town chat nor party invitation",BlacklistDelivery);
        yield return("C17 private conversations use N65 peer names and channel chat stays in scope",ConversationDelivery);
        yield return("C17 right-click chat matches the live actor and name for a client region outside the directory",RightClickWhisper);
        yield return("C17 replies without an actor keep both 1vs1 windows and expire when the speaker leaves",ConversationReply);
        yield return("Remote login limiter stops repeated failures and mass registration, then recovers",LoginLimits);
    }

    private static async Task TcpRelayScope()
    {
        var directory=new LocalRelayDirectory();var relay=new LocalTcpRelay(NullLogger.Instance,directory);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var accept=Task.Run(async()=>
        {
            try{while(true){var socket=await listener.AcceptSocketAsync(stop.Token);_=relay.RunAsync(socket,stop.Token);}}
            catch(Exception e) when(e is OperationCanceledException or SocketException or ObjectDisposedException){}
        });
        byte[] Packet(ushort type,uint from,uint target,int size)
        {
            byte[] packet=new byte[size];for(int i=12;i<size;i++)packet[i]=(byte)i;
            BinaryPrimitives.WriteUInt16LittleEndian(packet,type);BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2),(ushort)size);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4),from);BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8),target);
            return packet;
        }
        async Task<TcpClient> Login(uint key)
        {
            var client=new TcpClient();await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint,stop.Token);
            await client.GetStream().WriteAsync(Packet(0,key,0,12),stop.Token);
            return client;
        }
        async Task<byte[]> Read(TcpClient client,int size){byte[] body=new byte[size];await client.GetStream().ReadExactlyAsync(body,stop.Token);return body;}
        async Task Ping(TcpClient client)
        {
            // 心跳按序回送：收到它说明之前的登录和数据都已处理完。
            byte[] ping=Packet(2,0,0,13);await client.GetStream().WriteAsync(ping,stop.Token);Check.Bytes(ping,await Read(client,13));
        }
        async Task Closed(TcpClient client)
        {
            // 服务端直接断开时可能是正常结束，也可能是连接重置。
            try{Check.Equal(0,await client.GetStream().ReadAsync(new byte[1],stop.Token));}
            catch(IOException e) when(e.InnerException is SocketException){}
        }
        foreach(uint key in new uint[]{11,12,13})directory.Bind(key,IPAddress.Loopback);
        directory.Team([11,12]);
        using var a=await Login(11);using var b=await Login(12);using var c=await Login(13);
        await Ping(a);await Ping(b);await Ping(c);
        using(var fake=await Login(99))await Closed(fake);
        // 首次发现包没有目标：只发给队友，并填上队友自己的键。
        await a.GetStream().WriteAsync(Packet(1,11,0,34),stop.Token);
        Check.Bytes(Packet(3,11,12,34),await Read(b,34));
        await b.GetStream().WriteAsync(Packet(1,12,11,50),stop.Token);
        Check.Bytes(Packet(3,12,11,50),await Read(a,50));
        // 不同队：丢弃，对方只收到自己的心跳。
        await a.GetStream().WriteAsync(Packet(1,11,13,40),stop.Token);await Ping(a);await Ping(c);
        directory.Leave(12);
        await a.GetStream().WriteAsync(Packet(1,11,12,40),stop.Token);await Ping(a);await Ping(b);
        directory.Release(12);
        await Closed(b);
        stop.Cancel();listener.Stop();await accept;
    }

    private static async Task<Peer> Join(LocalPartyWorld world,ushort actor,int channel,byte town=38,byte area=0)
    {
        var peer=new Peer(actor,"P"+actor,town,area,executor:new PartyExecutor());
        await peer.Session.SubmitAsync(new Select(actor));
        await world.RegisterAsync(peer.Session,peer.Send,new IPEndPoint(IPAddress.Loopback,40000+actor),channel,"acc"+actor,(uint)(100+actor),default,
            new RouteContext(peer.Session,peer.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=channel});
        await Enter(world,peer);
        return peer;
    }

    private static async Task ChannelScope()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var town=await Join(world,1,19);var exile=await Join(world,2,71);var raid=await Join(world,3,67);var raidMate=await Join(world,4,67);
        await using var s1=town.Session;await using var s2=exile.Session;await using var s3=raid.Session;await using var s4=raidMate.Session;
        foreach(var (source,target) in new[]{(town,exile),(exile,town),(raid,raidMate),(town,raid)})
        {
            source.Clear();target.Clear();
            await world.InviteAsync(source.Session,new(target.Actor,0,0,0,0),5,default);
            Check.Equal((byte)0,source.Frames().Single(f=>f.Class==1&&f.Opcode==10).Body[0]);
            Check.Equal(0,target.Out.Count);
        }
    }

    private static async Task SocialScope()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=await Join(world,1,19);var b=await Join(world,2,19);var c=await Join(world,3,19,38,2);
        var visitor=await Join(world,4,55);var stranger=await Join(world,5,19);
        await using var owner=a.Session;await using var second=b.Session;await using var third=c.Session;
        await using var special=visitor.Session;await using var other=stranger.Session;
        void Clear(){foreach(var p in new[]{a,b,c,visitor,stranger})p.Clear();}
        await world.InviteAsync(owner,new(2,0,0,0,0),1,default);
        await world.InviteAsync(owner,new(3,0,0,0,0),2,default);
        await world.AnswerAsync(second,new(1,0,false),3,default);
        await world.AnswerAsync(third,new(1,0,false),4,default);
        Check.Equal(3,(await world.PartyOfAsync(owner,default))!.Members.Count);
        foreach(var p in new[]{a,b,c})await world.SetInDungeonAsync(p.Session,true,default);
        Check.True(await world.ViewableAsync(owner,2,default)==second);
        Check.True(await world.ViewableAsync(other,2,default) is null);
        Clear();
        await world.ChatAsync(owner,2,"ok"u8.ToArray(),default);
        Check.True(b.Frames().Any(f=>f.Opcode==12)&&c.Frames().Any(f=>f.Opcode==12));
        Check.Equal(0,stranger.Out.Count+visitor.Out.Count);
        Clear();
        world.GuildMembersOf=id=>id is 1 or 2 or 4?[1,2,4]:[];
        world.BlockedBy=(_,_)=>Task.FromResult<IReadOnlyList<ushort>>([2]);
        await world.ChatAsync(owner,6,"ok"u8.ToArray(),default);
        Check.Bytes([1],a.Frames().Single(f=>f.Opcode==17).Body);
        var guildLine=Hex("06 0100 00 02000000 6F6B 02000000 5031");
        Check.Bytes(guildLine,visitor.Frames().Single(f=>f.Opcode==12).Body);
        Check.Equal(0,b.Out.Count+c.Out.Count+stranger.Out.Count);
        Clear();
        await world.ChatAsync(owner,4,"ok"u8.ToArray(),default);
        Check.Bytes(guildLine,visitor.Frames().Single(f=>f.Opcode==12).Body);
        Check.Equal(0,b.Out.Count+c.Out.Count+stranger.Out.Count);
        Clear();
        await world.ChatAsync(owner,3,"area"u8.ToArray(),default);
        Check.Bytes(LocalPartyWorldPackets.ChatUnavailable(),a.Frames().Single(f=>f.Class==1&&f.Opcode==17).Body);
        Check.Equal(0,stranger.Out.Count+visitor.Out.Count);
        await world.WhisperAsync(special,new(ushort.MaxValue,"hi"u8.ToArray(),"P1"u8.ToArray()),default);
        Check.True(a.Frames().Any(f=>f.Opcode==65));
        await world.ClearCharacterAsync(special,default);
        Check.Equal(0,(await world.OnlineChannelsAsync([4],default)).Count);
    }

    private static async Task PartyDirectorySearch()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var one=await Join(world,1,19);var two=await Join(world,2,19);var viewer=await Join(world,3,19);
        await using var a=one.Session;await using var b=two.Session;await using var c=viewer.Session;
        byte[] Last(Peer p)=>p.Frames().Last(f=>f.Opcode==9).Body;
        await world.ApplyOrdinaryCreateAsync(a,new(0,0,4,0,0,0){Title="Sky"},1,default);
        await world.SendDirectoryAsync(c,default,"sky");
        Check.Bytes(Hex("0100 0100 0100"),Last(viewer)[..6]);
        await world.ApplyOrdinaryCreateAsync(b,new(0,0,4,0,0,0){Title="Forest"},2,default);
        Check.Bytes(Hex("0100 0100 0100"),Last(viewer)[..6]);
        Check.Bytes(Hex("0200 0100"),Last(one)[..4]);
        await world.SendDirectoryAsync(c,default);
        Check.Bytes(Hex("0200 0100"),Last(viewer)[..4]);
        await world.SendDirectoryAsync(c,default,"p1");
        Check.Bytes(Hex("0100 0100 0100"),Last(viewer)[..6]);
        await world.ForgetSoloPartyAsync(a,default);
        Check.Bytes(Hex("0000 0100"),Last(viewer));
        await world.ClearCharacterAsync(c,default);
        await c.SubmitAsync(new Select(4));
        viewer.Clear();
        await world.EnterTownAsync(c,viewer.View() with {Id=4,Name="P4"},MakeProfile(4,"P4"),default);
        Check.Bytes(Hex("0100 0100 0200"),Last(viewer)[..6]);
    }

    private static async Task PartyApplications()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var leader=await Join(world,1,19);
        var member=await Join(world,2,19);
        var applicant=await Join(world,3,19,38,2);
        await using var first=leader.Session;await using var second=member.Session;await using var third=applicant.Session;
        var handler=new LocalPartyWorldModule(world);
        await world.ApplyOrdinaryCreateAsync(first,new(0,0,3,0,0,0){Title="Sky"},1,default);
        await world.InviteAsync(first,new(2,0,0,0,0),1,default);
        await world.AnswerAsync(second,new(1,0,false),2,default);
        void Clear(){leader.Clear();member.Clear();applicant.Clear();}
        Task Apply()=>Dispatch(handler,applicant,10,Hex("0200 00 0D000000 0000 00000000"));
        Clear();
        // The member who was clicked cannot act for the leader. A retry against the leader is the same application.
        await Apply();
        await world.InviteAsync(third,new(1,0,13,0,0),3,default);
        Check.Equal(2,applicant.Frames().Count(f=>f is {Class:1,Opcode:10,Body:[1]}));
        Check.Equal(0,member.Out.Count);
        Check.True(leader.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,3,7}));
        Check.Bytes(Hex("0300 00 0D000000"),leader.Frames().Last().Body[..7]);
        await Dispatch(handler,member,11,Hex("0300 00 00000000"));
        Check.Bytes([0,19,0,0],member.Frames().Single().Body);
        Check.True(!await world.InPartyAsync(third,default));
        Clear();
        await Dispatch(handler,leader,11,Hex("0300 00 01000000"));
        Check.True(applicant.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,3,8,6}));
        Check.Bytes(Hex("0100 00 00000000"),applicant.Frames()[2].Body);
        Check.Bytes(Hex("0100"),applicant.Frames()[3].Body);
        Check.True(leader.Frames().Select(f=>f.Opcode).SequenceEqual(new ushort[]{11,6}));
        Check.Bytes(Hex("0300"),leader.Frames()[1].Body);
        Check.True(!await world.InPartyAsync(third,default));
        Clear();
        world.BlockedBy=(id,_)=>Task.FromResult<IReadOnlyList<ushort>>(id==3?[1]:[]);
        await Apply();
        Check.Bytes([0,19,0,0],applicant.Frames().Single().Body);
        Check.Equal(0,leader.Out.Count+member.Out.Count);
        world.BlockedBy=null;
        await Apply();
        await world.LeaderAsync(first,1,4,default);
        Clear();
        await world.AnswerAsync(first,new(3,0,false),5,default);
        Check.Bytes([0,19,0,0],leader.Frames().Single().Body);
        Check.True(!await world.InPartyAsync(third,default));
        // Reapplying through the previous leader goes to slot 1 and joins the original party.
        await world.InviteAsync(third,new(1,0,13,0,0),6,default);
        Check.True(member.Frames().Single(f=>f.Opcode==7).Body is [3,0,0,..]);
        await world.AnswerAsync(second,new(3,0,false),7,default);
        var joined=(await world.PartyOfAsync(third,default))!;
        Check.Equal((ushort)1,joined.Id);Check.Equal((ushort)2,joined.LeaderActor);Check.Equal(3,joined.Members.Count);
    }

    private static async Task SemiRaidParty()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var leader=await Join(world,1,71);var member=await Join(world,2,71);
        await using var s1=leader.Session;await using var s2=member.Session;
        RouteContext Context(Peer p)=>new(p.Session,p.Send,(_,_)=>ValueTask.CompletedTask){ChannelId=71};
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1815,9,[]),TransportKind.Game,PacketDirection.ClientToServer);
        var create=new LocalPartyCreateRequest(0,5,[],4,0,0,0,0,7,6,7);
        Check.True(await LocalSemiRaidParty.CanCreateAsync(world,Context(leader),create,default));
        Check.True(!await LocalSemiRaidParty.CreatedAsync(world,Context(leader),create,1,default));
        // 一个人时不限制、也没有队友要带。
        Check.True(!await LocalSemiRaidParty.MemberAsync(world,Context(leader),packet,default));
        Check.Equal(0,(await LocalSemiRaidParty.ReadyAsync(world,Context(leader),packet,null,default))!.Count);
        await world.InviteAsync(leader.Session,new(2,0,0,0,0),10,default);
        member.Clear();
        await world.AnswerAsync(member.Session,new(1,0,false),11,default);
        byte[] roster=member.Frames().First(f=>f.Class==0&&f.Opcode==9).Body;
        Check.Equal((byte)2,roster[44]);
        Check.True(roster.AsSpan().IndexOf(new byte[]{7,6,0})>=0);
        member.Clear();
        Check.True(await LocalSemiRaidParty.MemberAsync(world,Context(member),packet,default));
        Check.Equal((ushort)LocalServerNoticePackets.Opcode,member.Frames().Single().Opcode);
        Check.True(!await LocalSemiRaidParty.CanCreateAsync(world,Context(member),create,default));
        Check.True(!await LocalSemiRaidParty.MemberAsync(world,Context(leader),packet,default));
        var mates=await LocalSemiRaidParty.ReadyAsync(world,Context(leader),packet,null,default);
        Check.Equal(member.Session.Id,mates!.Single().Context.Session.Id);
        leader.Clear();
        Check.True(await LocalSemiRaidParty.ReadyAsync(world,Context(leader),packet,_=>ValueTask.FromResult<string?>("DailyLimit"),default) is null);
        Check.Equal((ushort)LocalServerNoticePackets.Opcode,leader.Frames().Single().Opcode);
        await world.SetInDungeonAsync(member.Session,true,default);leader.Clear();
        Check.True(await LocalSemiRaidParty.ReadyAsync(world,Context(leader),packet,null,default) is null);
        Check.Equal(1,leader.Frames().Count(f=>f.Opcode==LocalServerNoticePackets.Opcode));
    }

    private static async Task RaidSquad()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var a=await Join(world,1,67);var b=await Join(world,2,67);var c=await Join(world,3,67);
        await using var s1=a.Session;await using var s2=b.Session;await using var s3=c.Session;
        Task Sync(params (byte Squad,Peer[] Peers)[] squads)=>world.SyncRaidSquadsAsync(0x430001,
            squads.ToDictionary(s=>s.Squad,s=>(IReadOnlyList<GameSession>)s.Peers.Select(p=>p.Session).ToArray()),default).AsTask();
        foreach(var p in new[]{a,b,c})p.Clear();
        // 每个小队只有一人：和以前一样什么都不发。
        await Sync((0,[a]),(1,[b]),(2,[c]));
        Check.Equal(0,a.Out.Count+b.Out.Count+c.Out.Count);Check.True(!await world.PartyHasMultipleMembersAsync(a.Session,default));
        await Sync((0,[a,b]),(1,[c]));
        foreach(var p in new[]{a,b})Check.True(p.Frames().Any(f=>f.Class==0&&f.Opcode==9));
        Check.Equal(0,c.Out.Count);
        Check.Equal(PartyDungeonRole.Leader,(await world.DungeonRoleAsync(a.Session,default)).Role);
        Check.Equal(PartyDungeonRole.Member,(await world.DungeonRoleAsync(b.Session,default)).Role);
        // 名单没变时不重发；调队后换到新小队。
        foreach(var p in new[]{a,b,c})p.Clear();
        await Sync((0,[a,b]),(1,[c]));
        Check.Equal(0,a.Out.Count+b.Out.Count+c.Out.Count);
        await Sync((0,[a]),(1,[c,b]));
        Check.True(!await world.InPartyAsync(a.Session,default));
        Check.Equal(PartyDungeonRole.Leader,(await world.DungeonRoleAsync(c.Session,default)).Role);
        Check.Equal(PartyDungeonRole.Member,(await world.DungeonRoleAsync(b.Session,default)).Role);
        await Sync();
        foreach(var p in new[]{a,b,c})Check.True(!await world.InPartyAsync(p.Session,default));
    }

    private static Task BlacklistVectors()
    {
        byte[] add=[3,0,0,0,(byte)'E',(byte)'v',(byte)'a',3,2,0,0,0,(byte)'G',(byte)'2'];
        var edit=LocalBlacklistPackets.ReadEdit([..add,0,0]);
        Check.Bytes("Eva"u8.ToArray(),edit.Name);Check.Equal((byte)3,edit.Region);Check.Bytes("G2"u8.ToArray(),edit.Group);
        foreach(var bad in new[]{add[..^1],[..add,1],[31,0,0,0,..new byte[40]],[0,0,0,0,3,0,0,0,0]})
            Check.Throws<ProtocolException>(()=>LocalBlacklistPackets.ReadEdit(bad));
        var (group,note)=LocalBlacklistPackets.ReadNote([2,0,0,0,(byte)'G',(byte)'2',2,0,0,0,(byte)'h',(byte)'i']);
        Check.Bytes("G2"u8.ToArray(),group);Check.Bytes("hi"u8.ToArray(),note);
        Check.Throws<ProtocolException>(()=>LocalBlacklistPackets.ReadNote([2,0,0,0,(byte)'G',(byte)'2',2,0,0,0,(byte)'%',(byte)'s']));
        var row=new LocalBlacklistPackets.Row("Eva"u8.ToArray(),4,17,3,"G2"u8.ToArray(),"hi"u8.ToArray(),new(2026,12,22));
        byte[] tail=[4,17,3,2,0,0,0,(byte)'G',(byte)'2',2,0,0,0,(byte)'h',(byte)'i'],name=[3,0,0,0,(byte)'E',(byte)'v',(byte)'a'];
        Check.Bytes([1,..name,..tail],LocalBlacklistPackets.Added(row));
        Check.Bytes([1,1,0,..name,126,11,22,..tail],LocalBlacklistPackets.List([row]));
        Check.Bytes([1,1,0,0,0,2,0,0,0,(byte)'G',(byte)'2'],LocalBlacklistPackets.Removed("G2"u8));
        Check.Bytes([0,20,0],LocalBlacklistPackets.Rejected());
        return Task.CompletedTask;
    }

    private static async Task BlacklistDelivery()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var speaker=await Join(world,1,19);var blocker=await Join(world,2,19);var other=await Join(world,3,19);
        await using var s1=speaker.Session;await using var s2=blocker.Session;await using var s3=other.Session;
        world.BlockedBy=(id,_)=>Task.FromResult<IReadOnlyList<ushort>>(id==1?[2]:[]);
        void Clear(){speaker.Clear();blocker.Clear();other.Clear();}
        Clear();
        await world.ChatAsync(speaker.Session,3,"hi"u8.ToArray(),default);
        Check.Equal(0,blocker.Out.Count);Check.Equal(1,other.Frames().Count(f=>f.Opcode==12));
        Clear();
        await world.WhisperAsync(speaker.Session,new(1,"hi"u8.ToArray(),"P2"u8.ToArray()),default);
        Check.Equal(0,blocker.Out.Count);
        Check.Bytes(LocalFriendPackets.Whisper(LocalFriendPackets.WhisperMode,LocalFriendPackets.WhisperBlocked,"P2"u8.ToArray(),0,"hi"u8.ToArray()),
            speaker.Frames().Single(f=>f.Opcode==65).Body);
        Clear();
        await world.InviteAsync(speaker.Session,new(2,0,0,0,0),5,default);
        Check.Equal(0,blocker.Out.Count);Check.Equal((byte)0,speaker.Frames().Single(f=>f.Opcode==10).Body[0]);
        // 只挡一个方向：屏蔽别人的一方仍能正常说话和邀请。
        Clear();
        await world.ChatAsync(blocker.Session,3,"yo"u8.ToArray(),default);
        await world.InviteAsync(blocker.Session,new(1,0,0,0,0),6,default);
        Check.Equal(1,speaker.Frames().Count(f=>f.Opcode==12));Check.Equal(1,speaker.Frames().Count(f=>f.Opcode==7));
        // 已经发出的邀请不能绕过接收方刚增加的屏蔽。
        Clear();
        world.BlockedBy=(id,_)=>Task.FromResult<IReadOnlyList<ushort>>(id==2?[1]:[]);
        await world.AnswerAsync(speaker.Session,new(2,0,false),7,default);
        Check.True(speaker.Frames().Single(f=>f.Opcode==11).Body[0]==0);
        Check.True(blocker.Frames().Any(f=>f.Opcode==8));
        Check.True(await world.PartyOfAsync(s1,default) is null&&await world.PartyOfAsync(s2,default) is null);
    }

    private static async Task RightClickWhisper()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var handler=new LocalPartyWorldModule(world);
        var a=await Join(world,1,19);var b=await Join(world,12,19,39,0);var c=await Join(world,3,19);
        await using var owner=a.Session;await using var peer=b.Session;await using var observer=c.Session;
        void Clear(){a.Clear();b.Clear();c.Clear();}
        byte[] Request(ushort actor=12,byte region=7,byte mode=38)=>new PacketWriter().U8(mode).U16(actor).U32(0)
            .Block("hi"u8).Block("P12"u8).U8(region).Bytes();
        foreach(byte mode in new byte[]{38,42,1,43,68,70})
        {
            Clear();
            await Dispatch(handler,a,17,[..Request(mode:mode),0,0,0,0]);
            Check.True(a.Frames().Single(f=>f.Class==1) is {Opcode:17,Body:[1]});
            bool window=mode is 38 or 42;
            Check.Bytes(window?Hex("2600 02000000 5031 01 02000000 6869 00000000 02000000 5031"):
                Hex("0100 02000000 5031 00 02000000 6869 00000000"),b.Frames().Single().Body);
            Check.Bytes(window?Hex("2600 02000000 5031 07 02000000 6869 00000000 03000000 503132"):
                Hex("0700 03000000 503132 07 02000000 6869 00000000"),a.Frames().Single(f=>f.Opcode==65).Body);
            Check.Equal(0,c.Out.Count);
        }
        Clear();
        await Dispatch(handler,b,17,new PacketWriter().U8(38).U16(1).U32(0).Block("ok"u8).Block("P1"u8).U8(10).Bytes());
        Check.True(a.Frames().Single() is {Opcode:65,Body:[38,0,..]});
        Check.True(b.Frames().Single(f=>f.Opcode==65).Body is [38,0,3,0,0,0,80,49,50,10,..]);
        foreach(byte[] invalid in new[]{Request(3),Request(0,mode:1),Request(ushort.MaxValue),Request(region:250)})
        {
            Clear();
            await Dispatch(handler,a,17,invalid);
            Check.True(a.Frames().Single(f=>f.Opcode==65).Body is [var mode,0x15,..]&&mode==invalid[0]);
            Check.Equal(0,b.Out.Count+c.Out.Count);
        }
        Clear();
        world.BlockedBy=(_,_)=>Task.FromResult<IReadOnlyList<ushort>>([12]);
        await Dispatch(handler,a,17,Request());
        Check.True(a.Frames().Single(f=>f.Opcode==65).Body is [38,0x4D,..]);
        Check.Equal(0,b.Out.Count+c.Out.Count);
        world.BlockedBy=null;
        await world.ClearCharacterAsync(peer,default);
        Clear();
        await Dispatch(handler,a,17,Request());
        Check.True(a.Frames().Single(f=>f.Opcode==65).Body is [38,0x15,..]);
        Check.Equal(0,b.Out.Count+c.Out.Count);
    }

    private static async Task ConversationReply()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var handler=new LocalPartyWorldModule(world);
        var a=await Join(world,12,19,38,1);var b=await Join(world,1,19,39,0);var c=await Join(world,3,19);
        await using var sender=a.Session;await using var receiver=b.Session;await using var observer=c.Session;
        void Clear(){a.Clear();b.Clear();c.Clear();}
        byte[] Reply(byte region,byte mode=38)=>new PacketWriter().U8(mode).U16(0).U32(0)
            .Block("ok"u8).Block("P12"u8).U8(region).Bytes();
        Clear();
        await Dispatch(handler,b,17,Reply(10));
        Check.True(b.Frames().Single(f=>f.Opcode==65).Body is [38,0x15,..]);
        Check.Equal(0,a.Out.Count+c.Out.Count);
        Clear();
        await Dispatch(handler,a,17,new PacketWriter().U8(38).U16(1).U32(0).Block("hi"u8).Block("P1"u8).U8(7).Bytes());
        Check.Bytes(Hex("2600 03000000 503132 01 02000000 6869 00000000 03000000 503132"),b.Frames().Single().Body);
        Check.Equal(0,c.Out.Count);
        foreach(byte region in new byte[]{1,10})
        {
            Clear();
            await Dispatch(handler,b,17,Reply(region,region==1?(byte)42:(byte)38));
            Check.Bytes(Hex("2600 02000000 5031 07 02000000 6F6B 00000000 02000000 5031"),a.Frames().Single().Body);
            Check.Bytes(new PacketWriter().U8(38).U8(0).Block("P1"u8).U8(region).Block("ok"u8).U32(0).Block("P12"u8).Bytes(),
                b.Frames().Single(f=>f.Opcode==65).Body);
            Check.Equal(0,c.Out.Count);
        }
        Clear();
        await Dispatch(handler,c,17,Reply(10));
        Check.True(c.Frames().Single(f=>f.Opcode==65).Body is [38,0x15,..]);
        Check.Equal(0,a.Out.Count+b.Out.Count);
        Clear();
        world.BlockedBy=(_,_)=>Task.FromResult<IReadOnlyList<ushort>>([12]);
        await Dispatch(handler,b,17,Reply(10));
        Check.True(b.Frames().Single(f=>f.Opcode==65).Body is [38,0x4D,..]);
        Check.Equal(0,a.Out.Count+c.Out.Count);
        world.BlockedBy=null;
        await world.ClearCharacterAsync(sender,default);
        var replacement=await Join(world,12,19,38,1);
        await using var next=replacement.Session;
        Clear();replacement.Clear();
        await Dispatch(handler,b,17,Reply(10));
        Check.True(b.Frames().Single(f=>f.Opcode==65).Body is [38,0x15,..]);
        Check.Equal(0,replacement.Out.Count+c.Out.Count);
    }

    private static async Task ConversationDelivery()
    {
        await using var world=new LocalPartyWorld(Options(),Server(),NullLogger.Instance);
        var handler=new LocalPartyWorldModule(world);
        var a=await Join(world,1,19);var b=await Join(world,2,19,38,2);var c=await Join(world,3,55);
        await using var s1=a.Session;await using var s2=b.Session;await using var s3=c.Session;
        void Clear(){a.Clear();b.Clear();c.Clear();}
        byte[] Request(byte mode,byte region=1)=>new PacketWriter().U8(mode).U16(3).U32(0)
            .Block("hi"u8).Block("P3"u8).U8(region).Bytes();
        foreach(byte mode in new byte[]{1,38,42,43,68,70})
        {
            Clear();
            await Dispatch(handler,a,17,Request(mode));
            Check.True(a.Frames().Single(f=>f.Class==1) is {Opcode:17,Body:[1]});
            bool window=mode is 38 or 42;
            Check.Bytes(window?Hex("2600 02000000 5031 01 02000000 6869 00000000 02000000 5031"):
                Hex("0100 02000000 5031 00 02000000 6869 00000000"),c.Frames().Single(f=>f.Opcode==65).Body);
            Check.Bytes(window?Hex("2600 02000000 5031 01 02000000 6869 00000000 02000000 5033"):
                Hex("0700 02000000 5033 00 02000000 6869 00000000"),a.Frames().Single(f=>f.Opcode==65).Body);
            Check.Equal(0,b.Out.Count);
        }
        Clear();
        await Dispatch(handler,a,17,Request(42,7));
        Check.True(a.Frames().Single(f=>f.Opcode==65).Body is [38,0x15,..]);
        Check.Equal(0,c.Out.Count);
        Clear();
        world.BlockedBy=(id,_)=>Task.FromResult<IReadOnlyList<ushort>>(id==1?[3]:[]);
        await Dispatch(handler,a,17,Request(38));
        Check.True(a.Frames().Single(f=>f.Opcode==65).Body is [38,0x4D,..]);
        Check.Equal(0,c.Out.Count);
        Clear();
        await Dispatch(handler,a,17,[..Request(38),1]);
        Check.True(a.Frames().Single() is {Class:1,Opcode:17,Body:[0,..]});
        Check.Equal(0,b.Out.Count+c.Out.Count);
        Clear();
        world.BlockedBy=null;
        await Dispatch(handler,a,17,Hex("050000 00000000 02000000 6869"));
        Check.True(b.Frames().Single() is {Opcode:12,Body:[5,..]});
        Check.Equal(0,c.Out.Count);
        await world.InviteAsync(s1,new(2,0,0,0,0),1,default);
        await world.AnswerAsync(s2,new(1,0,false),2,default);
        Clear();
        await Dispatch(handler,a,17,Hex("090000 00000000 02000000 6869"));
        Check.True(b.Frames().Single() is {Opcode:12,Body:[9,..]});
        Check.Equal(0,c.Out.Count);
    }

    private sealed class LimitClock:TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Seconds;
    }
    private static Task LoginLimits()
    {
        var clock=new LimitClock();var limiter=new RemoteLoginLimiter(clock);
        var remote=IPAddress.Parse("203.0.113.5");var other=IPAddress.Parse("203.0.113.6");
        for(int i=0;i<RemoteLoginLimiter.PerAccount;i++){Check.True(limiter.Allows(remote,"tom"));limiter.Record(remote,"tom",false);}
        Check.True(!limiter.Allows(remote.MapToIPv6(),"Tom"));
        // 别的来源和别的账号不受影响。
        Check.True(limiter.Allows(other,"tom")&&limiter.Allows(remote,"eva"));
        for(int i=RemoteLoginLimiter.PerAccount;i<RemoteLoginLimiter.PerAddress;i++)limiter.Record(remote,"u"+i,false);
        Check.True(!limiter.Allows(remote,"eva"));
        for(int i=0;i<RemoteLoginLimiter.PerAddress;i++)limiter.Record(IPAddress.Loopback,"u"+i,false);
        Check.True(limiter.Allows(IPAddress.Loopback,"eva"));
        for(int i=0;i<RemoteLoginLimiter.Registrations;i++)Check.True(limiter.TryRegister(remote));
        Check.True(!limiter.TryRegister(remote)&&limiter.TryRegister(other)&&limiter.TryRegister(IPAddress.Loopback));
        clock.Seconds=600;
        Check.True(limiter.Allows(remote,"tom")&&limiter.TryRegister(remote));
        limiter.Record(remote,"tom",false);limiter.Record(remote,"tom",true);
        Check.True(limiter.Allows(remote,"tom"));
        return Task.CompletedTask;
    }
}
