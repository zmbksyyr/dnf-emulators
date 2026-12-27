using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalRandomBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? announcements=null)
    {
        // Native frames are block-padded with trailing zeros; the U16 count's high
        // byte (any count < 256) is zero, so without a probe the transport trims the
        // body to 14 bytes and the parser rejects it, disconnecting the client.
        BodyProbes.Register(1122,new ParseBodyProbe(body=>LocalRandomBoxPackets.Read(body)));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1122),new Handler(announcements));
    }

    private sealed class Handler(LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalRandomBoxPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalRandomBoxOpenCommand(packet.Sequence,request.SourceSlot,request.SourceTemplateId,
                request.KeySlot,request.KeyTemplateId,request.Count),token);
            var outcome=result.Outcome as LocalRandomBoxOutcome??throw new ProtocolException("Random-box owner omitted its outcome");
            if(outcome.Result==LocalRandomBoxStatus.LeaseLost)throw new ProtocolException("Random-box account owner is retired");
            byte[] reply=outcome.Result==LocalRandomBoxStatus.Opened
                ?LocalRandomBoxPackets.Opened(request.SourceSlot,request.KeySlot,request.Count,outcome.Rewards.Select(row=>
                    new LocalCommerceItemView(row.Slot,row.Template.TemplateId,row.Count,row.Attributes.Durability,
                        LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)))).ToArray())
                :LocalRandomBoxPackets.Rejected();
            var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1122,packet.Sequence,reply)};
            if(outcome.Result is LocalRandomBoxStatus.Rejected or LocalRandomBoxStatus.PersistenceFailure)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,
                    LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason))));
            if(outcome.Assets is {} assets)
            {
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled && outcome.Result==LocalRandomBoxStatus.Opened
                    && request.SourceTemplateId==490708133 && request.KeyTemplateId==490708134
                    && outcome.Rewards.All(row=>row.Template.TemplateId==490708135))
                {
                    // ACK1122 displays this opening's gain. N14 then restores absolute quantities,
                    // including exhausted slots and any reward that reused one of those slots.
                    var slots=outcome.Rewards.Select(row=>row.Slot).Append(request.SourceSlot).Append(request.KeySlot)
                        .Distinct().Order().ToArray();
                    var bag=LocalItemRules.All(assets).Where(row=>row.Location==0).ToDictionary(row=>row.Slot);
                    var delta=new PacketWriter().U8(0).U16(checked((ushort)slots.Length));
                    foreach(var slot in slots)
                        delta.Raw(bag.TryGetValue(slot,out var row)
                            ?ItemCore.Widen(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row))):ItemCore.Empty(slot));
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,delta.Bytes()));
                }
                else frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)));
            }
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(announcements is not null&&outcome is {Result:LocalRandomBoxStatus.Opened,Broadcast:true,Account.Selected:{} actor})
            {
                var prize=outcome.Rewards[0];
                await announcements.BroadcastNativeNoticeAsync(outcome.Account,LocalGiftNoticePackets.MultiBox(
                    actor.Id,request.SourceTemplateId,prize.Template.TemplateId,prize.Attributes.Reinforcement),true,token);
            }
            await context.RecordResultAsync("LocalRandomBox"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.SourceSlot,request.SourceTemplateId,request.KeySlot,request.KeyTemplateId,request.Count,outcome.Reason,ClientUI="NOT_OBSERVED"}));
            return new("LocalRandomBox"+outcome.Result,outcome.Reason);
        }
    }
}
