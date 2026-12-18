using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace Dnf100.ClientNetwork;

public sealed class TcpGameForwarder : IAsyncDisposable
{
    public sealed class LauncherCredential(byte[] certificateHash,byte[] secret)
    {
        internal byte[] CertificateHash {get;}=certificateHash;
        internal byte[] Secret {get;}=secret;
    }
    public sealed record Route(IPAddress LocalAddress,int LocalPort,IPAddress ServerAddress,int ServerPort,bool NativeChannel,bool TraceNativeHeaders=false,LauncherCredential? Credential=null);
    private readonly Route[] routes;
    private readonly UdpLoopbackBridge udp;
    private readonly Action<object> log;
    private readonly Func<UdpLoopbackBridge>? connectionUdpFactory;
    private readonly bool traceSelector;
    private readonly List<(Route Route,TcpListener Listener)> listeners=[];
    private readonly List<Task> accepts=[];
    private readonly ConcurrentDictionary<Guid,(TcpClient Client,TcpClient Server)> connections=[];
    private readonly ConcurrentBag<Task> sessions=[];
    private readonly CancellationTokenSource stop=new();
    private int closed;
    public TcpGameForwarder(UdpLoopbackBridge udp,IEnumerable<Route> routes,Action<object> log):this(udp,routes,log,null){}
    public TcpGameForwarder(UdpLoopbackBridge udp,IEnumerable<Route> routes,Action<object> log,Func<UdpLoopbackBridge>? connectionUdpFactory,bool traceSelector=false)
    {
        this.udp=udp;this.routes=routes.ToArray();this.log=log;this.connectionUdpFactory=connectionUdpFactory;this.traceSelector=traceSelector;
        if(this.routes.Length is <1 or >32||this.routes.Any(r=>!IPAddress.IsLoopback(r.LocalAddress)||r.LocalAddress.AddressFamily!=AddressFamily.InterNetwork||r.LocalPort is <0 or >65535||r.ServerAddress.AddressFamily!=AddressFamily.InterNetwork||r.ServerAddress.Equals(IPAddress.Any)||r.ServerPort is <1 or >65535))throw new ArgumentException("Invalid concrete IPv4 loopback route");
        if(this.routes.Any(r=>r.Credential is not null&&!r.NativeChannel))throw new ArgumentException("Launcher credentials require a native game channel");
    }
    public IReadOnlyList<(int ServerPort,IPEndPoint Local)> Endpoints=>listeners.Select(r=>(r.Route.ServerPort,(IPEndPoint)r.Listener.LocalEndpoint)).ToArray();
    public void Start()
    {
        if(listeners.Count!=0||Volatile.Read(ref closed)!=0)throw new InvalidOperationException("TCP bridge already started or closed");
        try{foreach(var route in routes){var listener=new TcpListener(route.LocalAddress,route.LocalPort);listener.Start();listeners.Add((route,listener));}foreach(var item in listeners)accepts.Add(Accept(item.Route,item.Listener));}
        catch{foreach(var item in listeners)item.Listener.Stop();throw;}
    }
    private async Task Accept(Route route,TcpListener listener)
    {
        try{while(!stop.IsCancellationRequested){var client=await listener.AcceptTcpClientAsync(stop.Token);client.NoDelay=true;var server=new TcpClient{NoDelay=true};var id=Guid.NewGuid();connections[id]=(client,server);sessions.Add(Session(id,route,client,server));}}
        catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or SocketException){}
    }
    private async Task Session(Guid id,Route route,TcpClient client,TcpClient server)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        UdpLoopbackBridge? connectionUdp=null;
        long uploadBytes=0,downloadBytes=0;
        var selectorUpload=traceSelector&&route.ServerPort==7001?new SelectorHeaders(id,"upload",log):null;
        var selectorDownload=traceSelector&&route.ServerPort==7001?new SelectorHeaders(id,"download",log):null;
        var nativeUpload=route.TraceNativeHeaders&&route.NativeChannel?new NativeHeaders(id,route.ServerPort,"upload",log):null;
        var nativeDownload=route.TraceNativeHeaders&&route.NativeChannel?new NativeHeaders(id,route.ServerPort,"download",log):null;
        try{
            using var dial=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);dial.CancelAfter(TimeSpan.FromSeconds(10));await server.ConnectAsync(route.ServerAddress,route.ServerPort,dial.Token);
            var c=client.GetStream();var raw=server.GetStream();
            using var secure=route.Credential is null?null:new SslStream(raw,leaveInnerStreamOpen:true);
            if(secure is not null)
                await LauncherChannelTls.Connect(secure,route.ServerAddress.ToString(),route.Credential!.CertificateHash,route.Credential.Secret,dial.Token,registerRelay:true);
            Stream s=secure is null?raw:secure;
            if(route.NativeChannel)connectionUdp=connectionUdpFactory?.Invoke();
            var upload=CopyClient();var download=CopyServer();await Task.WhenAll(upload,download);
            async Task CopyClient(){try{await CountedCopy(c,s,true);if(secure is not null)await secure.ShutdownAsync().WaitAsync(lifetime.Token);try{server.Client?.Shutdown(SocketShutdown.Send);}catch(SocketException){}}catch{lifetime.Cancel();throw;}}
            async Task CopyServer(){try{if(route.NativeChannel)await RewriteServer(s,c,connectionUdp??udp,lifetime.Token,nativeDownload,secure?.NegotiatedApplicationProtocol==LauncherChannelTls.RelayRegistrationProtocol);else await CountedCopy(s,c,false);try{client.Client?.Shutdown(SocketShutdown.Send);}catch(SocketException){}}catch{lifetime.Cancel();throw;}}
            async Task CountedCopy(Stream source,Stream target,bool uploading){var buffer=new byte[65536];while(true){int read=await source.ReadAsync(buffer,lifetime.Token);if(read==0)return;(uploading?selectorUpload:selectorDownload)?.Observe(buffer.AsSpan(0,read));if(uploading)nativeUpload?.Observe(buffer.AsSpan(0,read));await target.WriteAsync(buffer.AsMemory(0,read),lifetime.Token);if(uploading)Interlocked.Add(ref uploadBytes,read);else Interlocked.Add(ref downloadBytes,read);}}
        }catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or InvalidDataException or AuthenticationException){if(!stop.IsCancellationRequested)log(new{kind="network-connection-ended",port=route.ServerPort,error=e.GetType().Name});}
        catch(ObjectDisposedException)when(stop.IsCancellationRequested){}
        finally{client.Dispose();server.Dispose();connections.TryRemove(id,out _);if(!route.NativeChannel)log(new{kind="network-opaque-connection-closed",port=route.ServerPort,uploadBytes,downloadBytes});if(connectionUdp is not null){await connectionUdp.DisposeAsync();log(new{kind="network-native-udp-session-stopped",statistics=connectionUdp.Statistics});}}
    }
    // Diagnostic metadata only: never retain or emit selector payloads or keys.
    private sealed class SelectorHeaders(Guid connection,string direction,Action<object> emit)
    {
        private readonly byte[] header=new byte[11];
        private int have,skip,count;
        public void Observe(ReadOnlySpan<byte> bytes)
        {
            while(!bytes.IsEmpty&&count<64){
                if(skip>0){int n=Math.Min(skip,bytes.Length);skip-=n;bytes=bytes[n..];continue;}
                int take=Math.Min(11-have,bytes.Length);bytes[..take].CopyTo(header.AsSpan(have));have+=take;bytes=bytes[take..];if(have!=11)continue;
                uint length=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(2));
                emit(new{kind="network-selector-header",connection,direction,index=++count,classification=header[0],opcode=header[1],length});
                if(length is <11 or >4*1024*1024){count=64;return;}
                have=0;skip=(int)length-11;
            }
        }
    }
    // Bound the trace per direction. Bodies are skipped even when fragmented
    // or coalesced and no per-packet encryption material is inspected.
    private sealed class NativeHeaders(Guid connection,int port,string direction,Action<object> emit)
    {
        private const int HeaderSize=7,Limit=1024;
        private readonly byte[] header=new byte[HeaderSize];
        private int have,index;
        private uint remaining;

        public void Observe(ReadOnlySpan<byte> bytes)
        {
            while(!bytes.IsEmpty&&index<Limit)
            {
                if(remaining>0)
                {
                    int discard=(int)Math.Min(remaining,(uint)bytes.Length);
                    bytes=bytes[discard..];
                    remaining-=(uint)discard;
                    continue;
                }
                int take=Math.Min(HeaderSize-have,bytes.Length);
                bytes[..take].CopyTo(header.AsSpan(have));
                bytes=bytes[take..];
                have+=take;
                if(have!=HeaderSize)continue;
                if(!Record(header))return;
                remaining=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(3))-HeaderSize;
                have=0;
            }
        }

        public bool Record(ReadOnlySpan<byte> prefix)
        {
            if(index>=Limit)return false;
            uint length=BinaryPrimitives.ReadUInt32LittleEndian(prefix[3..]);
            if(length is <HeaderSize or >16*1024*1024){index=Limit;return false;}
            ushort opcode=BinaryPrimitives.ReadUInt16LittleEndian(prefix[1..]);
            emit(new{kind="network-native-header",connection,port,direction,index=++index,classification=prefix[0],opcode,length,utc=DateTimeOffset.UtcNow});
            return true;
        }
    }

    private async Task RewriteServer(Stream source,Stream target,UdpLoopbackBridge sessionUdp,CancellationToken token,NativeHeaders? trace=null,bool authenticated=false)
    {
        var prefix=new byte[7];await source.ReadExactlyAsync(prefix,token);uint helloLength=BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(3));
        if(helloLength is <16 or >4*1024*1024){await target.WriteAsync(prefix,token);await source.CopyToAsync(target,65536,token);return;}
        var hello=new byte[(int)helloLength];prefix.CopyTo(hello,0);await source.ReadExactlyAsync(hello.AsMemory(7),token);
        trace?.Record(prefix);
        ClientFrameRewriter rewrite;
        try{rewrite=new ClientFrameRewriter(hello,sessionUdp,authenticated);}catch(InvalidDataException){log(new{kind="network-native-hello-unrecognised"});await target.WriteAsync(hello,token);await source.CopyToAsync(target,65536,token);return;}
        using(rewrite){
            await target.WriteAsync(rewrite.Hello,token);log(new{kind="network-local-udp-probes-ready"});var scratch=new byte[65536];
            while(true){int first=await source.ReadAsync(prefix.AsMemory(0,1),token);if(first==0)return;await source.ReadExactlyAsync(prefix.AsMemory(1,6),token);uint length=BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(3));if(length<7)throw new InvalidDataException("Native frame length differs");ushort opcode=BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(1));
                trace?.Record(prefix);
                if(prefix[0]==0&&opcode==11&&length is >=16 and <=4096){var frame=new byte[(int)length];prefix.CopyTo(frame,0);await source.ReadExactlyAsync(frame.AsMemory(7),token);var mapped=rewrite.Server(frame);await target.WriteAsync(mapped,token);if(!ReferenceEquals(mapped,frame))log(new{kind="network-local-peer-udp-ready"});}
                else{await target.WriteAsync(prefix,token);uint remaining=length-7;while(remaining>0){int n=(int)Math.Min(remaining,(uint)scratch.Length);await source.ReadExactlyAsync(scratch.AsMemory(0,n),token);await target.WriteAsync(scratch.AsMemory(0,n),token);remaining-=(uint)n;}}
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref closed,1)!=0)return;stop.Cancel();foreach(var item in listeners)item.Listener.Stop();foreach(var pair in connections.Values){pair.Client.Dispose();pair.Server.Dispose();}await Task.WhenAll(accepts);foreach(var pair in connections.Values){pair.Client.Dispose();pair.Server.Dispose();}await Task.WhenAll(sessions);stop.Dispose();
    }
}
