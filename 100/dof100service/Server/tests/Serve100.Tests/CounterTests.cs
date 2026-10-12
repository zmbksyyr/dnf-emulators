using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CounterTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Counter test mode gate and independent synthetic fields",Gate);
        yield return("Counter real TCP split/coalesced requests commit ordered actual replies",RoundTrip);
        yield return("Counter invalid and duplicate requests preserve durable and memory state",InvalidAndDuplicate);
        yield return("Counter receipt failure rolls back earlier state update",ReceiptFailure);
        yield return("Counter actual deferred SQLite COMMIT failure preserves memory",CommitFailure);
        yield return("Counter committed reply send failure survives reconnect and replay",SendFailure);
        yield return("Counter retired late task cannot change replacement TCP session",LateOwner);
        yield return("Counter owner epoch fences a still-connected obsolete writer",LeaseFence);
        yield return("Counter full session queue cancels and rolls back prepared late writes",QueueClose);
        yield return("Counter backpressured receive batch stops without commits or task leaks",BackpressuredStop);
    }
    private static CounterRequest Open(uint id=7)=>new(id,0,0,0,0);
    private static CounterRequest Add(ulong request,ulong revision,int delta=1,uint id=7)=>new(id,1,request,revision,delta);
    internal static byte[] Frame(CounterRequest request,ushort sequence=1)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,
        CounterPackets.Class,CounterPackets.RequestOpcode,sequence,CounterPackets.WriteRequest(request));
    internal static async Task Write(Socket client,byte[] bytes)
    {int sent=0;while(sent<bytes.Length){int n=await client.SendAsync(bytes.AsMemory(sent),SocketFlags.None);Check.True(n>0);sent+=n;}}
    internal static async Task<CounterReply> Read(Socket client,ushort sequence=1)
    {
        byte[] bytes=new byte[45];int count=0;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(count<bytes.Length){int n=await client.ReceiveAsync(bytes.AsMemory(count),SocketFlags.None,timeout.Token);Check.True(n>0,"Unexpected reply EOF");count+=n;}
        // Independent offsets verify the synthetic contract, not just writer/reader agreement.
        Check.Equal((byte)0xFE,bytes[0]);Check.Equal((ushort)0xFF02,BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(1)));
        Check.Equal(45,BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(3)));Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(11)));
        var packet=PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient);var dto=CounterPackets.ReadReply(packet.Body);
        Check.Equal(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(29)),dto.Value);
        Check.Equal(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(37)),dto.Revision);return dto;
    }
    internal static async Task<CounterReply> Exchange(Socket client,CounterRequest request,ushort sequence=1)
    {await Write(client,Frame(request,sequence));return await Read(client,sequence);}
    private static void Reply(CounterReply actual,CounterStatus status,long value,ulong revision)
    {Check.Equal((byte)status,actual.Status);Check.Equal(value,actual.Value);Check.Equal(revision,actual.Revision);}
    private static async Task Gate()
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,0xFE,0xFF01);
        Check.True(!RouteRegistry.Foundation(CounterModule.Routes(false)).TryGet(key,out _));
        Check.True(RouteRegistry.Foundation(CounterModule.Routes(true)).TryGet(key,out _));
        Check.Throws<InvalidOperationException>(()=>new TestModuleOptions{CounterEnabled=true}.Validate(new ServerOptions()));
        new TestModuleOptions{CounterEnabled=true}.Validate(new ServerOptions{ChannelPort=0,GamePort=0});
        byte[] independent=Convert.FromHexString("07000000012A000000000000000200000000000000FDFFFFFF");
        var dto=CounterPackets.ReadRequest(independent);Check.Equal(7U,dto.CounterId);Check.Equal(42UL,dto.RequestId);Check.Equal(2UL,dto.ExpectedRevision);Check.Equal(-3,dto.Delta);
        Check.Throws<ProtocolException>(()=>CounterPackets.ReadRequest(independent[..^1]));
        Check.Throws<ProtocolException>(()=>CounterPackets.ReadRequest(independent.Concat(new byte[1]).ToArray()));
        var sink=new MemorySink();await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(),sink,NullLogger.Instance);
        await server.StartAsync();using var client=await Client(server.GamePort);await Write(client,Frame(Open()));
        await Check.Eventually(()=>sink.Count("UnsupportedOpcode")==1);Check.Equal(0,sink.Count("Sent"));
    }
    private static async Task RoundTrip()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);
        byte[] first=Frame(Open());foreach(byte b in first)await Write(client,[b]);Reply(await Read(client),CounterStatus.Opened,0,0);
        var originalSnapshot=f.Sessions.Single().Snapshot;
        byte[] combined=Enumerable.Range(1,6).SelectMany(i=>Frame(Add((ulong)i,(ulong)(i-1),i),(ushort)(i+1))).ToArray();
        await Write(client,combined);
        for(int i=1;i<=6;i++){var reply=await Read(client,(ushort)(i+1));Reply(reply,CounterStatus.Committed,i*(i+1)/2,(ulong)i);Check.Equal((ulong)i,reply.RequestId);}
        var saved=await f.Store.ReadCounterAsync(7,default);Check.Equal(21L,saved!.Value);Check.Equal(6L,saved.Revision);
        Check.Equal(saved,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());Check.Equal(6L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
        await f.Sessions.Single().SubmitAsync(new ObserveFrameCommand("OtherModuleObservation"));
        Check.Equal(saved,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());Check.Equal(0L,originalSnapshot.Get<CounterSnapshot>()!.Value);
        await Check.Eventually(()=>f.Sink.Memory.Count("Sent")==7);await f.DisposeAsync();
        var lines=File.ReadLines(f.TracePath).Select(line=>JsonDocument.Parse(line)).ToArray();
        try
        {
            Check.Equal(6,lines.Count(d=>d.RootElement.GetProperty("Outcome").GetString()=="TestCounterCommitted"));
            Check.True(lines.All(d=>d.RootElement.GetProperty("RawHex").GetString()!=null && d.RootElement.GetProperty("Connection").GetString()!=null));
            var sent=lines.Where(d=>d.RootElement.GetProperty("Outcome").GetString()=="Sent").ToArray();Check.Equal(7,sent.Length);
            Check.True(sent.All(d=>d.RootElement.GetProperty("Length").GetInt32()==45));
        }
        finally {foreach(var d in lines)d.Dispose();}
    }
    private static async Task InvalidAndDuplicate()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);
        Reply(await Exchange(client,Add(1,0)),CounterStatus.NotBound,0,0);Check.Equal<CounterSnapshot?>(null,await f.Store.ReadCounterAsync(7,default));
        Reply(await Exchange(client,new(0,0,0,0,0)),CounterStatus.Invalid,0,0);
        Reply(await Exchange(client,Open()),CounterStatus.Opened,0,0);
        var before=await f.Store.ReadCounterAsync(7,default);var memory=f.Sessions.Single().Snapshot.Get<CounterSnapshot>();
        foreach(var request in new[]{Add(1,0,101),Add(1,0,-1),Add(0,0),Add(ulong.MaxValue,0),new CounterRequest(7,2,1,0,1)})
        {Reply(await Exchange(client,request),CounterStatus.Invalid,0,0);Check.Equal(before,await f.Store.ReadCounterAsync(7,default));Check.Equal(memory,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());}
        Reply(await Exchange(client,Add(1,1)),CounterStatus.RevisionConflict,0,0);
        Reply(await Exchange(client,Add(1,0,10)),CounterStatus.Committed,10,1);var committed=await f.Store.ReadCounterAsync(7,default);
        Reply(await Exchange(client,Add(1,0,10)),CounterStatus.Duplicate,10,1);
        Reply(await Exchange(client,Add(1,0,9)),CounterStatus.DuplicateConflict,10,1);
        Check.Equal(committed,await f.Store.ReadCounterAsync(7,default));Check.Equal(committed,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());
        Reply(await Exchange(client,Add(3,1,-2)),CounterStatus.Committed,8,2);
        Reply(await Exchange(client,Add(1,0,10)),CounterStatus.StaleRequest,8,2);Check.Equal(2L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
    }
    private static async Task ReceiptFailure()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);await Exchange(client,Open());
        var before=await f.Store.ReadCounterAsync(7,default);
        Sql(f.Database,"CREATE TRIGGER fail_receipt BEFORE INSERT ON test_counter_commits BEGIN SELECT RAISE(ABORT,'test receipt failure'); END;");
        Reply(await Exchange(client,Add(99,0,9)),CounterStatus.PersistenceFailure,0,0);
        Check.True(f.Sink.Memory.Traces.Any(t=>t.Outcome=="TestCounterPersistenceFailure" && t.Detail!.Contains("phase=Prepare",StringComparison.Ordinal)));
        Check.Equal(before,await f.Store.ReadCounterAsync(7,default));Check.Equal(before,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());
        Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));Sql(f.Database,"DROP TRIGGER fail_receipt;");
        Reply(await Exchange(client,Add(99,0,9)),CounterStatus.Committed,9,1);
    }
    private static async Task CommitFailure()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);await Exchange(client,Open());
        var before=await f.Store.ReadCounterAsync(7,default);
        Sql(f.Database,"""
            CREATE TABLE fault_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE fault_child(id INTEGER REFERENCES fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER fail_commit AFTER INSERT ON test_counter_commits BEGIN INSERT INTO fault_child VALUES(999); END;
            """);
        Reply(await Exchange(client,Add(1,0,9)),CounterStatus.PersistenceFailure,0,0);
        Check.True(f.Sink.Memory.Traces.Any(t=>t.Outcome=="TestCounterPersistenceFailure" && t.Detail!.Contains("phase=Commit",StringComparison.Ordinal)));
        Check.Equal(before,await f.Store.ReadCounterAsync(7,default));Check.Equal(before,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());
        Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM fault_child"));
        Sql(f.Database,"DROP TRIGGER fail_commit;");Reply(await Exchange(client,Add(1,0,9)),CounterStatus.Committed,9,1);
    }
    private static async Task SendFailure()
    {
        var gate=new TraceGate(t=>t.Outcome=="Sending" && t.Raw.Length==45 && t.Raw[28]==(byte)CounterStatus.Committed);
        await using var f=await Fixture.Create(traceGate:gate);var client=await Client(f.Server.GamePort);
        await Exchange(client,Open());await Write(client,Frame(Add(1,0,5)));await gate.Entered.Task;
        try
        {
            Check.Equal(5L,(await f.Store.ReadCounterAsync(7,default))!.Value);
            client.LingerState=new(true,0);client.Dispose();await Check.Eventually(()=>!f.Sessions.First().Snapshot.Active);
        }
        finally {gate.Release.TrySetResult();client.Dispose();}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);Check.Equal(1,f.Sink.Memory.Count("SendFailed"));Check.Equal(1,f.Sink.Memory.Count("TestCounterCommitted"));
        Check.Equal(1,f.Sink.Memory.Count("Sent"));Check.Equal(45,f.Sink.Memory.Traces.Single(t=>t.Outcome=="SendFailed").Raw.Length);
        using var reconnect=await Client(f.Server.GamePort);Reply(await Exchange(reconnect,Open()),CounterStatus.Opened,5,1);
        Reply(await Exchange(reconnect,Add(1,0,5)),CounterStatus.Duplicate,5,1);Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
    }
    private static async Task LateOwner()
    {
        GatedStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new GatedStore(s,ignoreCancellation:true));
        var old=await Client(f.Server.GamePort);await Exchange(old,Open());await Write(old,Frame(Add(1,0,100)));await gate!.Entered.Task;
        try
        {
            old.Dispose();await Check.Eventually(()=>!f.Sessions.First().Snapshot.Active);
            using var replacement=await Client(f.Server.GamePort);Reply(await Exchange(replacement,Open()),CounterStatus.Opened,0,0);
            Reply(await Exchange(replacement,Add(1,0,17)),CounterStatus.Committed,17,1);
            var newSnapshot=f.Sessions.Last().Snapshot.Get<CounterSnapshot>();gate.Release.TrySetResult();await f.Sessions.First().Completion;
            Check.Equal(newSnapshot,await f.Store.ReadCounterAsync(7,default));Check.Equal(newSnapshot,f.Sessions.Last().Snapshot.Get<CounterSnapshot>());
            Check.Equal(0L,f.Sessions.First().Snapshot.Get<CounterSnapshot>()!.Value);Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
        }
        finally {gate.Release.TrySetResult();old.Dispose();}
    }
    private static async Task LeaseFence()
    {
        await using var f=await Fixture.Create();using var old=await Client(f.Server.GamePort);await Exchange(old,Open());
        using var replacement=await Client(f.Server.GamePort);await Exchange(replacement,Open());Reply(await Exchange(replacement,Add(1,0,4)),CounterStatus.Committed,4,1);
        Reply(await Exchange(old,Add(1,0,99)),CounterStatus.LeaseLost,0,0);
        Check.Equal(4L,(await f.Store.ReadCounterAsync(7,default))!.Value);Check.Equal(4L,f.Sessions.Last().Snapshot.Get<CounterSnapshot>()!.Value);
    }
    private static async Task QueueClose()
    {
        string db=Path.Combine(Program.Work,"counter-queue.db");var store=new SqliteStateStore(db);await store.InitializeCounterAsync(default);
        var gate=new GatedStore(store,ignoreCancellation:true);await using var session=new GameSession(1,new CounterExecutor(gate));
        await session.SubmitAsync(new CounterCommand(7,0,0,0,0));var before=await store.ReadCounterAsync(7,default);
        var first=session.SubmitAsync(new CounterCommand(7,1,1,0,1));await gate.Entered.Task;
        var second=session.SubmitAsync(new CounterCommand(7,1,2,1,1));var third=session.SubmitAsync(new CounterCommand(7,1,3,2,1));
        try {await Check.Eventually(()=>session.QueuedCommands==1);Check.True(!third.IsCompleted);session.Cancel();}
        finally {gate.Release.TrySetResult();}
        foreach(var task in new[]{first,second,third})await Check.ThrowsAsync<OperationCanceledException>(async()=>await task);
        await session.Completion;Check.Equal(before,await store.ReadCounterAsync(7,default));Check.Equal(before,session.Snapshot.Get<CounterSnapshot>());
        Check.Equal(0L,Scalar(db,"SELECT count(*) FROM test_counter_commits"));
    }
    private static async Task BackpressuredStop()
    {
        GatedStore? gate=null;await using var f=await Fixture.Create(storeFactory:s=>gate=new GatedStore(s));using var client=await Client(f.Server.GamePort);
        await Exchange(client,Open());await Write(client,Frame(Add(1,0)));await gate!.Entered.Task;
        await Write(client,Enumerable.Range(2,4).SelectMany(i=>Frame(Add((ulong)i,(ulong)i-1))).ToArray());
        try
        {
            await Check.Eventually(()=>f.Sink.Memory.Count("Received")==6);
            int cp=f.Server.ChannelPort,gp=f.Server.GamePort;await f.Server.StopAsync();Check.Equal(0,f.Server.ActiveConnections);
            Check.Equal(0L,(await f.Store.ReadCounterAsync(7,default))!.Value);Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
            Bind(cp);Bind(gp);Check.Equal(0,f.Sink.Memory.Count("ConnectionFailure"));
        }
        finally {gate.Release.TrySetResult();}
    }
    private static void Bind(int port){using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);socket.Bind(new IPEndPoint(IPAddress.Loopback,port));}
    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
    private static void Sql(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var c=db.CreateCommand();c.CommandText=text;c.ExecuteNonQuery();}
    private static long Scalar(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var c=db.CreateCommand();c.CommandText=text;return (long)c.ExecuteScalar()!;}

    private sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}
        public required TcpServer Server {get;init;}
        public required DiagnosticTap Sink {get;init;}
        public required string Database {get;init;}
        public required string TracePath {get;init;}
        public required ConcurrentQueue<GameSession> Sessions {get;init;}
        private int _disposed;
        public static async Task<Fixture> Create(Func<ICounterStore,ICounterStore>? storeFactory=null,TraceGate? traceGate=null)
        {
            string folder=Path.Combine(Program.Work,"counter-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            string db=Path.Combine(folder,"counter.db"),trace=Path.Combine(folder,"frames.jsonl");var store=new SqliteStateStore(db);await store.InitializeCounterAsync(default);
            var sink=new DiagnosticTap(trace,traceGate);var sessions=new ConcurrentQueue<GameSession>();var executorStore=storeFactory?.Invoke(store) ?? store;
            var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
                RouteRegistry.Foundation(CounterModule.Routes(true)),sink,NullLogger.Instance,
                ()=>{var s=new GameSession(1,new CounterExecutor(executorStore));sessions.Enqueue(s);return s;});
            var fixture=new Fixture{Store=store,Server=server,Sink=sink,Database=db,TracePath=trace,Sessions=sessions};
            await server.StartAsync();return fixture;
        }
        public async ValueTask DisposeAsync(){if(Interlocked.Exchange(ref _disposed,1)!=0)return;await Server.DisposeAsync();await Sink.DisposeAsync();}
    }
    private sealed class TraceGate(Func<FrameTrace,bool> predicate)
    {
        private int _entered;
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask Wait(FrameTrace trace)
        {if(predicate(trace) && Interlocked.Exchange(ref _entered,1)==0){Entered.TrySetResult();await Release.Task;}}
    }
    private sealed class DiagnosticTap(string path,TraceGate? gate) : IDiagnosticSink,IAsyncDisposable
    {
        private readonly JsonLinesDiagnosticSink _file=new(path,1);
        public MemorySink Memory {get;}=new();
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {await Memory.RecordAsync(trace,token);await _file.RecordAsync(trace,token);if(gate!=null)await gate.Wait(trace);}
        public ValueTask DisposeAsync()=>_file.DisposeAsync();
    }
    private sealed class GatedStore(ICounterStore inner,bool ignoreCancellation=false) : ICounterStore
    {
        private int _once;
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeCounterAsync(CancellationToken token)=>inner.InitializeCounterAsync(token);
        public Task<CounterSnapshot?> ReadCounterAsync(uint id,CancellationToken token)=>inner.ReadCounterAsync(id,token);
        public ValueTask<IPreparedCounterWrite> PrepareOpenAsync(uint id,Guid owner,CancellationToken token)=>inner.PrepareOpenAsync(id,owner,token);
        public async ValueTask<IPreparedCounterWrite> PrepareAddAsync(CounterSnapshot expected,CounterSnapshot next,CancellationToken token)
        {
            if(Interlocked.Exchange(ref _once,1)==0){Entered.TrySetResult();if(ignoreCancellation)await Release.Task;else await Release.Task.WaitAsync(token);}
            return await inner.PrepareAddAsync(expected,next,ignoreCancellation?CancellationToken.None:token);
        }
    }
}
