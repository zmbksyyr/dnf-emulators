using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

public static class LocalMiningCarbonModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        ILocalEventItemCatalog items)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new Handler(route.Value,items)):route;
    }

    private sealed class Handler(IFrameHandler inner,ILocalEventItemCatalog items):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalQuestTicketPackets.Read(packet.Body);
            var snapshot=context.Session.Snapshot;
            if(use.List!=0 || use.Action!=140 || snapshot.Get<LocalAssetsSnapshot>() is not {} bag)
                return await inner.HandleAsync(packet,context,token);
            var source=LocalItemRules.All(bag).SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
            if(source is null||items.EventAction(source.Template.TemplateId) is not {} action)
                return await inner.HandleAsync(packet,context,token);
            if(action.MiningAmount==0)
            {
                var next=await inner.HandleAsync(packet,context,token);
                if(next.Outcome!="LocalQuestTicketRejected")return next;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                    packet.Sequence,LocalServerNoticePackets.Announcement("当前活动暂不支持使用该道具，未消耗道具。")),token);
                return new("LocalEventItemUnavailable",$"template={source.Template.TemplateId};event={action.Event};kind={action.Kind}");
            }
            if(use.Reserved!=0 || use.Argument0!=0 || use.Argument1!=0)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,507,packet.Sequence,
                    LocalQuestTicketPackets.Rejected(use)),token);
                return new("LocalMiningCarbonRejected","Unexpected event item arguments");
            }
            var command=new LocalMiningCarbonCommand(packet.Sequence,use.Slot,source.InstanceId,source.Template.TemplateId);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalMiningOutcome??throw new ProtocolException("Mining item owner omitted its result");
            var frames=new List<byte[]>();
            void Queue(byte cls,ushort opcode,byte[] body)=>frames.Add(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body));
            // ACK507 consumes the original slot in the client. Publish the
            // committed inventory afterwards, then the balance and all mines.
            Queue(1,507,outcome.Accepted?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use));
            if(outcome.Accepted)
            {
                var assets=outcome.Assets??throw new ProtocolException("Mining item omitted committed inventory");
                uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                var full=NativeEventClock.Project(1981,NativeFinishedTemplates.AfterBootstrap.First(p=>p.Opcode==1981).Body,now);
                LocalFateModule.ProjectMining(outcome.State,full);
                Queue(0,13,LocalAssetsModule.BagPacket(assets));
                Queue(0,1985,full[..16]);
                Queue(0,1981,full);
                Queue(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    $"已获得{action.MiningAmount}个兰迪晶炭，矿区余额为{outcome.State.TotalOre}。"));
            }
            else Queue(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("晶炭使用失败，请确认道具未锁定、未过期，并在城镇使用。"));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            return outcome.Accepted?new("LocalMiningCarbonUsed",$"slot={use.Slot};template={command.Template};ore={outcome.State.TotalOre}")
                :new("LocalMiningCarbonRejected",outcome.Reason);
        }
    }
}
