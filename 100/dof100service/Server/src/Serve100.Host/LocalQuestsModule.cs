using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalQuestsModule(ILocalQuestCatalog quests,
    Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> assetsProjection)
{
    private readonly ILocalQuestCatalog _quests=quests;
    private readonly Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> _assetsProjection=assetsProjection;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:31}
                ?new(route.Key,new Handler(this)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Projection(this,route.Value)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:35 or 623 or 36 or 1418}
                ?new(route.Key,new ArrivalProjection(this,route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1261),new ManualHandler(this));
        foreach(ushort opcode in new ushort[]{32,33,34})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
        foreach(ushort opcode in new ushort[]{1422,1449})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new PastHandler(this));
    }
    private sealed class ManualHandler(LocalQuestsModule module):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalEntryPackets.ReadEmptyRequest(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalDuelTrainingManualCommand(),token);
            var outcome=effect.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected training manual owner result");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Training manual owner expired");
            if(outcome.Result==LocalGameplayStatus.Progressed&&outcome.Assets is {} assets)
            {
                await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                await module.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,assets,token);
            }
            // No ACK1261 consumer is verified for this native empty request.
            await context.RecordResultAsync("LocalDuelManual"+outcome.Result,outcome.Reason??"Committed manual and stage projection; UI=NOT_OBSERVED");
            return new("LocalDuelManual"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class PastHandler(LocalQuestsModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool preview=packet.Opcode==1422;uint target=0;
            if(preview)target=LocalPastQuestsPackets.ReadPreview(packet.Body);
            else LocalPastQuestsPackets.ReadComplete(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalPastQuestsCommand(preview,target),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected past quest owner result");
            await context.RecordResultAsync("LocalPastQuests"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {Preview=preview,Target=target,outcome.Reason,Revision=outcome.Account.Selected?.Revision,
                    Cleared=outcome.Account.Selected?.Gameplay.Quests.Cleared.Count,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Past quest account lease lost");
            bool success=outcome.Result is LocalGameplayStatus.Unchanged or LocalGameplayStatus.Completed;
            if(preview)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1422,packet.Sequence,LocalPastQuestsPackets.PreviewResult(success)),token);
            else if(success&&outcome.Account.Selected is {} character&&outcome.Assets is {} assets)
            {
                // 1449 has no registered command-result consumer. Publish the
                // committed flags before rebuilding the active/manual views.
                foreach(var projected in ProjectionPackets(character,assets,module._quests).OrderBy(p=>p.Opcode==356?0:1))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projected.Opcode,packet.Sequence,
                        projected.Body,compressed:projected.Opcode==356),token);
            }
            return new("LocalPastQuests"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class ArrivalProjection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await entry.HandleAsync(packet,context,token);
            var after=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is not ("LocalEntryPositionSaved" or "LocalEntryMotionSaved" or "LocalEntryTownAreaChanged" or "LocalEntryRoomReturned")
                ||before?.Selected is not {} prior||after?.Selected is not {} current
                ||before.OwnerGuid!=after.OwnerGuid||before.Epoch!=after.Epoch||prior.Id!=current.Id)return result;
            foreach(var quest in LocalQuestTownRange.Eligible(current,module._quests))
            {
                var active=current.Gameplay.Quests.Active[quest.Id];
                if(!LocalQuestTownRange.HasArrival(active,quest)
                    ||prior.Gameplay.Quests.Active.TryGetValue(quest.Id,out var old)&&LocalQuestTownRange.HasArrival(old,quest))continue;
                // Native CMD33 applies a single active remaining value and opens
                // the range completion path. Publish once, after the motion COMMIT.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,
                    LocalQuestsPackets.Triggered(quest.Id,0)),token);
                await context.RecordResultAsync("LocalQuestTownRangeArrived",System.Text.Json.JsonSerializer.Serialize(new
                    {QuestId=quest.Id,current.Town,current.Area,current.X,current.Y,current.Revision,SourceOpcode=packet.Opcode,ClientUI="NOT_OBSERVED"}));
            }
            return result;
        }
    }
    private sealed class Projection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await entry.HandleAsync(packet,context,token);
            // Each supported channel rebuilds the native task book. Publish the
            // existing completed flags so client-side entry checks see the same facts.
            if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryDuelLoading" or "LocalEntryOculusLoading" && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await module.ProjectAsync(context,packet.Sequence,character,assets,token);
            return result;
        }
    }
    private sealed class Handler(LocalQuestsModule module) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;
            if(packet.Opcode==31)command=new LocalQuestAcceptCommand(LocalQuestsPackets.ReadId(packet.Body,31));
            else if(packet.Opcode==32)command=new LocalQuestAbandonCommand(LocalQuestsPackets.ReadId(packet.Body,32));
            else if(packet.Opcode==33){var dto=LocalQuestsPackets.ReadTrigger(packet.Body);command=new LocalQuestTriggerCommand(dto.Id,dto.Trigger,dto.Increment){HasExplicitTrigger=dto.HasExplicitTrigger};}
            else{var dto=LocalQuestsPackets.ReadComplete(packet.Body);command=new LocalQuestCompleteCommand(dto.Id,dto.Selection,dto.Multiplier,dto.Tail);}
            var result=await context.Session.SubmitAsync(command,token);var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Unexpected quest owner result");
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon=run is {Phase:LocalDungeonPhase.Ready}&&run.Current(outcome.Account);
            var progress=outcome.Account.Selected?.Gameplay.Progression;
            await context.RecordResultAsync("LocalQuests"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.QuestId,outcome.Reason,outcome.Error,outcome.Remaining,outcome.ExperienceAward,QuestReply=outcome.QuestReply.ToString(),
                Revision=outcome.Account.Selected?.Revision,Level=outcome.Account.Selected?.Level,
                TotalExperience=progress?.Experience,Sp=progress?.Sp,Tp=progress?.Tp,
                RunId=run?.RunId,DungeonPhase=run?.Phase.ToString(),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Quest account lease lost");
            if(outcome.QuestReply==LocalQuestReply.Suppressed)
                return new(packet.Opcode==33?"LocalQuestsTriggerReplaySuppressed":"LocalQuestsAcceptReplaySuppressed",outcome.Reason);
            var awakening=packet.Opcode==34&&outcome.Result==LocalGameplayStatus.Completed
                ?module._quests.Get(outcome.QuestId)?.AwakeningAward:null;
            byte[] body=outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure?LocalQuestsPackets.Rejected(outcome.Error)
                :packet.Opcode switch {31=>LocalQuestsPackets.Accepted(outcome.QuestId,outcome.Remaining,
                    LocalQuestAcceptanceItems.Project(module._quests.Get(outcome.QuestId)??throw new ProtocolException("Accepted quest is absent"),
                        outcome.Assets??throw new ProtocolException("Accepted quest assets are absent"))
                        .Select(i=>new LocalQuestAcceptItemWire(i.Slot,i.Template,i.Count)).ToArray()),32=>LocalQuestsPackets.Abandoned(outcome.QuestId),
                    33=>LocalQuestsPackets.Triggered(outcome.QuestId,outcome.Remaining),
                    34 when awakening is not null=>LocalQuestsPackets.AwakeningCompleted(outcome.QuestId,outcome.ExperienceAward,awakening.Stage,
                        outcome.Account.Selected!.Gameplay.Skills.Select(row=>new LocalSkillWireRow(row.Slot,row.Id,row.Level)).ToArray()),
                    34 when module._quests.Get(outcome.QuestId) is {Id:2674,Kind:LocalQuestKind.DuelTraining,TpAward:2}=>LocalQuestsPackets.TrainingCompleted(outcome.QuestId,outcome.ExperienceAward),
                    34=>LocalQuestsPackets.Completed(outcome.QuestId,outcome.ExperienceAward),_=>throw new ProtocolException("Unregistered quest opcode")};
            if(awakening is not null)
            {
                // ACK34 kind2 reads the current player grow, then applies two skill
                // presets. Publish committed grow and SP/TP before this consumer runs.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!))),token);
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            if(outcome.QuestReply==LocalQuestReply.FullProjection && outcome.Assets is {} assets&&outcome.Result is not (LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure))
            {
                await module.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,assets,token);
                if(outcome.Result==LocalGameplayStatus.Accepted&&module._quests.Get(outcome.QuestId) is {AcceptItems.IsEmpty:false})
                    await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                if(outcome.Result==LocalGameplayStatus.Completed)
                {
                    if(inDungeon)
                    {
                        var character=outcome.Account.Selected!;var growth=character.Gameplay.Progression;
                        // Native NOTI37 applies cumulative EXP, level and SP/TP
                        // without rebuilding an actor or skill table in the room.
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,37,packet.Sequence,
                            LocalDungeonPackets.Loaded(character.Level,growth.Experience,growth.Sp,growth.Tp)),token);
                    }
                    else if(awakening is null)
                    {
                        await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!))),token);
                    }
                    // The assets module owns complete bag/worn/wallet projections.
                    await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                }
            }
            return new("LocalQuests"+outcome.Result,outcome.Reason);
        }
    }
    public async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,LocalAssetsSnapshot assets,CancellationToken token)
    {
        bool inDungeon=context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        foreach(var packet in ProjectionPackets(character,assets,_quests,inDungeon))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,sequence,packet.Body,compressed:packet.Opcode==356),token);
    }
    public static (ushort Opcode,byte[] Body)[] ProjectionPackets(LocalCharacter character,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,bool inDungeon=false)
    {
        var active=character.Gameplay.Quests.Active.Keys.Order().Select(id=>new LocalActiveQuestWire(id,LocalQuestsRules.Remaining(character,assets,
            quests.Get(id)??throw new ProtocolException("Persisted quest definition is unavailable"),quests,inDungeon))).ToArray();
        var ordinary=quests.All.Where(q=>character.Gameplay.Quests.Active.ContainsKey(q.Id)||LocalQuestsRules.AcceptanceIssue(character,q,quests) is null).Select(q=>q.Id);
        var equipment=quests is ILocalQuestTicketCatalog tickets?LocalQuestTicketRules.EquipmentSlotCandidates(character,tickets):[];
        var dpl=quests is ILocalQuestTicketCatalog dplQuests?LocalQuestTicketRules.DplCandidates(character,dplQuests):[];
        ushort[] available=ordinary.Concat(equipment).Concat(dpl).Distinct().Order().ToArray();
        return [(561,LocalQuestsPackets.Active(active)),(21,LocalQuestsPackets.Available(character.Level,available)),
            (356,LocalQuestsPackets.Cleared(character.Gameplay.Quests.Cleared))];
    }
}
