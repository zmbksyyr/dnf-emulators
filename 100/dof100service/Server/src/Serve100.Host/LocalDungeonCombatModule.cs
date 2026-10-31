using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>LocalRevivalModule wraps these routes in its shared projection gate.</summary>
public static class LocalDungeonCombatModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalQuestCatalog quests)
    {
        bool found=false;
        foreach(var route in inner)
        {
            if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39})
            {found=true;yield return new(route.Key,new Handler(quests));}
            else if(route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:37})
                yield return new(route.Key,new LoadProjection(route.Value,quests));
            else yield return route;
        }
        if(!found)yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,39),new Handler(quests));
    }
    private sealed class LoadProjection(IFrameHandler inner,ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var run=context.Session.Snapshot.Get<LocalDungeonState>();var room=run?.Room??run?.Definition?.Start;
            if(result.Outcome is "LocalDungeonLoaded" or "LocalDungeonLoadReplay"&&run?.Phase==LocalDungeonPhase.Ready
                &&room is not null&&room.Monsters.All(m=>!m.BlocksRoom)&&run.ClearedRooms.Contains((room.X,room.Y))
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests,inDungeon:true))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,
                        projection.Body,compressed:projection.Opcode==356),token);
            return result;
        }
    }
    private sealed class Handler(ILocalQuestCatalog quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var report=LocalDungeonPackets.ReadDeathReport(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody),token);
            var outcome=result.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected delegated combat owner result");
            await context.RecordResultAsync("LocalDungeonCombat"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {Source=LocalDungeonCombatRules.Source,Version=outcome.ProvenanceVersion,outcome.Run.RunId,outcome.Actor,outcome.PassiveObjectCode,
                    report.ReportedOwnerKey,outcome.ExperienceAward,outcome.QuestChanged,outcome.Run.DungeonCleared,outcome.Reason,
                    DropRuleHash=outcome.DropRuleHash,Drops=outcome.Drops.Select(d=>new
                    {d.ObjectKey,d.SceneSlot,Template=d.Reward.Template?.TemplateId??d.Reward.Artifact?.TemplateId,Count=d.Reward.ItemCount,d.Reward.Gold,d.Reward.QualitySeed,d.Reward.Durability}),
                    ProjectedDropCount=outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Length:0,
                    Revision=outcome.Account.Selected?.Revision,UI="NOT_OBSERVED"}));
            if(outcome.Result==LocalDungeonCombatStatus.Rejected)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,39,packet.Sequence,
                    LocalDungeonPackets.DeathRejected(report.ActorKey)),token);
            else await ProjectDeathAsync(outcome,quests,context,packet.Sequence,token);
            return new("LocalDungeonCombat"+outcome.Result,outcome.Reason);
        }
    }
    public static async ValueTask ProjectDeathAsync(LocalDungeonCombatOutcome outcome,ILocalQuestCatalog quests,RouteContext context,ushort sequence,CancellationToken token,bool drainPending=true)
    {
                if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))return;
                // Quest3205/3210/3258 scripts already emitted C39 followed by C33.
                // Their U32 templates are not U16 instance keys;
                // never truncate it into NOTI38 and delete an unrelated actor.
                bool widePassive=outcome.PassiveObjectCode is 80458 or 80456 or 69268 or 109000551
                    &&outcome.ProvenanceVersion==LocalDungeonCombatRules.PassiveSourceVersion(outcome.PassiveObjectCode.Value);
                var bodies=new List<(ushort Opcode,byte[] Body)>();
                if(!widePassive)bodies.Add((38,LocalDungeonDropPackets.DeathNotice(outcome.Actor,
                    outcome.Result==LocalDungeonCombatStatus.Accepted?outcome.Drops.Select(LocalDungeonDropsModule.Wire).ToArray():[],
                    outcome.Account.Selected!.Id)));
                else if(outcome.Result==LocalDungeonCombatStatus.Replay)
                    bodies.AddRange(LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                if(LocalOculusModule.NamedDeathRooms(outcome,context.Session.Snapshot.Get<LocalOculusState>()) is {} namedRooms)
                    bodies.Add((1770,namedRooms));
                if(outcome.Result==LocalDungeonCombatStatus.Accepted)
                {
                    var character=outcome.Account.Selected!;var progress=character.Gameplay.Progression;
                    if(outcome.ExperienceAward>0||outcome.LeveledUp)
                        bodies.Add((37,LocalDungeonPackets.Loaded(character.Level,progress.Experience,progress.Sp,progress.Tp)));
                    // Native NOTI37 applies the new level, SP/TP and fixed-skill
                    // refresh. Keep the matched in-room upgrade delta-only;
                    // full actor/skill projection belongs to town/bootstrap.
                    if(outcome.QuestChanged)bodies.AddRange(LocalQuestsModule.ProjectionPackets(character,outcome.Assets!,quests,inDungeon:true));
                    if(outcome.Run.DungeonCleared&&outcome.Run.Definition?.Tournament is {} tournament)
                        bodies.Add((374,LocalTournamentPackets.ClearReward(tournament.RewardItem)));
                    if(outcome.Oculus is {Phase:LocalOculusPhase.Running,Coins:not null} party)
                        bodies.Add((1771,LocalOculusModule.RunningState(party)));
                    // Wisdom disables the result board, but native NOTI31 still
                    // advances the cleared scene. Only the new clear COMMIT
                    // projects this transition; a death replay cannot reopen it.
                    if(outcome.DungeonClearCommitted&&LocalRubyCurse.Supported(outcome.Run.Definition!.Id))
                        bodies.AddRange(LocalRubyProjection.Packets(outcome.Assets!,outcome.Run));
                    if(outcome.DungeonClearCommitted&&(outcome.Run.Definition?.Id==LocalWisdomRules.Dungeon||LocalRubyCurse.Supported(outcome.Run.Definition?.Id??0)))
                        bodies.Add((31,LocalDungeonSettlementPackets.Entry()));
                }
                if(outcome.QuestItemsChanged)
                {
                    bodies.Add((13,LocalAssetsModule.BagPacket(outcome.Assets!)));
                    if(outcome.Result==LocalDungeonCombatStatus.Replay)
                        bodies.AddRange(LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,outcome.Assets!,quests,inDungeon:true));
                }
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.PetGrowth is {} petGrowth)
                    bodies.Add((102,LocalPetGrowthPackets.Experience(petGrowth.Level,petGrowth.Mode,petGrowth.Experience)));
                // Build every body before writing; replay never recalculates EXP.
                var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,p.Opcode,sequence,p.Body,compressed:p.Opcode==356)).ToArray();
                foreach(var frame in frames)await context.SendAsync(frame,token);
                if(outcome.Result==LocalDungeonCombatStatus.Accepted&&outcome.AbaddonMailId!=0)
                    await LocalAbaddonModule.ProjectMailAsync(outcome.Account,outcome.AbaddonMailId,context,sequence,token);
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {} queued&&queued.RunId==outcome.Run.RunId)
                    foreach(ushort actor in queued.PendingBossCleanup.Keys.Order().ToArray())
                    {
                        var drained=await context.Session.SubmitAsync(new LocalDungeonDrainCleanupCommand(queued.RunId,actor),token);
                        var cleanup=drained.Outcome as LocalDungeonCombatOutcome??throw new ProtocolException("Unexpected deferred cleanup result");
                        await context.RecordResultAsync("LocalDungeonDeferredCleanup"+cleanup.Result,
                            $"run={cleanup.Run.RunId}; actor={actor}; reason={cleanup.Reason}; UI=NOT_OBSERVED");
                        if(cleanup.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))break;
                        await ProjectDeathAsync(cleanup,quests,context,sequence,token,drainPending:false);
                    }
                // Wisdom's native dying movie can request its layer before C39.
                // Re-enter the same serial owner after the committed death and
                // its projection; preserve the original C45 response sequence.
                if(drainPending&&context.Session.Snapshot.Get<LocalDungeonState>() is {PendingWisdomLayer:{} pending} layerRun
                    &&layerRun.RunId==outcome.Run.RunId)
                {
                    var drained=await context.Session.SubmitAsync(new LocalDungeonDrainWisdomLayerCommand(layerRun.RunId,pending.Sequence),token);
                    var layer=drained.Outcome as LocalDungeonOutcome??throw new ProtocolException("Unexpected deferred Wisdom layer result");
                    await context.RecordResultAsync("LocalDungeonDeferredWisdomLayer"+layer.Result,
                        $"run={layer.Run.RunId}; sequence={pending.Sequence}; reason={layer.Reason}; UI=NOT_OBSERVED");
                    if(layer.Result==LocalDungeonStatus.RoomStarted)
                        await LocalDungeonFlow.SendRoomAsync(layer,context,pending.Sequence,token);
                }
                // Native117 can arrive before39. Re-enter the same serial owner
                // after the death COMMIT; never wait inside117 for a future kill.
                // The settlement executor consumes only a current bounded pending
                // confirmation and revalidates permanent clear/death receipts.
                if(outcome.Run.DungeonCleared&&LocalDungeonSettlementRules.CinematicClearSupported(outcome.Run))
                {
                    var clear=await context.Session.SubmitAsync(new LocalDungeonCinematicClearCommand(),token);
                    var settlement=clear.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected cinematic clear result");
                    await context.RecordResultAsync("LocalDungeonCinematicClear"+settlement.Result,settlement.Reason);
                    await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
                }
                var committed=context.Session.Snapshot;
                if(outcome.Run.DungeonCleared && committed.Get<LocalAccountSnapshot>() is {} committedAccount
                    && committed.Get<LocalDungeonState>() is {} committedRun
                    && committed.Get<LocalDungeonPendingConfirmationState>()?.Current(committedAccount,committedRun)==true)
                {
                    var confirmation=await context.Session.SubmitAsync(new LocalDungeonTryConfirmPendingCommand(),token);
                    var settlement=confirmation.Outcome as LocalDungeonSettlementOutcome
                        ??throw new ProtocolException("Unexpected pending confirmation owner result");
                    await context.RecordResultAsync("LocalDungeonPendingConfirmation"+settlement.Result,
                        $"run={settlement.Run.RunId}; victim={settlement.ConfirmationActor}; reason={settlement.Reason}; UI=NOT_OBSERVED");
                    var current=context.Session.Snapshot;
                    if(settlement.Result==LocalDungeonSettlementStatus.PersistenceFailure && current.Active
                        && current.Get<LocalAccountSnapshot>() is {} account
                        && current.Get<LocalDungeonState>() is {} run
                        && current.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true)
                        // Only a known failed entry write can reach this result.
                        // Keep the already committed death and pending input so
                        // an exact39 replay can retry the entry. Unknown COMMIT
                        // faults SubmitAsync and retires the owner before here.
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,115,sequence,
                            LocalDungeonSettlementPackets.ConfirmationRejected()),token);
                    else if(settlement.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay
                        or LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure
                        or LocalDungeonSettlementStatus.Rejected)
                        await LocalDungeonSettlementModule.ProjectConfirmationAsync(settlement,context,sequence,token);
                }
    }
}
