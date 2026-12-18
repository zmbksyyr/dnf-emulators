using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;
using System.Text.Json;
using Dnf100.ClientNetwork;

namespace Dnf100.Multiplayer;
internal static class PartyTransportTests
{
    internal static async Task Run()
    {
        var events=new System.Collections.Concurrent.ConcurrentBag<string>();
        using var relay=new PartyTransport("127.0.0.1","127.0.0.1",38000,512,x=>events.Add(JsonSerializer.Serialize(x)));
        var a=new PartyTransport.Member(Guid.NewGuid(),41,IPAddress.Loopback);var b=new PartyTransport.Member(Guid.NewGuid(),42,IPAddress.Loopback);
        relay.Sync(0x6001,[a,b]);int ab=relay.Endpoint(0x6001,a.Session,b.Session),ba=relay.Endpoint(0x6001,b.Session,a.Session);
        if(ab==0||ba==0||ab==ba)throw new Exception("Directed sockets absent");
        using var ca=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));using var cb=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        using var badIP=new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"),0));
        await badIP.SendAsync(new byte[]{99},new IPEndPoint(IPAddress.Loopback,ab));
        await Wait(()=>events.Any(e=>e.Contains("source-rejected")));
        await ca.SendAsync(new byte[]{1},new IPEndPoint(IPAddress.Loopback,ab));await Wait(()=>events.Any(e=>e.Contains("waiting-peer")));
        await cb.SendAsync(new byte[]{2},new IPEndPoint(IPAddress.Loopback,ba));var first=await ca.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if(first.RemoteEndPoint.Port!=ab||!first.Buffer.SequenceEqual(new byte[]{2}))throw new Exception("Reverse-leg source endpoint mismatch");
        await ca.SendAsync(new byte[]{6},new IPEndPoint(IPAddress.Loopback,ab));
        var buffered=await cb.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if(buffered.RemoteEndPoint.Port!=ba||buffered.Buffer is not [1])
            throw new Exception("First datagram did not survive reverse-path learning");
        var next=await cb.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        if(next.RemoteEndPoint.Port!=ba||next.Buffer is not [6])
            throw new Exception("A later datagram overtook or duplicated the buffered packet");
        foreach(int size in new[]{5000,65507}){
            var payload=Enumerable.Range(0,size).Select(i=>(byte)(i*7)).ToArray();await ca.SendAsync(payload,new IPEndPoint(IPAddress.Loopback,ab));var received=await cb.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if(received.RemoteEndPoint.Port!=ba||!received.Buffer.SequenceEqual(payload))throw new Exception("Reliable UDP payload truncated or sent from wrong leg");
        }
        relay.Sync(0x6001,[a,b]);if(relay.Endpoint(0x6001,a.Session,b.Session)!=ab)throw new Exception("Unchanged party ports rotated");
        using var other=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));await other.SendAsync(new byte[]{3},new IPEndPoint(IPAddress.Loopback,ab));
        var migrated=await cb.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));if(!migrated.Buffer.SequenceEqual(new byte[]{3})||migrated.RemoteEndPoint.Port!=ba)throw new Exception("TCP-owned source port migration was rejected");
        await cb.SendAsync(new byte[]{4},new IPEndPoint(IPAddress.Loopback,ba));var returned=await other.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));if(!returned.Buffer.SequenceEqual(new byte[]{4})||returned.RemoteEndPoint.Port!=ab)throw new Exception("Replies still used the obsolete probe socket");
        int rejectedBefore=events.Count(e=>e.Contains("source-port-changed"));
        await badIP.SendAsync(new byte[]{99},new IPEndPoint(IPAddress.Loopback,ab));
        await cb.SendAsync(new byte[]{5},new IPEndPoint(IPAddress.Loopback,ba));returned=await other.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));if(!returned.Buffer.SequenceEqual(new byte[]{5})||events.Count(e=>e.Contains("source-port-changed"))!=rejectedBefore)throw new Exception("A foreign IPv4 changed the live return path");
        var replacement=new PartyTransport.Member(Guid.NewGuid(),42,IPAddress.Loopback);relay.Sync(0x6001,[a,replacement]);if(relay.Endpoint(0x6001,a.Session,b.Session)!=0)throw new Exception("Retired session retained a UDP route");
        relay.Remove(0x6001);if(relay.Endpoint(0x6001,a.Session,replacement.Session)!=0)throw new Exception("Removed party retained routes");
        await MirrorWire(relay);
        int ordinaryRelayLegs=OrdinaryRelayCapacity();
        Console.WriteLine(JsonSerializer.Serialize(new{partyTransportPassed=true,realDirectedUdp=true,firstPacketPreservedBeforeReverseTraffic=true,bufferedPacketBeforeLaterTraffic=true,reverseSocketSource=true,authenticatedSourceAddress=true,liveSourcePortMigration=true,returnPathFollowsReliableSocket=true,foreignAddressCannotMigrate=true,generationBound=true,maximumDatagram65507=true,nativeLoginRoutingIdentity=true,native100EndpointWire=true,allPeerEndpointsBeforeAnyRoster=true,leaderChangeKeepsPeerLinks=true,incrementalThirdMemberRoutes=true,removalKeepsSurvivingPeerLinks=true,ordinaryRelaySlotsTested=50,ordinaryRelayLegs,sharedDungeonImplemented=false,tradeCommitImplemented=false}));
    }

    private static int OrdinaryRelayCapacity()
    {
        using var relay=new PartyTransport("127.0.0.1","127.0.0.1",AuthenticatedChannel11Network.RelayPortBase,
            AuthenticatedChannel11Network.RelayPortCount,_=>{});
        var rooms=Enumerable.Range(1,50).Select(actor=>new PartyTransport.Member(Guid.NewGuid(),(ushort)actor,IPAddress.Loopback))
            .Chunk(4).Select((members,index)=>(Key:(ushort)(index+1),Members:members)).ToArray();
        foreach(var room in rooms)relay.Sync(room.Key,room.Members);
        var allowed=AuthenticatedChannel11Network.UdpPorts().ToHashSet();
        var endpoints=rooms.SelectMany(room=>room.Members.SelectMany(owner=>room.Members.Where(peer=>peer!=owner)
            .Select(peer=>(room.Key,Owner:owner.Session,Peer:peer.Session)))).ToArray();
        var ports=endpoints.Select(pair=>relay.Endpoint(pair.Key,pair.Owner,pair.Peer)).ToArray();
        if(ports.Length!=146||ports.Distinct().Count()!=ports.Length||ports.Any(port=>!allowed.Contains(port)))
            throw new InvalidDataException("Ordinary relay did not allocate a distinct client-supported port for every member pair");
        foreach(var room in rooms)relay.Remove(room.Key);
        if(endpoints.Any(pair=>relay.Endpoint(pair.Key,pair.Owner,pair.Peer)!=0))
            throw new InvalidDataException("Ordinary relay retained ports after all parties disbanded");
        return ports.Length;
    }
    private static async Task Wait(Func<bool> predicate){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(!predicate())await Task.Delay(10,timeout.Token);}
    private static async Task MirrorWire(PartyTransport relay)
    {
        var rows=new Dictionary<Guid,List<(ushort Op,byte[] Body)>>();
        var order=new List<(Guid Receiver,ushort Op,byte[] Body)>();
        MirrorPeer Peer(){var id=Guid.NewGuid();rows[id]=[];return new MirrorPeer(id,b=>{rows[id].AddRange(b.Select(r=>(r.Opcode,r.Body)));order.AddRange(b.Select(r=>(id,r.Opcode,r.Body)));return Task.CompletedTask;}){RemoteAddress=IPAddress.Loopback,Reply=(_,_)=>Task.CompletedTask};}
        var hub=new TownMirror(["54/1"],_=>{},enablePeerMenu:true,enableInvitations:true,enableParties:true,transport:relay);var a=Peer();var b=Peer();
        foreach(var (peer,actor,key) in new[]{(a,(ushort)41,100003u),(b,(ushort)42,100005u)}){
            await hub.Add(peer);var login=new byte[64];login[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(5),key);await hub.Server(peer,1,1,login);
            var path=new byte[32];BinaryPrimitives.WriteUInt32LittleEndian(path.AsSpan(11),1472);await hub.Request(peer,2,path);
            await hub.Server(peer,0,2,TownMirrorTests.Profile(actor));await hub.Server(peer,0,23,TownMirrorTests.Placement(actor,54,1));await hub.Server(peer,0,24,TownMirrorTests.ActorList(actor,54,1));
        }
        order.Clear();var invite=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(invite,42);await hub.Request(a,10,invite);var accept=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(accept,41);await hub.Request(b,11,accept);
        Barrier(2);
        foreach(var (receiver,source,key) in new[]{(a,b,100005u),(b,a,100003u)}){
            int index=rows[receiver.Id].FindLastIndex(r=>r.Op==11);if(index<0||index>=rows[receiver.Id].FindLastIndex(r=>r.Op==9))throw new Exception("Native endpoint notice must precede the party snapshot");var body=rows[receiver.Id][index].Body;
            if(body.Length!=23||body[0]!=1||BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1))!=source.Actor||!body.AsSpan(3,4).SequenceEqual(new byte[]{127,0,0,1})||BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(11))==0||BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(13))!=key||body[17]!=1||BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(18))!=1472)throw new Exception("Native 100 endpoint layout or remote login identity mismatch");
        }
        order.Clear();await hub.Request(a,121,[1]);if(order.Any(r=>r.Op is 11 or 2)||order.Count(r=>r.Op==9)!=2)throw new Exception("Leader transfer recreated actors or restarted existing UDP routes");
        var c=Peer();await hub.Add(c);var loginC=new byte[64];loginC[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(loginC.AsSpan(5),100007);await hub.Server(c,1,1,loginC);await hub.Server(c,0,2,TownMirrorTests.Profile(43));await hub.Server(c,0,23,TownMirrorTests.Placement(43,54,1));await hub.Server(c,0,24,TownMirrorTests.ActorList(43,54,1));
        order.Clear();BinaryPrimitives.WriteUInt16LittleEndian(invite,43);await hub.Request(b,10,invite);BinaryPrimitives.WriteUInt16LittleEndian(accept,42);await hub.Request(c,11,accept);Barrier(3);
        foreach(var original in new[]{a,b}){var added=order.Single(r=>r.Receiver==original.Id&&r.Op==11).Body;if(added[0]!=1||BinaryPrimitives.ReadUInt16LittleEndian(added.AsSpan(1))!=43)throw new Exception("Adding one member replayed an established peer route");}
        if(order.Single(r=>r.Receiver==c.Id&&r.Op==11).Body[0]!=2)throw new Exception("New member did not receive both existing routes");
        order.Clear();await hub.Request(b,14,[2]);if(order.Any(r=>r.Op==11)||order.Count(r=>r.Op==9)!=3)throw new Exception("Removing a member restarted surviving UDP routes");
        await hub.Remove(a);await hub.Remove(b);await hub.Remove(c);
        void Barrier(int members){if(order.Count(r=>r.Op==11)!=members||order.FindLastIndex(r=>r.Op==11)>=order.FindIndex(r=>r.Op==9))throw new Exception("Some party roster preceded another member's native endpoint table");}
    }
}
