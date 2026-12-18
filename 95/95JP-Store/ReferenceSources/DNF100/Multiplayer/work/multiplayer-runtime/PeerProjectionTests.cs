using System.Buffers.Binary;
using System.Text.Json;
namespace Dnf100.Multiplayer;
internal static class PeerProjectionTests
{
    internal static async Task Run()
    {
        var rows=new Dictionary<Guid,List<(ushort Op,byte[] Body)>>();
        MirrorPeer Make(){var id=Guid.NewGuid();rows[id]=[];return new(id,batch=>{rows[id].AddRange(batch.Select(r=>(r.Opcode,r.Body.ToArray())));return Task.CompletedTask;});}
        var hub=new TownMirror(["54/1"],_=>{});var a=Make();var b=Make();
        await hub.Add(a);await hub.Add(b);await Scene(a,1);await Scene(b,2);
        await hub.Configure(true,false);
        foreach(var (target,actor) in new[]{(a,(ushort)2),(b,(ushort)1)}){var last=rows[target.Id].Last();if(last.Op!=3||last.Body.Length!=4||last.Body[0]!=1||BinaryPrimitives.ReadUInt16LittleEndian(last.Body.AsSpan(1))!=actor||last.Body[3]!=0)throw new Exception("Native town state projection schema differs");}
        await hub.Configure(true,true);
        if(rows[a.Id].Last().Op!=3||rows[b.Id].Last().Op!=3)throw new Exception("Projection reconfiguration absent");
        var foreign=Binding(99);int count=rows[b.Id].Count;await hub.Server(a,0,2,foreign);if(rows[b.Id].Count!=count)throw new Exception("Foreign actor binding was forwarded");
        await hub.Server(a,0,2,Binding(1));if(rows[b.Id].Last().Op!=2||rows[b.Id].Last().Body[0]!=1)throw new Exception("Native matching binding missing");
        await hub.Server(b,0,2,Binding(2));
        var c=Make();await hub.Add(c);await Scene(c,3);
        if(!rows[c.Id].Select(r=>r.Op).SequenceEqual(new ushort[]{2,2,3,23,2,2,3,23}))throw new Exception("Peer projection order incorrect");
        await hub.Request(a,4,[0,0]);if(a.Binding is not null||a.Profile is not null)throw new Exception("Select transition retained old peer binding");
        Console.WriteLine(JsonSerializer.Serialize(new{peerProjectionPassed=true,nativeState3=true,nativeBindingIdentity=true,liveReconfigure=true,profileBindingStatePlacementOrder=true,oldBindingCleared=true}));
        async Task Scene(MirrorPeer p,ushort actor){await hub.Server(p,0,2,TownMirrorTests.Profile(actor));await hub.Server(p,0,23,TownMirrorTests.Placement(actor,54,1));await hub.Server(p,0,24,TownMirrorTests.ActorList(actor,54,1));}
    }
    internal static byte[] Binding(ushort actor){var b=new byte[176];b[0]=1;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1),1);b[3]=1;b[4]=11;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(26),actor);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(36),89);return b;}
}
