using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Tests.LocalEntryTests;

namespace Serve100.Tests;

internal static partial class LocalChannelTests
{
    // 建一个角色后回到选角，断开连接。
    private static async Task<ushort> Seed(TcpServer server,string name)
    {
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await ReadExpected(socket,0,1,0);
        await ReadExpected(socket,1,1,0);
        await List(socket);
        ushort id=await Create(socket,name,2);
        await Send(socket,3,[1],3);
        await ReadExpected(socket,1,3,3);
        return id;
    }
    private static async Task UpdateSeeds(string path,string assignment,int count)
    {
        using var store=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
        await store.OpenAsync();
        using var update=store.CreateCommand();
        update.CommandText="UPDATE local_entry_characters SET "+assignment;
        Check.Equal(count,await update.ExecuteNonQueryAsync());
    }
    private static async Task FreeDuelPeers()
    {
        const int channel=LocalChannelCatalog.FreeDuelId;
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        string path=Path.Combine(Program.Work,"free-duel-peers.db");
        var db=new SqliteStateStore(path);
        await db.InitializeLocalEntryAsync(default);
        var options=new ServerOptions{ChannelPort=0,GamePort=0,AdditionalGameChannels=new(){[channel]=0}};
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},options,NullLogger.Instance,catalog);
        TcpServer? listener=null;
        using var module=new LocalEntryModule(db,catalog.ChannelScript,()=>listener!.GamePort,catalog,
            id=>listener!.GameChannelPort(id),world:world);
        var routes=LocalPartyWorldModule.Routes(LocalArcadeModule.Routes(module.Routes(),world:world),world);
        var sink=new MemorySink();
        int serial=0;
        await using var server=new TcpServer(options,RouteRegistry.Foundation(routes,preserveEntryEvidence:false),
            sink,NullLogger.Instance,()=>new GameSession(8,new ChannelEntryExecutor(new LocalEntryExecutor(db,
                new LocalEntryTests.SyntheticTemplates()))){Account="duel"+(Interlocked.Increment(ref serial)%2)},
            module,nativePartyNotices:true,nativeChannelInformation:true);
        listener=server;
        await server.StartAsync();
        ushort one=await Seed(server,"DuelA"),two=await Seed(server,"DuelB");
        Check.True(one!=two);
        await Check.Eventually(()=>server.ActiveConnections==0);
        await UpdateSeeds(path,"level=100",2);

        static async Task Placement(Socket socket,ushort actor,byte area)
        {
            var notice=await ReadExpected(socket,0,23,0);
            Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(notice.Body));
            Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(notice.Body.AsSpan(2)));
            Check.Equal(area,notice.Body[6]);
        }
        static async Task PeerInfo(Socket socket,ushort other,byte[] profile)
        {
            Check.Bytes(profile,(await ReadExpected(socket,0,2,0)).Body);
            await ReadExpected(socket,0,3,0);
            await Placement(socket,other,0);
        }
        async Task<byte[]> Enter(Socket socket,ushort id,byte[]? other=null)
        {
            await socket.ConnectAsync(IPAddress.Loopback,server.GameChannelPort(channel));
            await ReadExpected(socket,0,1,0);
            Check.Equal((byte)13,(await ReadExpected(socket,1,1,0)).Body[3]);
            await Send(socket,4,[0,0],2);
            var selected=await ReadExpected(socket,1,4,2);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(selected.Body.AsSpan(9)));
            Check.Bytes([100,0,0,0],(await ReadExpected(socket,0,1378,2)).Body);
            await Send(socket,120,[],3);
            await ReadExpected(socket,1,120,3);
            await ReadExpected(socket,0,376,3);
            var profile=(await ReadExpected(socket,0,2,3)).Body;
            Check.Equal((byte)channel,profile[4]);
            foreach(ushort op in new ushort[]{2,124,9,22,23,53})await ReadExpected(socket,0,op,3);
            Check.Bytes([10,0],(await ReadExpected(socket,0,24,3)).Body[..2]);
            if(other!=null)await PeerInfo(socket,one,other);
            Check.Bytes([0,0],(await ReadExpected(socket,0,41,3)).Body);
            await Send(socket,120,[],4);
            await ReadExpected(socket,1,120,4);
            await ReadExpected(socket,0,2,4);
            return profile;
        }
        static async Task Say(Socket sender,ushort actor,ushort sequence,byte[] text,Socket? receiver,byte[] name)
        {
            await Send(sender,17,new PacketWriter().U8(3).U16(0).U32(0).Block(text).Bytes(),sequence);
            var line=new PacketWriter().U8(3).U16(actor).U8(0).Block(text).Bytes();
            Check.Bytes([..line,0,0,0,0],(await ReadExpected(sender,0,12,sequence)).Body);
            Check.Bytes([1],(await ReadExpected(sender,1,17,sequence)).Body);
            if(receiver!=null)Check.Bytes(new PacketWriter().Raw(line).Block(name).Bytes(),(await ReadExpected(receiver,0,12,0)).Body);
        }
        using var a=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        using var b=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        var first=await Enter(a,one);
        var second=await Enter(b,two,first);
        await PeerInfo(a,two,second);
        await Say(a,one,5,"hello"u8.ToArray(),b,"DuelA"u8.ToArray());
        await Say(b,two,5,"hi"u8.ToArray(),a,"DuelB"u8.ToArray());

        await Send(a,50,new PacketWriter().U8(0).Block("Arena"u8).U16(1).U8(0).U8(0).U8(0).Bytes(),6);
        Check.Bytes([1],(await ReadExpected(a,1,50,6)).Body);
        var created=(await ReadExpected(a,0,41,0)).Body;
        Check.Bytes(created,(await ReadExpected(b,0,41,0)).Body);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(created));
        ushort room=BinaryPrimitives.ReadUInt16LittleEndian(created.AsSpan(2));
        Check.True(room!=0);Check.Bytes("Arena"u8.ToArray(),created[9..14]);
        foreach(var socket in new[]{a,b})await Placement(socket,one,254);
        // No routing keys in this codec. The room owner speaks alone, and the lobby must see the return as its next frame.
        await Say(a,one,7,"room"u8.ToArray(),null,[]);
        await Send(a,52,[0,254],8);
        foreach(var socket in new[]{a,b})
        {
            await Placement(socket,one,0);
            if(socket==a)Check.Bytes([10,0],(await ReadExpected(socket,0,24,0)).Body[..2]);
            var seat=(await ReadExpected(socket,0,43,0)).Body;
            Check.Bytes(new PacketWriter().U16(room).U8(2).U8(1).U8(0).U8(255).U16(ushort.MaxValue).Bytes(),seat);
            var removed=(await ReadExpected(socket,0,42,0)).Body;
            Check.Equal(room,BinaryPrimitives.ReadUInt16LittleEndian(removed));
            Check.Equal((byte)0,removed[2]);
        }
        await Say(b,two,9,"back"u8.ToArray(),a,"DuelB"u8.ToArray());
        b.Dispose();
        Check.Equal(two,BinaryPrimitives.ReadUInt16LittleEndian((await ReadExpected(a,0,6,0)).Body));
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }
}
