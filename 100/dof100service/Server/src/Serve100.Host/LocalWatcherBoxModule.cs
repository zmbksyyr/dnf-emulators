using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWatcherBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalQuestTicketPackets.Read(packet.Body);
            if(use.Action!=LocalWatcherBoxExecutor.Action)return await inner.HandleAsync(packet,context,token);
            var effect=await context.Session.SubmitAsync(new LocalWatcherBoxCommand(packet.Sequence,use.Slot,use.List,
                use.Reserved,use.Argument0,use.Argument1),token);
            var result=effect.Outcome as LocalWatcherBoxOutcome??throw new ProtocolException("Watcher box outcome missing");
            if(result.Result==LocalWatcherBoxStatus.LeaseLost)throw new ProtocolException("Watcher box owner retired");
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,packet.Sequence,body),token);
            await Send(1,507,result.Result==LocalWatcherBoxStatus.Used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use));
            if(result.Result is LocalWatcherBoxStatus.Used or LocalWatcherBoxStatus.Replay)
            {
                var source=LocalItemRules.All(result.Assets!).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot);
                await Send(0,14,source is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[use.Slot])
                    :LocalAssetsPackets.OrdinaryBagDelta(null,[LocalAssetsModule.ItemView(source)],[]));
            }
            if(result.Account.Selected is {} c)
                await Send(0,2086,LocalFissureWatcherPackets.Balance(c.Gameplay.Progression.WatcherGauge));
            if(result.Result is LocalWatcherBoxStatus.Rejected or LocalWatcherBoxStatus.PersistenceFailure)
                await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(LocalUseItemRules.Notice(result.Reason)));
            await context.RecordResultAsync("LocalWatcherBox"+result.Result,$"Slot={use.Slot} Gauge={result.Account.Selected?.Gameplay.Progression.WatcherGauge}");
            return new("LocalWatcherBox"+result.Result,result.Reason);
        }
    }
}
