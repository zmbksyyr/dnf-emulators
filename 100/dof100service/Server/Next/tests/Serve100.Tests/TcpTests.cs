using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TcpTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Real TCP split/coalesced requests and no fake gameplay ACK",Replay);
        yield return ("Real TCP bounded send path using independent synthetic reply",Send);
        yield return ("Real TCP wrong CRC and incomplete EOF rejection",Rejected);
        yield return ("Real TCP disconnect cancels blocked command and late mutation",Disconnect);
        yield return ("Real TCP normal stop joins tasks and releases both ports",Stop);
        yield return ("Startup bind failure releases earlier listener",BindFailure);
        yield return ("Concurrent peer close and server stop release all tracked tasks",ConcurrentClose);
        yield return ("Received frame batch preserved while dispatch queue is backpressured",BatchClose);
    }
    private static ServerOptions Options()=>new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=1,SendQueueCapacity=1,SessionQueueCapacity=1};
    private static TcpServer Server(MemorySink sink,RouteRegistry? routes=null,Func<GameSession>? factory=null)=>
        new(Options(),routes??RouteRegistry.Foundation(),sink,NullLogger.Instance,factory);
    private static async Task<Socket> Client(int port)
    {var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await client.ConnectAsync(IPAddress.Loopback,port);return client;}
    private static async Task Write(Socket client,byte[] bytes)
    {int n=0;while(n<bytes.Length)n+=await client.SendAsync(bytes.AsMemory(n),SocketFlags.None);}
    private static async Task NoReply(Socket client)
    {using var timeout=new CancellationTokenSource(150);await Check.ThrowsAsync<OperationCanceledException>(async()=>await client.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
    private static async Task Replay()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();using var client=await Client(server.GamePort);
        byte[] one=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"),two=ProtocolTests.Sample("retry_pcap0692_C2S_op19.bin");
        foreach(byte b in one)await Write(client,[b]);await Write(client,two.Concat(one).ToArray());
        await Check.Eventually(()=>sink.Count("PENDING")==3);Check.Equal(3,sink.Count("Received"));
        Check.True(sink.Traces.Where(t=>t.Outcome=="Received").All(t=>t.Raw.Length is 15 or 41));await NoReply(client);
        using var channel=await Client(server.ChannelPort);await Write(channel,PacketCodec.EncodeChannel(PacketDirection.ClientToServer,9,[]));
        await Check.Eventually(()=>sink.Count("PENDING")==4);await NoReply(channel);
        byte[] unknown=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,65500,0,[]);await Write(client,unknown);
        await Check.Eventually(()=>sink.Count("UnsupportedOpcode")==1);await NoReply(client);
    }
    private static async Task Send()
    {
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,37);var sink=new MemorySink();
        await using var server=Server(sink,new RouteRegistry([new(key,new SyntheticReplyHandler())]));await server.StartAsync();using var client=await Client(server.GamePort);
        await Write(client,ProtocolTests.Sample("retry_pcap0854_C2S_op37.bin"));byte[] actual=new byte[17];int read=0;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(read<actual.Length){int n=await client.ReceiveAsync(actual.AsMemory(read),SocketFlags.None,timeout.Token);Check.True(n>0);read+=n;}
        Check.Bytes(ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin"),actual);await Check.Eventually(()=>sink.Count("Sent")==1);
    }
    private static async Task Rejected()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();
        using(var client=await Client(server.GamePort)){byte[] bad=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");bad[^1]^=1;await Write(client,bad);await Check.Eventually(()=>sink.Count("RejectedProtocol")==1);}
        using(var client=await Client(server.GamePort)){await Write(client,[1,4,0,15,0,0,0]);await Check.Eventually(()=>server.ActiveConnections==1);client.Shutdown(SocketShutdown.Send);}
        await Check.Eventually(()=>server.ActiveConnections==0);
        Check.True(sink.Traces.Any(t=>t.Outcome is "RejectedFraming" or "IncompleteFrameOnClose"),"Incomplete EOF must be diagnosed");
    }
    private static async Task Disconnect()
    {
        var sink=new MemorySink();var executor=new GateExecutor(ignoreCancellation:true);GameSession? session=null;
        await using var server=Server(sink,factory:()=>session=new GameSession(1,executor));await server.StartAsync();var client=await Client(server.GamePort);
        await Write(client,ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin"));await executor.Entered.Task;
        client.Dispose();await Check.Eventually(()=>session!=null && !session.Snapshot.Active);
        executor.Release.TrySetResult();await Check.Eventually(()=>server.ActiveConnections==0);Check.Equal(0L,session!.Snapshot.ProcessedCommands);
        Check.Equal(1,executor.Calls);Check.True(sink.Count("CanceledDuringDispatch")==1);
    }
    private static async Task Stop()
    {
        var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();int channelPort=server.ChannelPort,gamePort=server.GamePort;
        using var c=await Client(channelPort);using var g=await Client(gamePort);await Check.Eventually(()=>server.ActiveConnections==2);
        await server.StopAsync();Check.Equal(0,server.ActiveConnections);Check.Equal(2L,server.ClosedConnections);
        using var a=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);a.Bind(new IPEndPoint(IPAddress.Loopback,channelPort));
        using var b=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);b.Bind(new IPEndPoint(IPAddress.Loopback,gamePort));Check.True(true);
    }
    private static async Task BindFailure()
    {
        using var occupied=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);occupied.Bind(new IPEndPoint(IPAddress.Loopback,0));occupied.Listen(1);
        var options=Options();options.GamePort=((IPEndPoint)occupied.LocalEndPoint!).Port;
        await using var server=new TcpServer(options,RouteRegistry.Foundation(),new MemorySink(),NullLogger.Instance);
        await Check.ThrowsAsync<SocketException>(()=>server.StartAsync());Check.Equal(0,server.ActiveConnections);
        using var check=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);check.Bind(new IPEndPoint(IPAddress.Loopback,server.ChannelPort));Check.True(true);
    }
    private sealed class SyntheticReplyHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await context.SendAsync(ProtocolTests.Sample("retry_pcap0856_S2C_op37.bin"),token);return new("TestOnlySyntheticReply");}
    }
    private static async Task ConcurrentClose()
    {
        for(int run=0;run<4;run++)
        {
            var sink=new MemorySink();await using var server=Server(sink);await server.StartAsync();
            Socket[] clients=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Client(server.GamePort)));
            await Check.Eventually(()=>server.ActiveConnections==8);
            await Task.WhenAll(clients.Select(c=>Task.Run(c.Dispose)).Append(server.StopAsync()));
            Check.Equal(0,server.ActiveConnections);Check.Equal(8L,server.ClosedConnections);
            Check.Equal(0,sink.Count("ConnectionFailure"));
        }
    }
    private static async Task BatchClose()
    {
        var sink=new MemorySink();var executor=new GateExecutor(ignoreCancellation:true);GameSession? session=null;
        await using var server=Server(sink,factory:()=>session=new GameSession(1,executor));await server.StartAsync();using var client=await Client(server.GamePort);
        byte[] raw=ProtocolTests.Sample("retry_pcap0152_C2S_op4.bin");await Write(client,raw);await executor.Entered.Task;
        await Write(client,Enumerable.Range(0,4).SelectMany(_=>raw).ToArray());
        try
        {
            await Check.Eventually(()=>sink.Count("Received")==5,"Entire recv batch must be diagnosed before queue waits");
            client.Shutdown(SocketShutdown.Both);await Check.Eventually(()=>session!=null && !session.Snapshot.Active);
        }
        finally {executor.Release.TrySetResult();}
        await Check.Eventually(()=>server.ActiveConnections==0);Check.Equal(0L,session!.Snapshot.ProcessedCommands);
        File.WriteAllLines(Path.Combine(Program.Work,"batch-close-traces.jsonl"),sink.Traces.Select(t=>System.Text.Json.JsonSerializer.Serialize(t)));
        Check.Equal(5,sink.Traces.Count(t=>t.Outcome.StartsWith("Canceled",StringComparison.Ordinal)));
        Check.Equal(0,sink.Count("ConnectionFailure"));
    }
}
internal sealed class MemorySink:IDiagnosticSink
{
    public ConcurrentQueue<FrameTrace> Traces {get;}=new();
    public ValueTask RecordAsync(FrameTrace trace,CancellationToken token){Traces.Enqueue(trace with {Raw=(byte[])trace.Raw.Clone()});return ValueTask.CompletedTask;}
    public int Count(string outcome)=>Traces.Count(t=>t.Outcome==outcome);
}
