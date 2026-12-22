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
        yield return("Semi-raid party joins by invitation and leaves control to the leader",SemiRaidParty);
        yield return("Raid squad with two online members becomes one party and dissolves back to solo",RaidSquad);
        yield return("Blacklist packets keep the native add, remove, note and dated list bodies",BlacklistVectors);
        yield return("Blacklisted speaker reaches neither whisper, town chat nor party invitation",BlacklistDelivery);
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

    private static async Task<Peer> Join(LocalPartyWorld world,ushort actor,int channel,byte town=38,byte area=1)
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
            speaker.Frames().Single().Body);
        Clear();
        await world.InviteAsync(speaker.Session,new(2,0,0,0,0),5,default);
        Check.Equal(0,blocker.Out.Count);Check.Equal((byte)0,speaker.Frames().Single(f=>f.Opcode==10).Body[0]);
        // 只挡一个方向：屏蔽别人的一方仍能正常说话和邀请。
        Clear();
        await world.ChatAsync(blocker.Session,3,"yo"u8.ToArray(),default);
        await world.InviteAsync(blocker.Session,new(1,0,0,0,0),6,default);
        Check.Equal(1,speaker.Frames().Count(f=>f.Opcode==12));Check.Equal(1,speaker.Frames().Count(f=>f.Opcode==7));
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
