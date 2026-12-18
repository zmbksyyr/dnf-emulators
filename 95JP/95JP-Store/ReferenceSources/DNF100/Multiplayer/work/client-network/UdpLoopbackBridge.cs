using System.Net;
using System.Net.Sockets;
using Dnf100.Multiplayer;

namespace Dnf100.ClientNetwork;

// The game sees loopback peers because its TCP connections are forwarded
// locally. One routable outbound socket gives every NAT probe and reliable
// peer leg the same actual public endpoint. Payloads remain opaque.
public sealed class UdpLoopbackBridge : IAsyncDisposable
{
    private sealed class Mapping(int remotePort,UdpClient socket,bool isProbe)
    {
        internal readonly int RemotePort=remotePort;
        internal readonly UdpClient Socket=socket;
        internal readonly bool IsProbe=isProbe;
        internal IPEndPoint? Game;
        internal IPEndPoint? PendingProbeGame;
        internal long ProbeRequestAt;
        internal long? PrimedAt;
        internal IPEndPoint Local=>(IPEndPoint)Socket.Client.LocalEndPoint!;
    }
    private readonly object gate=new();
    private readonly IPAddress server,loopback;
    private readonly UdpClient external;
    private readonly Dictionary<int,Mapping> maps=[];
    private readonly HashSet<int>? allowed;
    private readonly CancellationTokenSource stop=new();
    private readonly List<Task> workers=[];
    private long outbound,inbound,rejected;
    private IPEndPoint? probedGame;
    private long probedAt;
    private const long ProbeLifetimeMs=120_000;
    private bool closed;
    internal IPAddress ServerAddress=>server;
    internal bool Allows(int port)=>port is >=1 and <=65535&&(allowed is null||allowed.Contains(port));
    public UdpLoopbackBridge(IPAddress server,IPAddress? local=null,IEnumerable<int>? allowedRemotePorts=null)
    {
        if(server.AddressFamily!=AddressFamily.InterNetwork||server.Equals(IPAddress.Any))throw new ArgumentException("Concrete IPv4 remote required");
        this.server=server;loopback=local??IPAddress.Parse("127.0.0.2");if(!IPAddress.IsLoopback(loopback)||loopback.AddressFamily!=AddressFamily.InterNetwork)throw new ArgumentException("Local UDP bridge must use IPv4 loopback");
        allowed=allowedRemotePorts?.ToHashSet();external=new UdpClient(new IPEndPoint(IPAddress.Any,0));external.Client.ReceiveBufferSize=1024*1024;workers.Add(ReceiveExternal());
    }
    public IPEndPoint Map(int remotePort)=>Map(remotePort,false,false,null);
    internal IPEndPoint MapProbe(int remotePort)=>Map(remotePort,true,false,null);
    internal IPEndPoint MapRelay(int remotePort,byte[]? registrationKey=null)=>Map(remotePort,false,true,registrationKey);
    private IPEndPoint Map(int remotePort,bool isProbe,bool prime,byte[]? registrationKey)
    {
        if(!Allows(remotePort))throw new InvalidDataException("UDP destination is outside the configured game/probe pool");
        lock(gate){
            ObjectDisposedException.ThrowIf(closed,this);
            if(!maps.TryGetValue(remotePort,out var item)){
                if(maps.Count>=504)throw new IOException("Local UDP mapping pool exhausted");
                var socket=new UdpClient(new IPEndPoint(loopback,0));socket.Client.ReceiveBufferSize=131072;
                item=new Mapping(remotePort,socket,isProbe);maps.Add(remotePort,item);workers.Add(ReceiveGame(item));
            }
            // On a negotiated route, register the mapping actually assigned to
            // this destination. NATs can use different ports for probe and relay.
            long now=Environment.TickCount64;
            if(prime&&!item.IsProbe&&(item.PrimedAt is null||now-item.PrimedAt>=1_000)){
                item.PrimedAt=now;
                var registration=registrationKey is null?Array.Empty<byte>():PartyUdpRegistration.Create(registrationKey,remotePort);
                workers.RemoveAll(t=>t.IsCompleted);
                workers.Add(PrimeRelay(item,registration));
            }
            return item.Local;
        }
    }
    private async Task PrimeRelay(Mapping item,byte[] registration)
    {
        try{
            var endpoint=new IPEndPoint(server,item.RemotePort);
            int attempts=registration.Length==0?1:3;
            for(int n=0;n<attempts;n++){
                if(n>0)await Task.Delay(120*n,stop.Token);
                await external.SendAsync(registration,endpoint,stop.Token);
                Interlocked.Increment(ref primed);
            }
        }
        catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or SocketException){}
    }
    private async Task ReceiveGame(Mapping item)
    {
        try{while(!stop.IsCancellationRequested){var packet=await item.Socket.ReceiveAsync(stop.Token);if(!IPAddress.IsLoopback(packet.RemoteEndPoint.Address)||packet.Buffer.Length>65507){Interlocked.Increment(ref rejected);continue;}
            lock(gate){
                if(closed)return;
                item.Game=packet.RemoteEndPoint;
                if(item.IsProbe&&packet.Buffer.Length==1){
                    long now=Environment.TickCount64;
                    if(packet.Buffer[0]!=0){item.PendingProbeGame=packet.RemoteEndPoint;item.ProbeRequestAt=now;}
                    else if(packet.RemoteEndPoint.Equals(probedGame)&&now-probedAt<ProbeLifetimeMs)probedAt=now;
                }
            }
            try{await external.SendAsync(packet.Buffer,new IPEndPoint(server,item.RemotePort),stop.Token);Interlocked.Increment(ref outbound);}catch(SocketException)when(!stop.IsCancellationRequested){Interlocked.Increment(ref rejected);}
        }}catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or SocketException){}
    }
    private async Task ReceiveExternal()
    {
        try{while(!stop.IsCancellationRequested){UdpReceiveResult packet;try{packet=await external.ReceiveAsync(stop.Token);}catch(SocketException)when(!stop.IsCancellationRequested){Interlocked.Increment(ref rejected);continue;}Mapping? target;IPEndPoint? game;
            lock(gate){
                target=packet.RemoteEndPoint.Address.Equals(server)?maps.GetValueOrDefault(packet.RemoteEndPoint.Port):null;
                game=target?.Game;
                long now=Environment.TickCount64;
                if(target is {IsProbe:true,PendingProbeGame:{} probeGame}&&now-target.ProbeRequestAt<=5_000
                    &&packet.Buffer is [2,_,_,_,_,var low,var high]&&(low|high)!=0){
                    game=probedGame=probeGame;probedAt=now;target.PendingProbeGame=null;
                }
                // The first reliable datagram can arrive before the game has
                // sent on this leg. Until it does, use its verified probe socket.
                if(target is {IsProbe:false}&&game is null&&now-probedAt<ProbeLifetimeMs)game=probedGame;
            }
            if(target is null||game is null){Interlocked.Increment(ref rejected);continue;}
            try{await target.Socket.SendAsync(packet.Buffer,game,stop.Token);Interlocked.Increment(ref inbound);}catch(SocketException){Interlocked.Increment(ref rejected);}
        }}catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or SocketException){}
    }
    private long primed;
    public object Statistics=>new{udpSent=Interlocked.Read(ref outbound),udpReceived=Interlocked.Read(ref inbound),udpRejected=Interlocked.Read(ref rejected),udpPathsOpened=Interlocked.Read(ref primed)};
    public async ValueTask DisposeAsync(){Task[] pending;lock(gate){if(closed)return;closed=true;stop.Cancel();foreach(var item in maps.Values)item.Socket.Dispose();external.Dispose();pending=workers.ToArray();}await Task.WhenAll(pending);stop.Dispose();}
}
