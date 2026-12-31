using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPetChangeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        BodyProbes.Register(LocalPetChangePackets.Opcode,new ParseBodyProbe(body=>LocalPetChangePackets.Read(body)));
        foreach(var route in inner)yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalPetChangePackets.Opcode),new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // 走到这里时所有候选长度都已试过，格式不符也要应答，窗口才不会一直等待。
            if(packet.Body.Length!=LocalPetChangePackets.RequestLength)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalPetChangePackets.Opcode,packet.Sequence,
                    LocalEquipmentCraftPackets.Rejected(19)),token);
                return new("LocalPetChangeInvalid");
            }
            var request=LocalPetChangePackets.Read(packet.Body);
            if(request.List==0)
            {
                var change=await context.Session.SubmitAsync(new LocalEquipmentChangeCommand(packet.Sequence,request.Slot,
                    request.PetId,request.SourceSlot),token);
                var equipment=change.Outcome as LocalEquipmentChangeOutcome??throw new ProtocolException("Equipment change omitted its outcome");
                if(equipment.Result==LocalPetChangeStatus.LeaseLost)throw new ProtocolException("Equipment change owner retired");
                ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
                if(equipment.Result is LocalPetChangeStatus.Used or LocalPetChangeStatus.Replay)
                    await Send(0,13,LocalAssetsModule.BagPacket(equipment.Assets!));
                await Send(1,874,equipment.Result==LocalPetChangeStatus.Used?
                    LocalPetChangePackets.Accepted(0,equipment.ResultSlot):LocalPetChangePackets.Rejected());
                if(equipment.Result is LocalPetChangeStatus.Rejected or LocalPetChangeStatus.PersistenceFailure)
                    await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(LocalUseItemRules.Notice(equipment.Reason)));
                string outcome="LocalEquipmentChange"+equipment.Result;
                await context.RecordResultAsync(outcome,equipment.Reason);
                return new(outcome,equipment.Reason);
            }
            var effect=await context.Session.SubmitAsync(new LocalPetChangeCommand(packet.Sequence,request.List,
                request.Slot,request.PetId,request.SourceSlot),token);
            var result=effect.Outcome as LocalPetChangeOutcome??throw new ProtocolException("Pet change omitted its outcome");
            if(result.Result==LocalPetChangeStatus.LeaseLost)throw new ProtocolException("Pet change owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>();
            uint? output=null;
            if(result.Result==LocalPetChangeStatus.Used)
            {
                var character=result.Account.Selected!;
                var assets=result.Assets!;
                var rows=character.Gameplay.SpecialAssets.Items;
                output=rows.Single(x=>x.Location==request.List&&x.Slot==request.Slot).Template.TemplateId;
                // S874 mode 0 (0x1433E1350) looks up the result in list 7 immediately.
                bodies.Add((0,13,LocalAssetsModule.BagPacket(assets)));
                bodies.Add((0,13,LocalSpecialAssetsModule.PetBagPacket(character,assets)));
                bodies.Add((0,105,LocalSpecialAssetsPackets.Creatures(rows.Where(x=>x.Pet is not null)
                    .Select(x=>LocalSpecialAssetsModule.CreatureView(x,names:context.PetNames)).ToArray())));
                bodies.Add((1,LocalPetChangePackets.Opcode,LocalPetChangePackets.Accepted(request.List,request.Slot)));
            }
            else bodies.Add((1,LocalPetChangePackets.Opcode,LocalPetChangePackets.Rejected()));
            foreach(var body in bodies)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,body.Class,body.Opcode,packet.Sequence,body.Body),token);
            string status="LocalPetChange"+result.Result;
            await context.RecordResultAsync(status,System.Text.Json.JsonSerializer.Serialize(new
                {request.List,request.Slot,request.PetId,request.SourceSlot,Output=output,result.Reason,Revision=result.Assets?.Revision}));
            return new(status,result.Reason);
        }
    }
}
