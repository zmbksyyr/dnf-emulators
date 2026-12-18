using System.Buffers.Binary;
using System.Net;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class PartyDisconnectTests
{
    internal static async Task Run()
    {
        foreach(int failures in new[]{1,2,3})await Case(failures);
        Console.WriteLine(JsonSerializer.Serialize(new{partyDisconnectPassed=true,multiplePublicationFailures=true,
            noEmptyOrSingletonRelay=true,survivingPairKeepsRoutes=true,singletonKept=true,allRoutesReleased=true}));
    }
    private static async Task Case(int failures)
    {
        using var relay=new PartyTransport("127.0.0.1","127.0.0.1",39100,256,_=>{});
        var hub=new TownMirror(["54/1"],_=>{},enableInvitations:true,enableParties:true,transport:relay);
        bool dropping=false;var sent=new Dictionary<Guid,List<(ushort Op,byte[] Body)>>();
        MirrorPeer Make(int i)
        {
            var id=Guid.NewGuid();sent[id]=[];
            var peer=new MirrorPeer(id,rows=>
            {
                if(dropping&&i>=1&&i<=failures)throw new IOException("Simultaneous diagnostic socket failure");
                sent[id].AddRange(rows.Select(r=>(r.Opcode,r.Body.ToArray())));return Task.CompletedTask;
            }){RemoteAddress=IPAddress.Loopback,NativeRoutingKey=checked(1906110601u+(uint)i)};
            peer.Reply=(_,_)=>Task.CompletedTask;return peer;
        }
        var peers=Enumerable.Range(0,4).Select(Make).ToArray();
        for(int i=0;i<4;i++)
        {
            var peer=peers[i];ushort actor=checked((ushort)(41+i));
            await hub.Add(peer);await hub.Server(peer,0,2,TownMirrorTests.Profile(actor));
            await hub.Server(peer,0,23,TownMirrorTests.Placement(actor,54,1));await hub.Server(peer,0,24,TownMirrorTests.ActorList(actor,54,1));
        }
        for(int i=1;i<4;i++)
        {
            var invite=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(invite,peers[i].Actor);await hub.Request(peers[0],10,invite);
            var accept=new byte[7];BinaryPrimitives.WriteUInt16LittleEndian(accept,peers[0].Actor);await hub.Request(peers[i],11,accept);
        }
        var roster=sent[peers[3].Id].Last(r=>r.Op==9).Body;
        if(roster[44]!=4)throw new InvalidDataException("Disconnect fixture failed to form four-member party");
        ushort room=BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(4));
        int survivingRoute=relay.Endpoint(room,peers[2].Id,peers[3].Id);
        if(survivingRoute==0)throw new InvalidDataException("Disconnect fixture lacks UDP routes");
        dropping=true;await hub.Remove(peers[0]);
        if(failures==1)
        {
            foreach(var survivor in peers.Skip(2))
            {
                var after=sent[survivor.Id].Last(r=>r.Op==9).Body;
                if(after[9]!=0||after[44]!=2)throw new InvalidDataException("Live pair was removed with failed recipients");
            }
            if(relay.Endpoint(room,peers[2].Id,peers[3].Id)!=survivingRoute)throw new InvalidDataException("Live pair's UDP sockets rotated on disconnect");
        }
        else if(failures==2)
        {
            var after=sent[peers[3].Id].Last(r=>r.Op==9).Body;
            if(after[9]!=0||after[44]!=1||BinaryPrimitives.ReadUInt16LittleEndian(after.AsSpan(4))!=room)
                throw new InvalidDataException("The last member did not retain the original party and slot");
        }
        foreach(var peer in peers.Skip(1))await hub.Remove(peer);
        foreach(var a in peers)foreach(var b in peers.Where(p=>p!=a))
            if(relay.Endpoint(room,a.Id,b.Id)!=0)throw new InvalidDataException("Disconnected generation retained a UDP route");
    }
}
