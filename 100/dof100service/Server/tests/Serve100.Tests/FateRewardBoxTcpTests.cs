using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// One representative ordinary material exercises actual160 dispatch, prepared
// SQLite publication, complete replacement bag, exact replay and owner fencing.
// Lower-layer rules already cover all3 products and COMMIT faults.
internal static class FateRewardBoxTcpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate ordinary booster real TCP ACK160 bag only replay refusal barrier and retired owner EOF",Flow);
    }
    private static byte[] Open(uint count=1)
    {var bytes=new byte[8];bytes[0]=65;BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2),count);return bytes;}
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence,CancellationToken token)
    {
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
        while(at<raw.Length){int sent=await socket.SendAsync(raw.AsMemory(at),SocketFlags.None,token);if(sent==0)throw new EndOfStreamException();at+=sent;}
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort opcode,ushort sequence,CancellationToken token)
    {
        async Task Exact(Memory<byte> bytes)
        {int at=0;while(at<bytes.Length){int n=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(n==0)throw new EndOfStreamException();at+=n;}}
        var header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
        Check.True(length is >=16 and <=4096);var raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));
        var frame=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal(cls,frame.Class);Check.Equal(opcode,frame.Opcode);Check.Equal(sequence,frame.Sequence);Check.True(!frame.Compressed);return frame;
    }
    private static async Task Barrier(Socket socket,ushort sequence,CancellationToken token)
    {
        await Send(socket,707,Convert.FromHexString("0589D717"),sequence,token); // Seria NPC400001285.
        var frame=await Expected(socket,1,707,sequence,token);Check.Equal(73,frame.Body.Length);Check.Equal((byte)1,frame.Body[0]);
    }
    private static byte[] Bag()
    {
        // Empty equipment row0, ordinary test row1, reward material slot121.
        // Independent N13 header and119-row offsets, no production bag builder.
        var bytes=new byte[362];bytes[3]=3;bytes[124]=1;bytes[126]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(243),121);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(245),10319615);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(249),50);return bytes;
    }
    private static string Durable(string path)
    {
        path=Path.GetFullPath(path);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))
            path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        var rows=new List<string>();
        foreach(string sql in new[]{"SELECT asset_revision,cera FROM local_entry_accounts ORDER BY account",
            "SELECT * FROM local_entry_characters ORDER BY id","SELECT rowid,* FROM local_item_assets ORDER BY rowid",
            "SELECT * FROM local_asset_sequences ORDER BY name","SELECT * FROM local_fate_exchange_purchases ORDER BY account_revision"})
        {
            using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();
            while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        }
        return string.Join('\n',rows);
    }
    private static LocalAssetsSnapshot Assets(GameSession owner)=>owner.Snapshot.Get<LocalAssetsSnapshot>()!;
    private static async Task Flow()
    {
        var seed=await FateRewardBoxGameTests.Seed();await using var fixture=await Fixture.Create(seed);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (socket,owner)=await fixture.Open(deadline.Token);long revision=Assets(owner).Revision,shared=Assets(owner).AccountRevision;
        var material=Assets(owner).Items.Single(row=>row.Location==45);
        await Send(socket,160,Open(),10,deadline.Token);
        var ack=await Expected(socket,1,160,10,deadline.Token);var bag=await Expected(socket,0,13,10,deadline.Token);
        Check.Bytes(Convert.FromHexString("0100522A351D410001000000000000000100FF769D00320000000001"),ack.Body);
        Check.Bytes(Bag(),bag.Body);await Barrier(socket,11,deadline.Token); // Also excludes an unsolicited45 replacement.
        Check.Equal(revision+1,Assets(owner).Revision);Check.Equal(shared,Assets(owner).AccountRevision);
        Check.True(LocalItemRules.Same(material,Assets(owner).Items.Single(row=>row.Location==45)));
        var reward=Assets(owner).Items.Single(row=>row.Template.TemplateId==10319615);Check.True(reward.InstanceId!=Guid.Empty);
        Check.Equal(reward.InstanceId,Assets(owner).Receipts.Single().Value.Grants.Single().InstanceId);
        Check.True(LocalItemRules.SameAssets(Assets(owner),await seed.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,deadline.Token)));
        string committed=Durable(seed.Path);
        await Send(socket,160,Open(),10,deadline.Token);
        Check.Bytes(ack.Raw,(await Expected(socket,1,160,10,deadline.Token)).Raw);
        Check.Bytes(bag.Raw,(await Expected(socket,0,13,10,deadline.Token)).Raw);await Barrier(socket,12,deadline.Token);
        await Send(socket,160,Open(2),10,deadline.Token);Check.Bytes([0,0,0],(await Expected(socket,1,160,10,deadline.Token)).Body);
        await Barrier(socket,13,deadline.Token);Check.Equal(committed,Durable(seed.Path));Check.Equal(0,fixture.Sink.Count("ConnectionFailure"));
        var (freshSocket,freshOwner)=await fixture.Open(deadline.Token);Check.True(freshOwner.Id!=owner.Id);Check.Equal(committed,Durable(seed.Path));
        Check.Equal(reward.InstanceId,Assets(freshOwner).Items.Single(row=>row.Template.TemplateId==10319615).InstanceId);
        await Send(socket,160,Open(),14,deadline.Token);Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,deadline.Token));
        await owner.Completion.WaitAsync(deadline.Token);await Check.Eventually(()=>fixture.Server.ActiveConnections==1);
        await Send(freshSocket,160,Open(),10,deadline.Token);Check.Bytes([0,0,0],(await Expected(freshSocket,1,160,10,deadline.Token)).Body);
        await Barrier(freshSocket,15,deadline.Token);Check.Equal(committed,Durable(seed.Path));Check.Equal(1,Assets(freshOwner).Receipts.Count);
    }
    private sealed class Boot(Channel<GameSession> ready) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new FateExchangeGameTests.Boot(),token);await ready.Writer.WriteAsync(context.Session,token);}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required TcpServer Server;public required string Database;public MemorySink Sink {get;}=new();
        private readonly Channel<GameSession> _ready=Channel.CreateBounded<GameSession>(2);
        private readonly ConcurrentQueue<GameSession> _sessions=new();private readonly ConcurrentBag<Socket> _sockets=[];
        public static async Task<Fixture> Create(FateExchangeStorageTests.Fixture seed)
        {
            var fixture=new Fixture{Server=null!,Database=seed.Path};
            fixture.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=4,SendQueueCapacity=4},
                new RouteRegistry(LocalFateBoxModule.Routes(LocalFateExchangeModule.Routes())),fixture.Sink,NullLogger.Instance,()=>
                {var owner=FateRewardBoxGameTests.CreateSession(seed.Store);fixture._sessions.Enqueue(owner);return owner;},new Boot(fixture._ready));
            try{await fixture.Server.StartAsync();return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<(Socket,GameSession)> Open(CancellationToken token)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};_sockets.Add(socket);
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,token);return(socket,await _ready.Reader.ReadAsync(token));}catch{socket.Dispose();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            foreach(var socket in _sockets)socket.Dispose();int game=Server.GamePort,channel=Server.ChannelPort;
            try{await Server.DisposeAsync();}finally{await File.WriteAllLinesAsync(Database+".reward-tcp.jsonl",Sink.Traces.Select(row=>JsonSerializer.Serialize(row)));}
            Check.Equal(0,Server.ActiveConnections);Check.True(_sessions.All(owner=>owner.Completion.IsCompleted && !owner.Snapshot.Active));
            foreach(int port in new[]{game,channel}.Where(port=>port!=0))
            {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using var file=new FileStream(Database,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length>0);
        }
    }
}
