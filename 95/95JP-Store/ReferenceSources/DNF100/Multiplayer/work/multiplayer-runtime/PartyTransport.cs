using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Buffers.Binary;

namespace Dnf100.Multiplayer;

// One socket for each directed member pair. A->B ingress is emitted from the
// B->A socket, preserving NoPack's expected peer endpoint. Membership and IP
// come from native-admitted TCP connections, never client-supplied addresses.
internal sealed class PartyTransport : IDisposable
{
    private const int PendingPacketLimit=8,PendingByteLimit=64*1024;
    private static readonly TimeSpan PendingLifetime=TimeSpan.FromSeconds(5);

    internal sealed record Member(Guid Session,ushort Actor,IPAddress Address,byte[]? RegistrationKey=null);
    private sealed class Leg(ushort room,Member owner,Member peer,UdpClient socket)
    {
        internal readonly ushort Room=room;
        internal readonly Member Owner=owner,Peer=peer;
        internal readonly UdpClient Socket=socket;
        internal int Port=>((IPEndPoint)Socket.Client.LocalEndPoint!).Port;
        internal IPEndPoint? Learned;
        internal readonly Queue<(byte[] Payload,long Received)> Pending=[];
        internal int PendingBytes;
        internal bool Draining;
        internal bool Closed,IngressLogged,ForwardLogged,WaitingLogged,RejectedLogged,LearnedFromTraffic,Registered;
        internal double Tokens=4000;
        internal long Refilled=Stopwatch.GetTimestamp();
        internal long Forwarded,Dropped,Rejected,SourcePortChanges;
    }
    private readonly IPAddress bind;
    internal readonly IPAddress Advertise;
    private readonly int portBase,portCount;
    private readonly Action<object> diagnostic;
    private readonly UdpProbeObservations? observations;
    private readonly object sync=new();
    private readonly Dictionary<(ushort Room,Guid Owner,Guid Peer),Leg> legs=[];
    private readonly HashSet<int> used=[];
    private readonly CancellationTokenSource stop=new();
    private readonly List<Task> workers=[];
    private int cursor;
    private bool closed;
    internal PartyTransport(string bindHost,string advertisedHost,int portBase,int portCount,Action<object> diagnostic,UdpProbeObservations? observations=null)
    {
        bind=IPAddress.Parse(bindHost);Advertise=IPAddress.Parse(advertisedHost);
        if(bind.AddressFamily!=AddressFamily.InterNetwork||Advertise.AddressFamily!=AddressFamily.InterNetwork||Advertise.Equals(IPAddress.Any)||portBase<1||portCount is <12 or >1024||portBase+portCount>65536)throw new ArgumentException("Invalid IPv4 party relay configuration");
        this.portBase=portBase;this.portCount=portCount;this.diagnostic=diagnostic;this.observations=observations;cursor=RandomNumberGenerator.GetInt32(portCount);
    }
    internal void Sync(ushort room,IReadOnlyList<Member> members)
    {
        if(room==0||members.Count is <2 or >4||members.Select(m=>m.Session).Distinct().Count()!=members.Count||members.Select(m=>m.Actor).Distinct().Count()!=members.Count||members.Any(m=>m.Actor is 0 or ushort.MaxValue||m.Address.AddressFamily!=AddressFamily.InterNetwork||m.Address.Equals(IPAddress.Any)))throw new ArgumentException("Invalid native party relay members");
        lock(sync){
            ObjectDisposedException.ThrowIf(closed,this);
            var wanted=members.SelectMany(a=>members.Where(b=>a!=b).Select(b=>(Key:(room,a.Session,b.Session),Owner:a,Peer:b))).ToArray();
            var created=new List<((ushort,Guid,Guid) Key,Leg Leg)>();
            try{
                foreach(var row in wanted){
                    if(legs.TryGetValue(row.Key,out var existing)&&existing.Owner==row.Owner&&existing.Peer==row.Peer)continue;
                    UdpClient? socket=null;
                    for(int n=0;n<portCount;n++){
                        int port=portBase+cursor;cursor=(cursor+1)%portCount;if(used.Contains(port))continue;
                        try{socket=new UdpClient(new IPEndPoint(bind,port));used.Add(port);break;}catch(SocketException){}
                    }
                    if(socket is null)throw new IOException("Party UDP relay port pool is exhausted");
                    created.Add((row.Key,new Leg(room,row.Owner,row.Peer,socket)));
                }
            }catch{foreach(var row in created){used.Remove(row.Leg.Port);row.Leg.Socket.Dispose();}throw;}
            foreach(var row in legs.Where(r=>r.Key.Room==room&&(!wanted.Any(w=>w.Key==r.Key)||created.Any(c=>c.Key==r.Key))).ToArray())Close(row.Key,row.Value);
            // A socket may already have queued input when its reader starts.
            foreach(var row in created)legs.Add(row.Key,row.Leg);
            foreach(var row in created)workers.Add(Read(row.Leg));
            // Completed read tasks need not be retained for the entire server lifetime.
            workers.RemoveAll(t=>t.IsCompleted);
        }
    }
    internal int Endpoint(ushort room,Guid owner,Guid peer){lock(sync)return legs.TryGetValue((room,owner,peer),out var leg)?leg.Port:0;}
    internal sealed record Traffic(ushort From,ushort To,long Forwarded,long Dropped,long Rejected);
    internal Traffic[] ReadTraffic(ushort room)
    {
        lock(sync)return legs.Values.Where(l=>l.Room==room)
            .Select(l=>new Traffic(l.Owner.Actor,l.Peer.Actor,l.Forwarded,l.Dropped,l.Rejected)).ToArray();
    }
    internal bool SeedFromProbe(ushort room,Guid owner,ushort reportedPort)
    {
        lock(sync){
            bool seeded=false;
            foreach(var leg in legs.Values.Where(l=>l.Room==room&&l.Owner.Session==owner&&!l.LearnedFromTraffic&&!l.Registered)){
                if(reportedPort==0||observations is null||!observations.TryGet(leg.Owner.Address,reportedPort,out var actual)){leg.Learned=null;continue;}
                if(!actual.Equals(leg.Learned)){leg.Learned=actual;diagnostic(new{kind="party-udp-probe-seeded",party=room,owner=leg.Owner.Actor,peer=leg.Peer.Actor});}
                DrainTo(leg);
                seeded=true;
            }
            return seeded;
        }
    }
    internal void Remove(ushort room){lock(sync)foreach(var row in legs.Where(r=>r.Key.Room==room).ToArray())Close(row.Key,row.Value);}
    private void Close((ushort Room,Guid Owner,Guid Peer) key,Leg leg)
    {
        int port=leg.Port;leg.Closed=true;legs.Remove(key);used.Remove(port);leg.Socket.Dispose();
        leg.Dropped+=leg.Pending.Count;leg.Pending.Clear();leg.PendingBytes=0;
        diagnostic(new{kind="party-udp-leg-closed",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor,leg.Forwarded,leg.Dropped,leg.Rejected,leg.SourcePortChanges});
    }

    private Leg? Reverse(Leg leg)=>legs.GetValueOrDefault((leg.Room,leg.Peer.Session,leg.Owner.Session));

    private IPEndPoint? Destination(Leg? leg)
    {
        if(leg?.Learned is not {} learned)return null;
        if(leg.Registered||leg.LearnedFromTraffic||
           observations?.TryGet(learned.Address,checked((ushort)learned.Port),out _)==true)return learned;
        leg.Learned=null;
        return null;
    }

    private static void ExpirePending(Leg leg,long now)
    {
        while(leg.Pending.TryPeek(out var head)&&Stopwatch.GetElapsedTime(head.Received,now)>=PendingLifetime){
            leg.Pending.Dequeue();
            leg.PendingBytes-=head.Payload.Length;
            leg.Dropped++;
        }
    }

    // All readiness changes and queue operations use sync. A single drainer
    // per direction keeps later datagrams from overtaking the buffered ones.
    private void DrainTo(Leg reverse)
    {
        if(Reverse(reverse) is not {Draining:false} leg||leg.Pending.Count==0)return;
        leg.Draining=true;
        workers.RemoveAll(task=>task.IsCompleted);
        workers.Add(Task.Run(()=>Drain(leg)));
    }

    private async Task Drain(Leg leg)
    {
        while(true){
            Leg? reverse;
            IPEndPoint? destination;
            byte[] payload;
            lock(sync){
                if(leg.Closed||closed)return;
                ExpirePending(leg,Stopwatch.GetTimestamp());
                reverse=Reverse(leg);
                destination=Destination(reverse);
                if(destination is null||leg.Pending.Count==0){leg.Draining=false;return;}
                payload=leg.Pending.Dequeue().Payload;
                leg.PendingBytes-=payload.Length;
            }
            await Forward(leg,reverse!,destination,payload);
        }
    }

    private async Task Forward(Leg leg,Leg reverse,IPEndPoint destination,byte[] payload)
    {
        try{
            await reverse.Socket.SendAsync(payload,destination,stop.Token);
            lock(sync){leg.Forwarded++;if(!leg.ForwardLogged){leg.ForwardLogged=true;diagnostic(new{kind="party-udp-forwarded",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor,bytes=payload.Length});}}
        }catch(Exception e)when(e is SocketException or ObjectDisposedException or OperationCanceledException){lock(sync)leg.Dropped++;}
    }

    private async Task Read(Leg leg)
    {
        while(!stop.IsCancellationRequested){
            UdpReceiveResult received;
            try{received=await leg.Socket.ReceiveAsync(stop.Token);}
            catch(OperationCanceledException){return;}
            catch(ObjectDisposedException){return;}
            catch(SocketException){lock(sync){if(leg.Closed)return;}try{await Task.Delay(50,stop.Token);}catch(OperationCanceledException){return;}continue;}
            Leg? reverse=null;IPEndPoint? destination=null;
            lock(sync){
                if(leg.Closed||closed)return;
                if(!received.RemoteEndPoint.Address.Equals(leg.Owner.Address)){leg.Rejected++;if(!leg.RejectedLogged){leg.RejectedLogged=true;diagnostic(new{kind="party-udp-source-rejected",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor});}continue;}
                long now=Stopwatch.GetTimestamp();leg.Tokens=Math.Min(4000,leg.Tokens+Stopwatch.GetElapsedTime(leg.Refilled,now).TotalSeconds*8000);leg.Refilled=now;
                if(leg.Tokens<1){leg.Dropped++;continue;}leg.Tokens--;
                if(received.Buffer.Length==0)continue;
                if(PartyUdpRegistration.IsControl(received.Buffer)){
                    if(!leg.Registered&&!leg.LearnedFromTraffic&&leg.Owner.RegistrationKey is {} key&&
                       PartyUdpRegistration.Matches(received.Buffer,key,leg.Port)){
                        leg.Learned=received.RemoteEndPoint;
                        leg.Registered=true;
                        diagnostic(new{kind="party-udp-path-registered",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor});
                        DrainTo(leg);
                    }
                    continue;
                }
                if(!leg.IngressLogged){leg.IngressLogged=true;diagnostic(new{kind="party-udp-ingress",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor,bytes=received.Buffer.Length});}
                // The 90 implementation learns each live source port after
                // checking the TCP-owned IPv4. NoPack can move from its probe
                // socket to a separate reliable socket; permanently pinning
                // the first port sends replies to the obsolete socket.
                if(leg.Learned is not null&&!leg.Learned.Equals(received.RemoteEndPoint)){
                    leg.SourcePortChanges++;
                    if(leg.SourcePortChanges<=8)diagnostic(new{kind="party-udp-source-port-changed",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor,leg.SourcePortChanges});
                }
                leg.Learned=received.RemoteEndPoint;leg.LearnedFromTraffic=true;
                DrainTo(leg);
                reverse=Reverse(leg);
                destination=Destination(reverse);
                if(destination is null||leg.Draining||leg.Pending.Count!=0){
                    ExpirePending(leg,now);
                    // Keep the earliest datagrams when the queue is full.
                    if(reverse is null||leg.Pending.Count>=PendingPacketLimit||received.Buffer.Length>PendingByteLimit-leg.PendingBytes)leg.Dropped++;
                    else{
                        leg.Pending.Enqueue((received.Buffer,now));
                        leg.PendingBytes+=received.Buffer.Length;
                    }
                    if(destination is not null)DrainTo(reverse!);
                    else if(!leg.WaitingLogged){leg.WaitingLogged=true;diagnostic(new{kind="party-udp-waiting-peer",party=leg.Room,owner=leg.Owner.Actor,peer=leg.Peer.Actor});}
                    continue;
                }
            }
            await Forward(leg,reverse!,destination,received.Buffer);
        }
    }
    public void Dispose(){Task[] running;lock(sync){if(closed)return;closed=true;stop.Cancel();foreach(var row in legs.ToArray())Close(row.Key,row.Value);running=workers.ToArray();}Task.WhenAll(running).GetAwaiter().GetResult();stop.Dispose();}
}

internal static class PartyEndpointWire
{
    // Native 100 reader RVA 3434e40: count; actor, two raw IPv4 words,
    // network-order port, raw routing key, NAT byte, MTU, member percentage.
    internal static byte[] Build((ushort Actor,IPAddress Address,ushort Port,uint Key,uint Mtu,byte Percent)[] rows)
    {
        if(rows.Length is <1 or >3||rows.Any(r=>r.Actor is 0 or ushort.MaxValue||r.Address.AddressFamily!=AddressFamily.InterNetwork||r.Port==0||r.Key==0||r.Mtu is not (512 or 1024 or 1280 or 1472)||r.Percent>100))throw new ArgumentException("Incomplete native party endpoint table");
        var body=new byte[1+22*rows.Length];body[0]=(byte)rows.Length;
        for(int i=0;i<rows.Length;i++){int at=1+i*22;var row=rows[i];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at),row.Actor);row.Address.GetAddressBytes().CopyTo(body,at+2);row.Address.GetAddressBytes().CopyTo(body,at+6);BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(at+10),row.Port);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+12),row.Key);body[at+16]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(at+17),row.Mtu);body[at+21]=row.Percent;}
        return body;
    }
}
