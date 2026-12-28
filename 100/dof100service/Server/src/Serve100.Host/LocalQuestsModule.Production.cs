using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalQuestsModule
{
    public static LocalEpicProductionCommand ReadProduction(ushort opcode,ushort sequence,ReadOnlySpan<byte> body)
    {
        if(opcode==1409&&body.Length==4)return new(opcode,sequence,BinaryPrimitives.ReadUInt32LittleEndian(body),[]);
        if(opcode==1413&&body.Length==4)
            return new(opcode,sequence,0,[]){Option=new(BinaryPrimitives.ReadUInt16LittleEndian(body),body[2],body[3])};
        bool craft=opcode==1412;
        int offset=opcode is 1410 or 1412?4:0,width=craft?12:8;
        if(opcode is not (1410 or 1411 or 1412)||body.Length<offset+2)throw new ProtocolException("Malformed production request");
        uint target=offset==4?BinaryPrimitives.ReadUInt32LittleEndian(body):0;
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]);offset+=2;
        if(count<1||count>(craft?64:opcode==1410?2:3)||body.Length!=offset+count*width)
            throw new ProtocolException("Invalid production material count");
        var parts=ImmutableArray.CreateBuilder<LocalEpicInput>(count);
        var slots=new HashSet<ushort>();
        for(int i=0;i<count;i++,offset+=width)
        {
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
            uint slot=BinaryPrimitives.ReadUInt32LittleEndian(body[(offset+4)..]);
            uint quantity=craft?BinaryPrimitives.ReadUInt32LittleEndian(body[(offset+8)..]):1;
            if(id is 0 or >int.MaxValue||quantity is 0 or >int.MaxValue||slot>ushort.MaxValue||!slots.Add((ushort)slot))
                throw new ProtocolException("Invalid production material slot or quantity");
            parts.Add(new(id,(ushort)slot,quantity));
        }
        return new(opcode,sequence,target,parts.MoveToImmutable());
    }

    public static byte[] ProductionInfo(ushort character,LocalEpicMachine m)
    {
        byte[] body=new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(body,character);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),m.Target==0?-1:m.Target);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12),m.Charge);
        body[17]=(byte)m.Used;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20),m.SpecialMade);
        return body;
    }

    public static byte[] ProductionAck(LocalEpicProductionCommand cmd,LocalEpicProductionReply reply)
    {
        if(cmd.Opcode==1413)return [1];
        var writer=new PacketWriter().U8(1).U32((uint)reply.Value);
        return cmd.Opcode switch
        {
            1409=>writer.U32(0).Bytes(),
            1410=>writer.Bytes(),
            1411=>writer.U8((byte)reply.State.Used).U8(reply.Bonus?(byte)1:(byte)0).Bytes(),
            1412 when cmd.Target==10163133=>writer.U8(1).U32((uint)reply.State.SpecialMade).Bytes(),
            1412=>writer.U8(0).U32(0).Bytes(),
            _=>throw new ProtocolException("Unknown production operation")
        };
    }

    private sealed class ProductionHandler(LocalQuestsModule module):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEpicProductionCommand cmd;
            try{cmd=ReadProduction(packet.Opcode,packet.Sequence,packet.Body);}
            catch(ProtocolException ex){return await Reject(ex.Message);}
            var effect=await context.Session.SubmitAsync(cmd,token);
            var outcome=effect.Outcome as LocalGameplayOutcome??throw new ProtocolException("Missing production result");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Production lease expired");
            if(outcome.Production is not {} reply||outcome.Account.Selected is not {} c||outcome.Assets is not {} assets)
                return await Reject(outcome.Reason??outcome.Status);
            if(cmd.Opcode!=1409)await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                ProductionAck(cmd,reply)),token);
            if(cmd.Opcode==1411&&reply.Value==LocalEpicProduction.MaxPoints)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1346,packet.Sequence,
                    ProductionInfo(c.Id,reply.State)),token);
            if(cmd.Opcode is 1411 or 1412&&c.Gameplay.Quests.Active.Keys.Any(id=>id is >=10023 and <=10026))
                await module.ProjectAsync(context,packet.Sequence,c,assets,token);
            await context.RecordResultAsync("LocalEpicProduction",$"opcode={cmd.Opcode} used={reply.State.Used} charge={reply.State.Charge}");
            return new("LocalEpicProduction");

            async ValueTask<RouteResult> Reject(string reason)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                    new PacketWriter().U8(0).U16(3).Bytes()),token);
                await context.RecordResultAsync("LocalEpicProductionRejected",reason);
                return new("LocalEpicProductionRejected",reason);
            }
        }
    }
}
