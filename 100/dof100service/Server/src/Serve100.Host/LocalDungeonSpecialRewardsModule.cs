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
                Opcode:4 or 15 or 16 or 37 or 42 or 71 or 72 or 120 or 143 or 1715}
                ?new(route.Key,new Handler(route.Value)):route;
    }
    private sealed class Handler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var prior=packet.Opcode==1715?context.Session.Snapshot.Get<LocalAccountSnapshot>():null;
            var pending=packet.Opcode==71?context.Session.Snapshot.Get<LocalDungeonSettlementState>():null;
            bool before=packet.Opcode is 15 or 16;
            if(before&&Current(context))await ProjectAsync(context,packet.Sequence,token);
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome=="LocalPing"&&prior?.Selected is {} actor&&Current(context)
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} selected} current
                &&current.OwnerGuid==prior.OwnerGuid&&current.Epoch==prior.Epoch&&selected.Id==actor.Id
                &&selected.Gameplay.Progression.FatigueDay>actor.Gameplay.Progression.FatigueDay)
                await ProjectAsync(context,packet.Sequence,token,refreshEntries:true);
            if(!before&&Current(context)&&result.Outcome is "LocalEntrySelected" or "LocalEntryTownLoading"
                or "LocalEntryTownReady" or "LocalEntryOculusLoading" or "LocalEntryOculusReady"
                or "LocalDungeonLoaded" or "LocalDungeonSettlementFreeCard"
                or "LocalRevivalReturned" or "LocalDungeonSettlementExited" or "LocalDungeonSettlementExitReplay")
            {
                uint announcement=0;
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                var claimed=context.Session.Snapshot.Get<LocalDungeonSettlementState>();
                // This transition is published only after successful claim. Replays
                // still refresh counters, but must not append another history line.
                if(result.Outcome=="LocalDungeonSettlementFreeCard"&&pending is {EmptyCardRevealed:false}
                    &&account is not null&&run is not null&&claimed is {EmptyCardRevealed:true}
                    &&pending.Current(account,run)&&claimed.Current(account,run))
                    announcement=run.Definition?.Id??0;
                await ProjectAsync(context,packet.Sequence,token,announcement,result.Outcome=="LocalEntrySelected",
                    refreshEntries:result.Outcome=="LocalEntryTownReady");
            }
            return result;
        }
    }
    private static bool Current(RouteContext context)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        return account is {Selected.Gameplay.Initialized:true}&&LocalEntryRules.Owns(account,context.Session.Id)
            &&context.Session.Snapshot.Get<LocalChannelState>()?.Kind is not (LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel);
    }
    internal static async ValueTask ProjectAsync(RouteContext context,ushort sequence,CancellationToken token,uint announcement=0,
        bool selecting=false,bool refreshEntries=false,bool revelation=false)
    {
        int gate=refreshEntries?context.ChannelId switch
        {
            LocalChannelCatalog.EvildomWarId=>LocalEvildomWarRules.Gate,
            LocalChannelCatalog.ExileId=>LocalExileRules.Gate,
            LocalChannelCatalog.BlackCrowId=>LocalBlackCrowRules.Gate,
            _=>0
        }:0;
        if(revelation||context.ChannelId==72||context.Session.Snapshot.Get<LocalDungeonState>()?.Gate==193)gate=193;
        var effect=await context.Session.SubmitAsync(new LocalDungeonSpecialRewardCountCommand(selecting,gate),token);
        var count=effect.Outcome as LocalDungeonSpecialRewardCountOutcome
            ??throw new ProtocolException("Special reward count has no current-owner projection");
        if(count.ExileEntries is {} used)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalExilePackets.CountsOpcode,sequence,
                LocalExilePackets.Counts(used.DailyUsed,used.WeeklyUsed,used.BossUsed)),token);
        foreach(var remaining in count.EntryRemaining)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalEvildomWarPackets.RemainingOpcode,sequence,
                LocalEvildomWarPackets.Remaining(remaining.Dungeon,remaining.Daily,remaining.Weekly)),token);
        var rows=count.Rows.AddRange(count.OculusRows).AddRange(count.ExileRows).AddRange(count.BlackCrowRows);
        if(!rows.IsEmpty)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalDungeonSpecialRewardPackets.CountNotification,sequence,
                LocalDungeonSpecialRewardPackets.Remaining(rows.Select(row=>(row.Dungeon,row.Remaining)).ToArray())),token);
        if(count.HopeRemaining is {} hope)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,537,sequence,
                LocalEvildomWarPackets.Remaining(LocalOperationHope.Dungeon,hope.Daily,hope.Weekly)),token);
        if(count.OculusEntryCounts is {} entry)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalOculusPackets.CountersOpcode,sequence,LocalOculusModule.EntryCounters(entry)),token);
            await context.RecordResultAsync("LocalOculusEntryCounts",
                $"Day={entry.Day}; Week={entry.Week}; DailyUsed={entry.DailyUsed}; WeeklyUsed={entry.WeeklyUsed}; RawTail=NativeInitialZero; UI=NOT_OBSERVED");
        }
        foreach(var row in count.Rows)
            await context.RecordResultAsync("LocalDungeonSpecialRewardCount",
                $"Dungeon={row.Dungeon}; Day={count.Day}; Used={row.Used}; Remaining={row.Remaining}; Limit={row.Limit}; UI=NOT_OBSERVED");
        foreach(var row in count.OculusRows)
            await context.RecordResultAsync("LocalOculusSpecialRewardCount",
                $"Dungeon={row.Dungeon}; Period=Weekly; Used={row.Used}; Remaining={row.Remaining}; Limit={row.Limit}; UI=NOT_OBSERVED");
        uint messageDungeon=LocalOculusRewardRules.Supported(announcement)?announcement
            :LocalDungeonSpecialRewardRules.Supported(announcement)?LocalDungeonSpecialRewardRules.CounterDungeon(announcement):0;
        if(messageDungeon!=0&&rows.SingleOrDefault(row=>row.Dungeon==messageDungeon) is {} current)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalDungeonSpecialRewardPackets.MessageNotification,sequence,
                LocalDungeonSpecialRewardPackets.RemainingMessage(current.Dungeon,current.Remaining)),token);
    }
}
