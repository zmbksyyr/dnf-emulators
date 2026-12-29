using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>次数券。带 [use action packet] 的走 C507（只有格子），其余走 C44（带道具编号），两条都按背包里的真实道具处理。</summary>
public static class LocalCountTicketModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        ILocalCountTicketCatalog catalog)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44 or 507}
                ?new(route.Key,new Handler(route.Value,catalog)):route;
    }

    private sealed class Handler(IFrameHandler inner,ILocalCountTicketCatalog catalog):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort slot;uint item;byte[] accepted,rejected;
            if(packet.Opcode==44)
            {
                var use=LocalPotionPackets.Read(packet.Body);
                (slot,item,accepted,rejected)=(use.Slot,use.List==0?use.TemplateId:0,LocalPotionPackets.Accepted(use),LocalPotionPackets.Rejected(use));
            }
            else
            {
                var use=LocalQuestTicketPackets.Read(packet.Body);
                item=use.List==0?context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} bag
                    ?LocalItemRules.All(bag).FirstOrDefault(i=>i.Location==0&&i.Slot==use.Slot)?.Template.TemplateId??0:0:0;
                (slot,accepted,rejected)=(use.Slot,LocalQuestTicketPackets.Accepted(use),LocalQuestTicketPackets.Rejected(use));
            }
            if(item==0||catalog.Get(item) is null)return await inner.HandleAsync(packet,context,token);
            var result=(await context.Session.SubmitAsync(new LocalCountTicketCommand(slot,item),token)).Outcome as LocalCountTicketOutcome
                ??throw new ProtocolException("Count ticket omitted its result");
            if(result.Assets is not {} assets)
            {
                await Send(1,packet.Opcode,rejected);
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(result.Reason)));
                return new("LocalCountTicketRejected",$"{item}; {result.Reason}");
            }
            await Send(1,packet.Opcode,accepted);
            var left=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==slot);
            await Send(0,14,left is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
                :LocalAssetsPackets.OrdinaryBagUpdate(null,[LocalAssetsModule.ItemView(left)]));
            switch(result.Kind)
            {
                case LocalCountTicketKind.Abaddon:
                    await LocalDungeonFlow.AbaddonAsync(context,packet.Sequence,token);
                    break;
                case LocalCountTicketKind.Revelation or LocalCountTicketKind.RevelationReward:
                    var night=result.Revelation;
                    await Send(0,LocalEvildomWarPackets.RemainingOpcode,LocalEvildomWarPackets.Remaining(LocalCountedDungeon.Revelation,night.Daily,night.Weekly));
                    await Send(0,LocalDungeonSpecialRewardPackets.CountNotification,
                        LocalDungeonSpecialRewardPackets.Remaining([(LocalCountedDungeon.Revelation,night.Reward)]));
                    break;
                default:
                    await LocalDungeonSpecialRewardsModule.ProjectAsync(context,packet.Sequence,token);
                    break;
            }
            return new("LocalCountTicketUsed",$"{item}; {result.Kind}");

            ValueTask Send(byte kind,ushort opcode,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,packet.Sequence,body),token);
        }
    }
}
