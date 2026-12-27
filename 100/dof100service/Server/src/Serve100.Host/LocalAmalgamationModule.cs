using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAmalgamationModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort op in new ushort[]{1738,1739,1740})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>Read(op,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler());
        }
    }

    public static LocalEquipmentCraftCommand Read(ushort op,ushort sequence,ReadOnlySpan<byte> body)
    {
        int size=op switch {1738=>12,1739=>6,1740=>5,_=>throw new ProtocolException("Invalid fusion opcode")};
        if(body.Length<size||body.Length>16||body[size..].ContainsAnyExcept((byte)0))throw new ProtocolException("Invalid fusion body");
        var r=new PacketReader(body);
        ushort slot=r.U16();
        if(op==1740)
        {
            byte kind=r.U8();
            return new(sequence,LocalEquipmentCraftMethod.Residue,0,slot,0,Mode:kind,SourceSlot:r.U16());
        }
        uint item=r.U32();
        if(op==1739)return new(sequence,LocalEquipmentCraftMethod.Separate,0,slot,item);
        return new LocalEquipmentCraftCommand(sequence,LocalEquipmentCraftMethod.Fuse,0,slot,item,SourceSlot:r.U16()){FusionMaterial=r.U32()};
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEquipmentCraftCommand command;
            try{command=Read(packet.Opcode,packet.Sequence,packet.Body);}
            catch(ProtocolException ex){return await Reject(ex.Message);}
            var effect=await context.Session.SubmitAsync(command,token);
            if(effect.Outcome is not LocalEquipmentCraftOutcome outcome||outcome.LeaseLost)
                throw new ProtocolException("Fusion owner retired");
            if(outcome.Result is not {} result||outcome.Assets is not {} assets)return await Reject(outcome.Reason);
            var ack=new PacketWriter(13).U8(1);
            if(packet.Opcode!=1740)ack.U16(command.Slot).U32(command.TemplateId);
            if(packet.Opcode==1739)ack.U16(checked((ushort)result.MaterialSlot)).U32(result.MaterialId);
            await Send(0,13,LocalAssetsModule.BagPacket(assets));
            await Send(1,packet.Opcode,ack.Bytes());
            return new("LocalAmalgamationApplied");

            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
            async ValueTask<RouteResult> Reject(string? reason)
            {
                await Send(1,packet.Opcode,LocalEquipmentCraftPackets.Rejected(20));
                return new("LocalAmalgamationRejected",reason);
            }
        }
    }
}
