using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalLotteryModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalGmOperatorService? announcements=null)
    {
        // The native frame ends in zeroes even when the slot fits in one byte.
        // Retain the whole eight-byte form. A four-byte request without native
        // padding is still accepted by Read. The stored template decides the prize.
        BodyProbes.Register(27,new NativeLotteryProbe());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,27),new Handler(announcements));
    }

    private sealed class NativeLotteryProbe:IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>packet.Body.Length==8
            &&packet.Body.AsSpan(4).IndexOfAnyExcept((byte)0)<0;
    }

    private sealed class Handler(LocalGmOperatorService? announcements):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var request=LocalLotteryPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalLotteryOpenCommand(packet.Sequence,request.SourceSlot,request.DoubleReward),token);
            var outcome=result.Outcome as LocalLotteryOutcome??throw new ProtocolException("Lottery owner omitted its outcome");
            if(outcome.Result==LocalLotteryStatus.LeaseLost)throw new ProtocolException("Lottery account owner is retired");
            byte[] reply;
            if(outcome.Result==LocalLotteryStatus.Opened)
            {
                if(outcome.GoldWon>0)
                    reply=LocalLotteryPackets.GoldOpened(request.SourceSlot,outcome.GoldWon);
                else
                {
                    var reward=outcome.Reward??throw new ProtocolException("Lottery commit omitted its actual reward");
                    if(reward.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||reward.Location!=0)
                        throw new ProtocolException("Lottery reply requires an ordinary equipment reward");
                    reply=LocalLotteryPackets.Opened(request.SourceSlot,new(reward.Slot,reward.Template.TemplateId,
                        reward.Attributes.QualitySeed,reward.Attributes.Durability,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(reward))));
                }
            }
            else reply=LocalLotteryPackets.Rejected();
            // The original ACK reads/decrements the old source slot before
            // inserting the reward. Prepare all frames, then ACK before N13.
            // Replay returns failure plus authoritative inventory; a second
            // success would decrement the source a second time in the client.
            var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,27,packet.Sequence,reply)};
            if(outcome.Result is LocalLotteryStatus.Rejected or LocalLotteryStatus.PersistenceFailure)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,packet.Sequence,
                    LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(outcome.Reason))));
            if(outcome.Assets is {} assets)
                frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(announcements is not null&&outcome is {Result:LocalLotteryStatus.Opened,GoldNoticeSource:>0,Account.Selected:{} actor})
                await announcements.BroadcastNativeNoticeAsync(outcome.Account,
                    LocalLotteryPackets.GoldNotice(actor.Id,outcome.GoldNoticeSource,outcome.GoldWon),true,token);
            else if(announcements is not null&&outcome is {Result:LocalLotteryStatus.Opened,EquipmentNoticeSource:>0,
                Account.Selected:{} opener,Reward:{} prize})
                await announcements.BroadcastNativeNoticeAsync(outcome.Account,
                    LocalGiftNoticePackets.Opened(opener.Id,outcome.EquipmentNoticeSource,prize.Template.TemplateId,prize.Attributes.Reinforcement),true,token);
            await context.RecordResultAsync("LocalLottery"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {request.SourceSlot,request.DoubleReward,GoldPot=outcome.GoldWon>0,outcome.GoldWon,outcome.Reason,ClientUI="NOT_OBSERVED"}));
            return new("LocalLottery"+outcome.Result,outcome.Reason);
        }
    }
}
