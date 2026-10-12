using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class SharedBoundaryTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Shared modules explicit gate and independent wire boundaries",Gate);
        yield return("Shared modules real TCP mixed split/coalesced ordered commits and replay semantics",RoundTrip);
        yield return("Shared modules second table failure rolls back counter and receipt",()=>Failure(false));
        yield return("Shared modules deferred COMMIT failure rolls back both memory states",()=>Failure(true));
        yield return("Shared modules readers observe one immutable two-state publication",AtomicPublication);
        yield return("Shared modules committed send failure recovers both states on reconnect",SendFailure);
        yield return("Shared modules replacement owner fences cross-module obsolete writer",OwnerFence);
    }
    private static AdjustmentRequest Add(ulong request,ulong revision,int delta=1)=>new(7,request,revision,delta);
    internal static byte[] Frame(AdjustmentRequest request,ushort sequence=1)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,
        AdjustmentPackets.Class,AdjustmentPackets.RequestOpcode,sequence,AdjustmentPackets.WriteRequest(request));
    internal static async Task<AdjustmentReply> Read(Socket client,ushort sequence=1)
    {
        byte[] raw=new byte[61];int count=0;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(count<raw.Length){int n=await client.ReceiveAsync(raw.AsMemory(count),SocketFlags.None,timeout.Token);Check.True(n>0,"Unexpected adjustment EOF");count+=n;}
        Check.Equal((byte)0xFE,raw[0]);Check.Equal((ushort)0xFF04,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(1)));
        Check.Equal(61,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(3)));Check.Equal(sequence,BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(11)));
        var result=AdjustmentPackets.ReadReply(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient).Body);
        Check.Equal(BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(45)),result.TotalApplied);
        Check.Equal(BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(53)),result.Operations);return result;
    }
    private static async Task<AdjustmentReply> Exchange(Socket client,AdjustmentRequest request,ushort sequence=1)
    {await CounterTests.Write(client,Frame(request,sequence));return await Read(client,sequence);}
    private static void Reply(AdjustmentReply reply,CounterStatus status,long value,ulong revision,long total,long operations)
    {Check.Equal((byte)status,reply.Status);Check.Equal(value,reply.Value);Check.Equal(revision,reply.Revision);Check.Equal(total,reply.TotalApplied);Check.Equal(operations,reply.Operations);}
    private static Task Gate()
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,0xFE,0xFF03);
        Check.True(!RouteRegistry.Foundation(AdjustmentModule.Routes(false)).TryGet(key,out _));
        Check.True(RouteRegistry.Foundation(CounterModule.Routes(true).Concat(AdjustmentModule.Routes(true))).TryGet(key,out _));
        Check.Throws<InvalidOperationException>(()=>new TestModuleOptions{SharedBoundaryEnabled=true}.Validate(new(){ChannelPort=0,GamePort=0}));
        Check.Throws<InvalidOperationException>(()=>new TestModuleOptions{CounterEnabled=true,SharedBoundaryEnabled=true}.Validate(new()));
        new TestModuleOptions{CounterEnabled=true,SharedBoundaryEnabled=true}.Validate(new(){ChannelPort=0,GamePort=0});
        var independent=Convert.FromHexString("070000002A000000000000000200000000000000FDFFFFFF");
        Check.Equal(new AdjustmentRequest(7,42,2,-3),AdjustmentPackets.ReadRequest(independent));Check.Bytes(independent,AdjustmentPackets.WriteRequest(Add(42,2,-3)));
        Check.Throws<ProtocolException>(()=>AdjustmentPackets.ReadRequest(independent[..^1]));
        Check.Throws<ProtocolException>(()=>AdjustmentPackets.ReadRequest(independent.Concat(new byte[1]).ToArray()));
        return Task.CompletedTask;
    }
    private static async Task RoundTrip()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);
        await CounterTests.Exchange(client,new(7,0,0,0,0));var first=f.Sessions.Single().Snapshot;
        byte[] b=Frame(Add(1,0,10),2);foreach(byte part in b)await CounterTests.Write(client,[part]);Reply(await Read(client,2),CounterStatus.Committed,10,1,10,1);
        var before=f.Sessions.Single().Snapshot;
        byte[] merged=CounterTests.Frame(new(7,1,2,1,3),3).Concat(Frame(Add(3,2,-2),4)).Concat(CounterTests.Frame(new(7,1,4,3,5),5)).ToArray();
        await CounterTests.Write(client,merged);
        var a=await CounterTests.Read(client,3);Check.Equal(13L,a.Value);Check.Equal(2UL,a.Revision);
        Reply(await Read(client,4),CounterStatus.Committed,11,3,8,2);a=await CounterTests.Read(client,5);Check.Equal(16L,a.Value);Check.Equal(4UL,a.Revision);
        // IDs belong to the shared sample counter. Replaying A through B cannot create a B journal mutation.
        Reply(await Exchange(client,Add(4,3,5)),CounterStatus.Duplicate,16,4,8,2);
        foreach(var request in new[]{Add(5,4,101),Add(5,4,-17),Add(0,4),Add(ulong.MaxValue,4)})
            Reply(await Exchange(client,request),CounterStatus.Invalid,16,4,8,2);
        Reply(await Exchange(client,Add(5,2)),CounterStatus.RevisionConflict,16,4,8,2);
        Reply(await Exchange(client,Add(4,3,6)),CounterStatus.DuplicateConflict,16,4,8,2);
        var counter=await f.Store.ReadCounterAsync(7,default);var adjustment=await f.Store.ReadAdjustmentAsync(7,default);
        Check.Equal(counter,f.Sessions.Single().Snapshot.Get<CounterSnapshot>());Check.Equal(adjustment,f.Sessions.Single().Snapshot.Get<AdjustmentSnapshot>());
        Check.Equal(4L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));Check.Equal(8L,adjustment.TotalApplied);Check.Equal(2L,adjustment.Operations);
        Check.Equal(0L,first.Get<CounterSnapshot>()!.Value);Check.Equal<AdjustmentSnapshot?>(null,first.Get<AdjustmentSnapshot>());
        Check.Equal(10L,before.Get<CounterSnapshot>()!.Value);Check.Equal(10L,before.Get<AdjustmentSnapshot>()!.TotalApplied);
        await Check.Eventually(()=>f.Sink.Count("TestAdjustmentCommitted")==2 && f.Sink.Count("Sent")==12);
        Check.True(f.Sink.Traces.Where(t=>t.Outcome=="TestAdjustmentCommitted").All(t=>t.Direction==PacketDirection.ClientToServer.ToString() && t.Raw.Length==37));
        Check.True(f.Sink.Traces.Where(t=>t.Outcome=="Sent" && t.Opcode==0xFF04).All(t=>t.Raw.Length==61));
    }
    private static async Task Failure(bool commit)
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);await CounterTests.Exchange(client,new(7,0,0,0,0));
        await Exchange(client,Add(1,0,5));var before=f.Sessions.Single().Snapshot;
        if(commit)Sql(f.Database,"""
            CREATE TABLE fault_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE fault_child(id INTEGER REFERENCES fault_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER fail_shared AFTER UPDATE ON test_adjustment_state BEGIN INSERT INTO fault_child VALUES(999); END;
            """);
        else Sql(f.Database,"CREATE TRIGGER fail_shared BEFORE UPDATE ON test_adjustment_state BEGIN SELECT RAISE(ABORT,'second module failed'); END;");
        Reply(await Exchange(client,Add(2,1,7)),CounterStatus.PersistenceFailure,5,1,5,1);
        Check.Equal(before.Get<CounterSnapshot>(),f.Sessions.Single().Snapshot.Get<CounterSnapshot>());
        Check.Equal(before.Get<AdjustmentSnapshot>(),f.Sessions.Single().Snapshot.Get<AdjustmentSnapshot>());
        Check.Equal(before.Get<CounterSnapshot>(),await f.Store.ReadCounterAsync(7,default));
        Check.Equal(before.Get<AdjustmentSnapshot>(),await f.Store.ReadAdjustmentAsync(7,default));
        Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
        if(commit)Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM fault_child"));
        Check.True(f.Sink.Traces.Any(t=>t.Outcome=="TestAdjustmentPersistenceFailure" && t.Detail!.Contains("phase="+(commit?"Commit":"Prepare"),StringComparison.Ordinal)));
        Sql(f.Database,"DROP TRIGGER fail_shared;");Reply(await Exchange(client,Add(2,1,7)),CounterStatus.Committed,12,2,12,2);
    }
    private static async Task AtomicPublication()
    {
        await using var f=await Fixture.Create();using var client=await Client(f.Server.GamePort);await CounterTests.Exchange(client,new(7,0,0,0,0));
        await Exchange(client,Add(1,0));var session=f.Sessions.Single();var retained=session.Snapshot;
        using var stop=new CancellationTokenSource();long reads=0;
        var observer=Task.Run(async()=>
        {
            while(!stop.IsCancellationRequested)
            {
                var snapshot=session.Snapshot;var counter=snapshot.Get<CounterSnapshot>()!;var adjustment=snapshot.Get<AdjustmentSnapshot>()!;
                if(counter.Revision!=adjustment.LastCounterRevision || counter.Value!=adjustment.LastCounterValue
                    || counter.Revision!=adjustment.Operations || counter.Value!=adjustment.TotalApplied)
                    throw new InvalidOperationException("Reader saw a partially published transaction");
                Interlocked.Increment(ref reads);await Task.Yield();
            }
        });
        try
        {
            var requests=Enumerable.Range(2,60).Select(i=>session.SubmitAsync(new AdjustmentCommand(7,(ulong)i,(ulong)i-1,1))).ToArray();
            await Task.WhenAll(requests);Check.True(reads>0);Check.Equal(61L,session.Snapshot.Get<CounterSnapshot>()!.Value);
            Check.Equal(61L,session.Snapshot.Get<AdjustmentSnapshot>()!.Operations);
            Check.Equal(1L,retained.Get<CounterSnapshot>()!.Value);Check.Equal(1L,retained.Get<AdjustmentSnapshot>()!.Operations);
            Check.Equal(session.Snapshot.Get<CounterSnapshot>(),await f.Store.ReadCounterAsync(7,default));
            Check.Equal(session.Snapshot.Get<AdjustmentSnapshot>(),await f.Store.ReadAdjustmentAsync(7,default));
        }
        finally {stop.Cancel();await observer;}
    }
    private static async Task SendFailure()
    {
        var sink=new SendGate();await using var f=await Fixture.Create(sink);var client=await Client(f.Server.GamePort);
        await CounterTests.Exchange(client,new(7,0,0,0,0));await CounterTests.Write(client,Frame(Add(1,0,6)));await sink.Entered.Task;
        try
        {
            Check.Equal(6L,(await f.Store.ReadCounterAsync(7,default))!.Value);Check.Equal(6L,(await f.Store.ReadAdjustmentAsync(7,default)).TotalApplied);
            client.LingerState=new(true,0);client.Dispose();await Check.Eventually(()=>!f.Sessions.First().Snapshot.Active);
        }
        finally {sink.Release.TrySetResult();client.Dispose();}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);Check.Equal(1,f.Sink.Count("SendFailed"));
        using var replacement=await Client(f.Server.GamePort);Check.Equal(6L,(await CounterTests.Exchange(replacement,new(7,0,0,0,0))).Value);
        Reply(await Exchange(replacement,Add(1,0,6)),CounterStatus.Duplicate,6,1,6,1);
        Reply(await Exchange(replacement,Add(2,1,4)),CounterStatus.Committed,10,2,10,2);
        Check.Equal(2L,Scalar(f.Database,"SELECT count(*) FROM test_counter_commits"));
    }
    private static async Task OwnerFence()
    {
        await using var f=await Fixture.Create();using var old=await Client(f.Server.GamePort);await CounterTests.Exchange(old,new(7,0,0,0,0));await Exchange(old,Add(1,0,4));
        using var replacement=await Client(f.Server.GamePort);await CounterTests.Exchange(replacement,new(7,0,0,0,0));
        Reply(await Exchange(replacement,Add(2,1,6)),CounterStatus.Committed,10,2,10,2);
        Reply(await Exchange(old,Add(2,1,99)),CounterStatus.LeaseLost,4,1,4,1);
        Check.Equal(f.Sessions.Last().Snapshot.Get<CounterSnapshot>(),await f.Store.ReadCounterAsync(7,default));
        Check.Equal(f.Sessions.Last().Snapshot.Get<AdjustmentSnapshot>(),await f.Store.ReadAdjustmentAsync(7,default));
    }
    private static async Task<Socket> Client(int port)
    {var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,port);return socket;}
    private static void Sql(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var c=db.CreateCommand();c.CommandText=text;c.ExecuteNonQuery();}
    private static long Scalar(string path,string text)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();using var c=db.CreateCommand();c.CommandText=text;return (long)c.ExecuteScalar()!;}
    private sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}
        public required string Database {get;init;}
        public required TcpServer Server {get;init;}
        public required MemorySink Sink {get;init;}
        public ConcurrentQueue<GameSession> Sessions {get;}=new();
        public static async Task<Fixture> Create(SendGate? gate=null)
        {
            string db=Path.Combine(Program.Work,"shared-"+Guid.NewGuid().ToString("N")+".db");var store=new SqliteStateStore(db);
            await store.InitializeCounterAsync(default);await store.InitializeAdjustmentAsync(default);var sink=gate?.Memory ?? new MemorySink();Fixture? fixture=null;
            var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1},
                RouteRegistry.Foundation(CounterModule.Routes(true).Concat(AdjustmentModule.Routes(true))),gate as IDiagnosticSink ?? sink,NullLogger.Instance,
                ()=>{var session=new GameSession(1,new AdjustmentExecutor(store,store));fixture!.Sessions.Enqueue(session);return session;});
            fixture=new(){Store=store,Database=db,Server=server,Sink=sink};await server.StartAsync();return fixture;
        }
        public ValueTask DisposeAsync()=>Server.DisposeAsync();
    }
    private sealed class SendGate : IDiagnosticSink
    {
        private int _once;
        public MemorySink Memory {get;}=new();
        public TaskCompletionSource Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask RecordAsync(FrameTrace trace,CancellationToken token)
        {
            await Memory.RecordAsync(trace,token);
            if(trace.Outcome=="Sending" && trace.Raw.Length==61 && Interlocked.Exchange(ref _once,1)==0)
            {Entered.TrySetResult();await Release.Task;}
        }
    }
}
