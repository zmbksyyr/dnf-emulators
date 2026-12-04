using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class TownMirrorTests
{
    internal static async Task Run()
    {
        var hub=new TownMirror(["54/1"],_=>{});
        var deliveries=new Dictionary<Guid,List<(ushort Op,byte[] Body)>>();
        var codecs=new List<NativeWire>();
        MirrorPeer Make(){
            var id=Guid.NewGuid();var rows=new List<(ushort,byte[])>();deliveries[id]=rows;
            var sender=new NativeWire(RandomNumberGenerator.GetBytes(334));codecs.Add(sender);
            return new MirrorPeer(id,batch=>{foreach(var row in batch){var encrypted=sender.Encode(0,row.Opcode,row.Body);var decoded=sender.Decode(row.Opcode,encrypted.AsSpan(16));if(!decoded.AsSpan(0,row.Body.Length).SequenceEqual(row.Body))throw new Exception("Recipient cipher failed");rows.Add((row.Opcode,decoded));}return Task.CompletedTask;});
        }
        var a=Make();var b=Make();var privatePeer=Make();
        try{
            await hub.Add(a);await hub.Add(b);await hub.Add(privatePeer);
            await Scene(a,1,54,1);await Scene(privatePeer,3,38,1);
            if(deliveries[a.Id].Count!=0)throw new Exception("Private scene leaked into public presence");
            await Scene(b,2,54,1);
            if(!deliveries[a.Id].Select(r=>r.Op).SequenceEqual(new ushort[]{2,23})||!deliveries[b.Id].Select(r=>r.Op).SequenceEqual(new ushort[]{2,23}))throw new Exception("Profile must precede peer placement");
            if(BinaryPrimitives.ReadUInt16LittleEndian(deliveries[a.Id][1].Body)!=2)throw new Exception("Actor identity changed");
            var move=new byte[8];BinaryPrimitives.WriteUInt16LittleEndian(move,1234);BinaryPrimitives.WriteUInt16LittleEndian(move.AsSpan(2),345);move[4]=3;BinaryPrimitives.WriteUInt16LittleEndian(move.AsSpan(5),100);
            await hub.Request(b,35,move);var moved=deliveries[a.Id].Last();if(moved.Op!=22||BinaryPrimitives.ReadUInt16LittleEndian(moved.Body)!=2||BinaryPrimitives.ReadUInt16LittleEndian(moved.Body.AsSpan(2))!=1234)throw new Exception("Movement projection incorrect");
            var chat=new byte[16];chat[0]=3;BinaryPrimitives.WriteInt32LittleEndian(chat.AsSpan(7),3);chat[11]=65;chat[12]=66;chat[13]=67;
            await hub.Request(a,17,chat);
            if(deliveries[a.Id].Last().Op!=12||deliveries[b.Id].Last().Op!=12||deliveries[privatePeer.Id].Count!=0)throw new Exception("Area chat scope incorrect");
            byte[] message=deliveries[b.Id].Last().Body;
            if(!message.AsSpan(0,16).SequenceEqual(new byte[]{3,1,0,1,3,0,0,0,65,66,67,1,0,0,0,65}))
                throw new Exception("Area chat did not include the native sender's server group and name");
            var beforeTravel=deliveries[a.Id].Count;
            await hub.Request(b,36,new byte[24]);await hub.Server(b,1,36,[0,3,0]);
            if(!b.Ready||deliveries[a.Id].Count!=beforeTravel)throw new Exception("Refused travel removed a player from the current scene");
            await hub.Request(b,36,new byte[24]);await hub.Server(b,1,36,[1]);
            await hub.Server(b,0,23,Placement(2,54,0));
            if(deliveries[a.Id].Last().Op!=6)throw new Exception("Confirmed area departure did not withdraw peer");
            await Scene(b,2,54,1);
            var replacement=Make();await hub.Add(replacement);await Scene(replacement,1,54,1);
            int before=deliveries[b.Id].Count;
            await hub.Server(a,0,23,Placement(1,54,1));await hub.Server(a,0,24,ActorList(1,54,1));
            if(deliveries[b.Id].Count!=before)throw new Exception("Superseded connection reclaimed actor");
            await hub.Remove(a);if(deliveries[b.Id].Count!=before)throw new Exception("Old disconnect removed replacement");
            await hub.Remove(b);if(deliveries[replacement.Id].Last().Op!=6)throw new Exception("Disconnect left a ghost actor");
            Console.WriteLine(JsonSerializer.Serialize(new{townMirrorPassed=true,profileBeforePlacement=true,nativeEntryDirection5=true,privateSceneIsolation=true,areaChat=true,movement=true,areaDeparture=true,disconnectCleanup=true,sessionReplacement=true,recipientEncryption=true}));
        }finally{foreach(var codec in codecs)codec.Dispose();}

        async Task Scene(MirrorPeer peer,ushort actor,uint town,byte area){await hub.Server(peer,0,2,Profile(actor));await hub.Server(peer,0,23,Placement(actor,town,area));await hub.Server(peer,0,24,ActorList(actor,town,area));}
    }
    internal static byte[] Profile(ushort actor){var body=new byte[160];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),1);body[3]=1;body[4]=11;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(145),actor);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(147),1);body[151]=65;body[152]=11;body[153]=4;body[154]=100;return body;}
    internal static byte[] Placement(ushort actor,uint town,byte area){var b=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(b,actor);BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2),town);b[6]=area;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7),450);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(9),234);b[11]=5;return b;}
    internal static byte[] ActorList(ushort actor,uint town,byte area){var b=new byte[16];BinaryPrimitives.WriteUInt32LittleEndian(b,town);b[4]=area;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(5),1);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(7),actor);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(9),450);BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(11),234);b[13]=5;return b;}
}
