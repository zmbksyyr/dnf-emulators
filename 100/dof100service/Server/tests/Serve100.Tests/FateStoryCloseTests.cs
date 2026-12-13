using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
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

// Synthetic vectors and isolated real SQLite/TCP. AF044 story close211BE0
// sends event4171/action7, exactly8B. Its business effect remains unknown;
// these tests prove scoped rejection, never native reward or UI completion.
internal static class FateStoryCloseTests
{
    private static byte[] Native()=>Convert.FromHexString("4B10000007000000");
    private const string Unsupported="Story-window close business effect is not yet confirmed";
    private const string Forged="Story-window close requires its complete native lifecycle report";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate story close independent native8 exact selector immutable body and no reset alias",Protocol);
        yield return("Fate story close actual serial owner and SQLite reject without writes rewards rank reset or reconnect mutation",Owner);
        yield return("Fate story close real TCP complete47 rejection query barrier and retired owner never grant storybook",Tcp);
    }

    private static Task Protocol()
    {
        byte[] literal=Native();var request=LocalFatePackets.ReadStoryClose8(literal);
        Check.Bytes(Native(),request.CompleteBody.ToArray());literal[7]=255;
        Check.Bytes(Native(),request.CompleteBody.ToArray());
        foreach(int width in new[]{0,7,9,12,16})
        {var bytes=new byte[width];Native().AsSpan(0,Math.Min(width,8)).CopyTo(bytes);Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadStoryClose8(bytes));}
        foreach(string hex in new[]{"4A10000007000000","FFFFFFFF07000000","4B10000003000000","4B10000006000000"})
            Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadStoryClose8(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalFatePackets.ReadReset8(Native()));
        // Known8B reset bodies retain their own operands; story close cannot
        // borrow a missing rank or the blessing/sin reset semantics.
        Check.Equal(3,LocalFatePackets.ReadReset8(Convert.FromHexString("4B10000003000000")).Action);
        Check.Equal(6,LocalFatePackets.ReadReset8(Convert.FromHexString("4B10000006000000")).Action);
        return Task.CompletedTask;
    }

    private sealed class StoryCatalog : ILocalFateCatalog
    {public LocalFateDefinition? Definition {get;}=FateRulesTests.Definition();}
    private sealed class ObservedStore(SqliteStateStore actual) : ILocalAssetsStore
    {
        public int Reads,PreparedWrites;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {Interlocked.Increment(ref Reads);return actual.ReadAssetsAsync(expected,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Interlocked.Increment(ref PreparedWrites);return actual.PrepareAssetsAsync(expected,before,next,token);}
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {Interlocked.Increment(ref PreparedWrites);return actual.PrepareGameplayChangeAsync(expected,before,character,next,token);}
    }
    private static GameSession Session(SqliteStateStore store,ObservedStore observed,StoryCatalog catalog)
    {
        var clock=new FateExchangeGameTests.Clock();
        return FateExchangeGameTests.Session(store,clock,entry:new LocalFateExecutor(observed,catalog,new FoundationExecutor(),()=>clock.Now,_=>0));
    }
    private static async Task<FateExchangeStorageTests.Fixture> Seed()
    {
        var seed=await FateExchangeStorageTests.Fixture.Create();await seed.MoveShop(true);
        var character=seed.Account.Selected!;
        // Nonzero ranks and story facts make accidental reset/claim effects
        // observable, instead of proving only that empty state stays empty.
        var profile=LocalFateProfile.Empty with {StoryCount=3,StoryWeek="20261008",ArchangelPoints=100,FullClears=1,
            Blessings=[1,0,0,0,0,0,0],Sins=[1,0,0,0,0,0,0],DailyClaims=ImmutableHashSet.Create("20261013:1")};
        await seed.Save(seed.Assets,character with {Gameplay=character.Gameplay with {Fate=profile}});return seed;
    }
    private static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static LocalFateStoryCloseCommand Close()=>new(Native().ToImmutableArray());
    private static async Task Reject(GameSession owner,LocalFateStoryCloseCommand command,string reason,CancellationToken token)
    {
        var result=await owner.SubmitAsync(command,token);Check.True(result.Outcome is LocalFateOutcome);
        var outcome=(LocalFateOutcome)result.Outcome!;Check.Equal(LocalFateStatus.Rejected,outcome.Result);
        Check.Equal(reason,outcome.Reason);Check.True(!outcome.Apply && outcome.StateChanges.IsEmpty && !outcome.MailChanged);
    }
    private static async Task Owner()
    {
        var seed=await Seed();var observed=new ObservedStore(seed.Store);var catalog=new StoryCatalog();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));string retained;
        await using(var owner=Session(seed.Store,observed,catalog))
        {
            await owner.SubmitAsync(new FateExchangeGameTests.Boot(),deadline.Token);
            Check.Equal(LocalEntryPhase.TownReady,Account(owner).Phase);Check.True(!owner.Snapshot.Get<LocalTownRecovery>()!.Current(Account(owner)));
            var account=Account(owner);var assets=owner.Snapshot.Get<LocalAssetsSnapshot>();string durable=Durable(seed.Path);
            await Reject(owner,Close(),Unsupported,deadline.Token);await Reject(owner,Close(),Unsupported,deadline.Token);
            foreach(var body in new[]{default(ImmutableArray<byte>),Native()[..7].ToImmutableArray(),
                Convert.FromHexString("4B1000000700000000000000").ToImmutableArray(),
                Convert.FromHexString("4A10000007000000").ToImmutableArray(),Convert.FromHexString("4B10000003000000").ToImmutableArray()})
                await Reject(owner,new(body),Forged,deadline.Token);
            Check.True(ReferenceEquals(account,Account(owner)));Check.True(ReferenceEquals(assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            Check.Equal(durable,Durable(seed.Path));Check.Equal(0,observed.PreparedWrites);Check.Equal(3,Account(owner).Selected!.Gameplay.Fate.StoryCount);
            int reads=observed.Reads;var executor=new LocalFateExecutor(observed,catalog,new FoundationExecutor());
            var foreign=await executor.ExecuteAsync(Close(),new(Guid.NewGuid(),owner.Snapshot),deadline.Token);
            Check.Equal(LocalFateStatus.LeaseLost,((LocalFateOutcome)foreign.Outcome!).Result);Check.True(foreign.Prepared is null);
            Check.Equal(reads,observed.Reads);Check.Equal(durable,Durable(seed.Path));retained=Durable(seed.Path,false);
        }
        await using(var replacement=Session(seed.Store,observed,catalog))
        {
            await replacement.SubmitAsync(new FateExchangeGameTests.Boot(),deadline.Token);
            Check.Equal(retained,Durable(seed.Path,false));await Reject(replacement,Close(),Unsupported,deadline.Token);
            Check.Equal(retained,Durable(seed.Path,false));Check.Equal(0,observed.PreparedWrites);
            Check.Equal(1,Account(replacement).Selected!.Gameplay.Fate.Blessings[0]);Check.Equal(1,Account(replacement).Selected!.Gameplay.Fate.Sins[0]);
        }
        using var file=new FileStream(seed.Path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length>0);
    }

    // Independent common failure header + event4171 + ten zero I32 slots.
    private static byte[] Rejected47(){var bytes=new byte[47];bytes[3]=0x4B;bytes[4]=0x10;return bytes;}
    private static async Task Send(Socket socket,ushort opcode,byte[] body,ushort sequence,CancellationToken token)
    {
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body);int at=0;
        while(at<raw.Length){int written=await socket.SendAsync(raw.AsMemory(at),SocketFlags.None,token);if(written==0)throw new EndOfStreamException();at+=written;}
    }
    private static async Task<WirePacket> Expected(Socket socket,ushort opcode,ushort sequence,CancellationToken token)
    {
        async Task Exact(Memory<byte> bytes)
        {int at=0;while(at<bytes.Length){int read=await socket.ReceiveAsync(bytes[at..],SocketFlags.None,token);if(read==0)throw new EndOfStreamException();at+=read;}}
        var header=new byte[16];await Exact(header);int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3));
        Check.True(length is >=16 and <=1024);var raw=new byte[length];header.CopyTo(raw,0);await Exact(raw.AsMemory(16));
        var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        Check.Equal((byte)1,packet.Class);Check.Equal(opcode,packet.Opcode);Check.Equal(sequence,packet.Sequence);Check.True(!packet.Compressed);return packet;
    }
    private static async Task QueryBarrier(Socket socket,ushort sequence,CancellationToken token)
    {
        await Send(socket,707,Convert.FromHexString("0689D717"),sequence,token); // NPC400001286, native U32.
        var packet=await Expected(socket,707,sequence,token);Check.Equal(73,packet.Body.Length);Check.Equal((byte)1,packet.Body[0]);
        Check.Equal(7,BinaryPrimitives.ReadInt32LittleEndian(packet.Body.AsSpan(9)));
    }
    private static async Task Tcp()
    {
        var seed=await Seed();await using var fixture=await TcpFixture.Create(seed);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (oldSocket,oldOwner)=await fixture.Open(deadline.Token);string original=Durable(seed.Path);
        for(ushort index=1;index<=2;index++)
        {
            await Send(oldSocket,681,Native(),index,deadline.Token);
            Check.Bytes(Rejected47(),(await Expected(oldSocket,681,index,deadline.Token)).Body);
            await QueryBarrier(oldSocket,(ushort)(index+10),deadline.Token);
        }
        Check.Equal(original,Durable(seed.Path));Check.Equal(1,fixture.Server.ActiveConnections);Check.Equal(0,fixture.Sink.Count("ConnectionFailure"));
        var diagnostic=fixture.Sink.Traces.First(row=>row.Outcome=="LocalFateRejected" && row.Opcode==681
            && row.Detail?.StartsWith("{",StringComparison.Ordinal)==true);
        Check.Bytes(Native(),PacketCodec.Decode(diagnostic.Raw,TransportKind.Game,PacketDirection.ClientToServer).Body);
        using(var detail=JsonDocument.Parse(diagnostic.Detail!))Check.Equal(Unsupported,detail.RootElement.GetProperty("Reason").GetString());
        string retained=Durable(seed.Path,false);var (currentSocket,currentOwner)=await fixture.Open(deadline.Token);
        Check.True(currentOwner.Id!=oldOwner.Id);Check.Equal(retained,Durable(seed.Path,false));
        // The first connection still has its old snapshot. A new real owner has
        // taken the SQLite lease; the close route must not bypass that fence.
        await Send(oldSocket,681,Native(),3,deadline.Token);var one=new byte[1];
        Check.Equal(0,await oldSocket.ReceiveAsync(one,SocketFlags.None,deadline.Token));
        await oldOwner.Completion.WaitAsync(deadline.Token);await Check.Eventually(()=>fixture.Server.ActiveConnections==1);
        await Send(currentSocket,681,Native(),4,deadline.Token);
        Check.Bytes(Rejected47(),(await Expected(currentSocket,681,4,deadline.Token)).Body);
        await QueryBarrier(currentSocket,14,deadline.Token);
        Check.Equal(retained,Durable(seed.Path,false));Check.Equal(0,fixture.Observed.PreparedWrites);
        Check.Equal(3,Account(currentOwner).Selected!.Gameplay.Fate.StoryCount);Check.True(!oldOwner.Snapshot.Active);
        Check.True(fixture.Sink.Traces.Any(row=>row.Outcome=="LocalFateLeaseLost"));
    }

    private static string Durable(string path,bool includeOwner=true)
    {
        path=Path.GetFullPath(path);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\",StringComparison.Ordinal))
            path=path.StartsWith(@"\\",StringComparison.Ordinal)?@"\\?\UNC\"+path[2..]:@"\\?\"+path;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());db.Open();
        var rows=new List<string>();
        foreach(string sql in new[]{includeOwner?"SELECT * FROM local_entry_accounts ORDER BY account":"SELECT asset_revision,cera,cargo_capacity FROM local_entry_accounts ORDER BY account",
            "SELECT * FROM local_entry_characters ORDER BY id","SELECT rowid,* FROM local_item_assets ORDER BY rowid",
            "SELECT rowid,* FROM local_weapon_assets ORDER BY rowid","SELECT * FROM local_asset_sequences ORDER BY name",
            "SELECT * FROM local_fate_exchange_purchases ORDER BY account_revision"})
        {
            using var command=db.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();
            while(reader.Read())rows.Add(JsonSerializer.Serialize(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray()));
        }
        return string.Join('\n',rows);
    }
    private sealed class BootLifecycle(Channel<GameSession> ready) : IConnectionLifecycle
    {
        public async ValueTask OpenedAsync(TransportKind transport,RouteContext context,CancellationToken token)
        {await context.Session.SubmitAsync(new FateExchangeGameTests.Boot(),token);await ready.Writer.WriteAsync(context.Session,token);}
        public ValueTask ClosedAsync(TransportKind transport,GameSession session)=>ValueTask.CompletedTask;
    }
    private sealed class TcpFixture : IAsyncDisposable
    {
        public required TcpServer Server;public required string Database;public required ObservedStore Observed;public MemorySink Sink {get;}=new();
        private readonly Channel<GameSession> _ready=Channel.CreateBounded<GameSession>(2);
        private readonly ConcurrentQueue<GameSession> _sessions=new();private readonly ConcurrentBag<Socket> _sockets=[];
        public static async Task<TcpFixture> Create(FateExchangeStorageTests.Fixture seed)
        {
            var fixture=new TcpFixture{Server=null!,Database=seed.Path,Observed=new(seed.Store)};var catalog=new StoryCatalog();
            fixture.Server=new(new(){ChannelPort=0,GamePort=0,MaximumConnections=2,ReceiveQueueCapacity=4,SendQueueCapacity=4},
                new RouteRegistry(LocalFateModule.Routes(LocalFateExchangeModule.Routes(),catalog)),fixture.Sink,NullLogger.Instance,()=>
                {var owner=Session(seed.Store,fixture.Observed,catalog);fixture._sessions.Enqueue(owner);return owner;},new BootLifecycle(fixture._ready));
            try{await fixture.Server.StartAsync();return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<(Socket Socket,GameSession Owner)> Open(CancellationToken token)
        {
            var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};_sockets.Add(socket);
            try{await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort,token);return(socket,await _ready.Reader.ReadAsync(token));}catch{socket.Dispose();throw;}
        }
        public async ValueTask DisposeAsync()
        {
            foreach(var socket in _sockets)socket.Dispose();int game=Server.GamePort,channel=Server.ChannelPort;
            try{await Server.DisposeAsync();}finally{await File.WriteAllLinesAsync(Database+".story-close-tcp.jsonl",Sink.Traces.Select(row=>JsonSerializer.Serialize(row)));}
            Check.Equal(0,Server.ActiveConnections);Check.True(_sessions.All(owner=>owner.Completion.IsCompleted && !owner.Snapshot.Active));
            foreach(int port in new[]{game,channel}.Where(port=>port!=0))
            {using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using var file=new FileStream(Database,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Check.True(file.Length>0);
        }
    }
}
