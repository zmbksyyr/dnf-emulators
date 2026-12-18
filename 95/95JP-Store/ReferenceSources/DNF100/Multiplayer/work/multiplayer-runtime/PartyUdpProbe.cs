using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Dnf100.Multiplayer;

// Native reachability probes reflect only the packet's real source endpoint.
// They do not register relay ownership or accept user-supplied destinations.
internal sealed class PartyUdpProbe : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly List<UdpClient> sockets=[];
    private readonly List<Task> workers=[];
    private readonly Action<object> log;
    internal int[] Ports=>sockets.Select(s=>((IPEndPoint)s.Client.LocalEndPoint!).Port).ToArray();
    private readonly UdpProbeObservations? observations;
    private readonly Func<IPAddress,bool>? authorizedSource;
    internal PartyUdpProbe(string bind,int first,int second,Action<object> log,UdpProbeObservations? observations=null,
        Func<IPAddress,bool>? authorizedSource=null)
    {
        this.log=log;this.observations=observations;this.authorizedSource=authorizedSource;var address=IPAddress.Parse(bind);
        if(address.AddressFamily!=AddressFamily.InterNetwork||address.Equals(IPAddress.Any))throw new ArgumentException("Concrete IPv4 probe bind required");
        try{
            foreach(int port in new[]{first,second}){
                var socket=new UdpClient(new IPEndPoint(address,port));sockets.Add(socket);
                // Suppress Windows ICMP connection-reset errors for unconnected UDP.
                if(OperatingSystem.IsWindows())socket.Client.IOControl(unchecked((IOControlCode)0x9800000C),new byte[4],null);
            }
            foreach(var socket in sockets)workers.Add(Run(socket));
        }catch{Dispose();throw;}
    }
    private async Task Run(UdpClient socket)
    {
        int port=((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        long window=Environment.TickCount64;int count=0;var reported=new HashSet<IPAddress>();
        while(!stop.IsCancellationRequested){
            try{
                var packet=await socket.ReceiveAsync(stop.Token);
                long now=Environment.TickCount64;if(now-window>=1000){window=now;count=0;}
                // Bound reflection and logs; malformed or heartbeat packets are silent.
                if(packet.Buffer.Length!=1||++count>2000)continue;
                if(authorizedSource is not null&&!authorizedSource(packet.RemoteEndPoint.Address))continue;
                if(packet.Buffer[0]==0){observations?.Observe(packet.RemoteEndPoint,true);continue;}
                observations?.Observe(packet.RemoteEndPoint);
                var reply=Response(packet.RemoteEndPoint);await socket.SendAsync(reply,packet.RemoteEndPoint,stop.Token);
                if(reported.Count<1024&&reported.Add(packet.RemoteEndPoint.Address))log(new{kind="party-udp-probe-answered",port,remoteAddress=packet.RemoteEndPoint.Address.ToString(),remotePort=packet.RemoteEndPoint.Port,requestType=packet.Buffer[0],utc=DateTimeOffset.UtcNow});
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){break;}
            catch(ObjectDisposedException)when(stop.IsCancellationRequested){break;}
            catch(SocketException e){if(stop.IsCancellationRequested)break;log(new{kind="party-udp-probe-socket-error",port,error=e.SocketErrorCode.ToString()});try{await Task.Delay(100,stop.Token);}catch(OperationCanceledException){break;}}
        }
    }
    internal static byte[] Response(IPEndPoint endpoint)
    {
        var ip=endpoint.Address.GetAddressBytes();if(ip.Length!=4||endpoint.Port<1)throw new ArgumentException("IPv4 source required");
        var reply=new byte[]{2,ip[3],ip[2],ip[1],ip[0],0,0};BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(5),checked((ushort)endpoint.Port));return reply;
    }
    public void Dispose(){stop.Cancel();foreach(var socket in sockets)socket.Dispose();Task.WhenAll(workers).GetAwaiter().GetResult();stop.Dispose();}
}
