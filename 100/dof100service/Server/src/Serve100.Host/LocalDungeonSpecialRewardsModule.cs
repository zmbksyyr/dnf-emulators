using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalDungeonSpecialRewardsModule
{
    // Installed only with delegated combat and its prepared special-reward catalog.
    // Keep this inside the existing revival/scene gate, including projection sends.
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,
                Opcode:4 or 15 or 16 or 37 or 42 or 71 or 72 or 120 or 143}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool before=packet.Opcode is 15 or 16;
            if(before&&Current(context))await ProjectAsync(context,packet.Sequence,token);
            var result=await inner.HandleAsync(packet,context,token);
            if(!before&&Current(context)&&result.Outcome is "LocalEntrySelected" or "LocalEntryTownLoading"
                or "LocalEntryTownReady" or "LocalDungeonLoaded" or "LocalDungeonSettlementFreeCard"
                or "LocalRevivalReturned" or "LocalDungeonSettlementExited" or "LocalDungeonSettlementExitReplay")
                await ProjectAsync(context,packet.Sequence,token);
            return result;
        }
    }
    private static bool Current(RouteContext context)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        return account is {Selected.Gameplay.Initialized:true}&&LocalEntryRules.Owns(account,context.Session.Id)
            &&context.Session.Snapshot.Get<LocalChannelState>()?.Kind is not (LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel);
    }
    private static async ValueTask ProjectAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(),token);
        var count=effect.Outcome as LocalDungeonSpecialRewardCountOutcome
            ??throw new ProtocolException("Special reward count has no current-owner projection");
        if(count.Rows.IsEmpty)return;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
            LocalDungeonSpecialRewardPackets.CountNotification,sequence,
            LocalDungeonSpecialRewardPackets.Remaining(count.Rows.Select(row=>(row.Dungeon,row.Remaining)).ToArray())),token);
        foreach(var row in count.Rows)
            await context.RecordResultAsync("LocalDungeonSpecialRewardCount",
                $"Dungeon={row.Dungeon}; Day={count.Day}; Used={row.Used}; Remaining={row.Remaining}; Limit={row.Limit}; UI=NOT_OBSERVED");
    }
}
