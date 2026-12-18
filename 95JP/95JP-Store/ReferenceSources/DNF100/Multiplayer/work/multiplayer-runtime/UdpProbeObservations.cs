using System.Net;
using System.Net.Sockets;

namespace Dnf100.Multiplayer;

// A reported client port is usable only when this server recently observed
// that exact IPv4/port on its native probe socket. No client-supplied IP is used.
internal sealed class UdpProbeObservations(Func<long>? clock=null)
{
    private readonly Func<long> now=clock??(()=>Environment.TickCount64);
    private readonly object gate=new();
    private readonly Dictionary<IPEndPoint,long> seen=[];
    private long nextPrune;
    internal const long LifetimeMilliseconds=120000;
    internal bool Observe(IPEndPoint endpoint,bool heartbeat=false)
    {
        if(endpoint.Address.AddressFamily!=AddressFamily.InterNetwork||endpoint.Address.Equals(IPAddress.Any)||endpoint.Port<1)return false;
        lock(gate){
            long time=now();bool existing=seen.TryGetValue(endpoint,out long previous)&&time-previous<=LifetimeMilliseconds;
            if(heartbeat&&!existing){seen.Remove(endpoint);return false;}
            if(!existing&&seen.Count>=8192){if(time>=nextPrune){nextPrune=time+1000;foreach(var old in seen.Where(r=>time-r.Value>LifetimeMilliseconds).Select(r=>r.Key).ToArray())seen.Remove(old);}if(seen.Count>=8192)return false;}
            seen[new IPEndPoint(endpoint.Address,endpoint.Port)]=time;return true;
        }
    }
    internal bool TryGet(IPAddress tcpAddress,ushort port,out IPEndPoint endpoint)
    {
        endpoint=new(tcpAddress,port);
        lock(gate){if(!seen.TryGetValue(endpoint,out long time))return false;if(now()-time<=LifetimeMilliseconds)return true;seen.Remove(endpoint);return false;}
    }
}
