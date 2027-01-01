using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalQuestsModule(ILocalQuestCatalog quests,
    Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> assetsProjection,
    ILocalTownRoutes? towns=null,Func<uint,string?>? itemName=null)
{
    private readonly Func<uint,string?>? _itemName=itemName;
    private readonly ILocalTownRoutes? _towns=towns;
    private readonly ILocalQuestCatalog _quests=quests;
    private readonly Func<RouteContext,ushort,LocalAccountSnapshot,LocalAssetsSnapshot,CancellationToken,ValueTask> _assetsProjection=assetsProjection;
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes)
    {
        // Native frames are block-padded with trailing zeros. Probes keep the
        // transport from trimming a legitimate zero tail (for example the
        // ordinary quest-trigger callback and completion selection fields).
        BodyProbes.Register(31,new ParseBodyProbe(body=>LocalQuestsPackets.ReadId(body,31)));
        BodyProbes.Register(32,new ParseBodyProbe(body=>LocalQuestsPackets.ReadId(body,32)));
        BodyProbes.Register(33,new ParseBodyProbe(body=>
        {
            var callback=LocalQuestsPackets.ReadTrigger(body);
            // C33 的显式触发、零增量、零尾字节与短包前六字节重合。
            // 仅对目标实际支持的标记继续试七字节，普通短包仍按增量校验。
            if(body.Length==6&&callback.Increment!=0&&_quests.Get(callback.Id) is {} quest
                &&UsesExplicitTrigger(quest,callback.Increment))
                throw new ProtocolException("Quest callback requires the explicit trigger field");
        }));
        BodyProbes.Register(34,new ParseBodyProbe(body=>LocalQuestsPackets.ReadComplete(body)));
        BodyProbes.Register(1261,new ParseBodyProbe(body=>LocalEntryPackets.ReadEmptyRequest(body)));
        BodyProbes.Register(1422,new ParseBodyProbe(body=>LocalPastQuestsPackets.ReadPreview(body)));
        BodyProbes.Register(1449,new ParseBodyProbe(body=>LocalPastQuestsPackets.ReadComplete(body)));
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:31}
                ?new(route.Key,new Handler(this)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:19}
                ?new(route.Key,new PetProjection(this,route.Value)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Projection(this,route.Value)):route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:35 or 623 or 36 or 1418}
                ?new(route.Key,new ArrivalProjection(this,route.Value)):route;
        foreach(ushort op in new ushort[]{1409,1410,1411,1412,1413})
        {
            BodyProbes.Register(op,new ParseBodyProbe(body=>ReadProduction(op,0,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new ProductionHandler(this));
        }
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1261),new ManualHandler(this));
        foreach(ushort opcode in new ushort[]{32,33,34})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
        foreach(ushort opcode in new ushort[]{1422,1449})yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new PastHandler(this));
    }
    private static bool UsesExplicitTrigger(LocalQuestDefinition quest,byte value)=>quest.Kind switch
    {
        LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.UseItemAndMeetNpc=>value is 0x10 or 0x20,
        LocalQuestKind.MeetNpc=>quest.Id==LocalOperationHope.Quest&&value==0x10
            ||LocalQuestsRules.IsSideConversation(quest)&&value is 0x10 or 0x20,
        LocalQuestKind.HuntEnemy=>(value is 0x10 or 0x40)&&quest.Data.Length>=5&&quest.Data[3]==3,
        LocalQuestKind.DuelTraining=>(value is 0x10 or 0x20 or 0x40)&&LocalQuestDuelTraining.Supported(quest),
        _=>false
    };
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
                if(outcome.QuestItemsChanged)await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
            }
            return new("LocalPastQuests"+outcome.Result,outcome.Reason);
        }
    }
    // 穿脱宠物会改变可接列表。换成同种的另一只也会使原宠绑定的任务暂时不可交付。
    internal static bool PetOffersChanged(LocalCharacter prior,LocalCharacter current,ILocalQuestCatalog catalog)
    {
        static Guid? Worn(LocalCharacter c)=>c.Gameplay.SpecialAssets.Items
            .SingleOrDefault(x=>x.Location==3&&x.Slot==26)?.InstanceId;
        return Worn(prior)!=Worn(current)&&catalog.All.Any(q=>q.PetQuest!=null
            &&LocalPetQuestRules.Eligible(prior,q)!=LocalPetQuestRules.Eligible(current,q));
    }
    private sealed class PetProjection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await entry.HandleAsync(packet,context,token);
            var snapshot=context.Session.Snapshot;
            if(result.Outcome=="LocalSpecialAssetsMoved"&&before?.Selected is {} prior
                &&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} current} after
                &&before.OwnerGuid==after.OwnerGuid&&before.Epoch==after.Epoch&&prior.Id==current.Id
                &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                &&snapshot.Get<LocalAssetsSnapshot>() is {} assets&&assets.Current(after)
                &&PetOffersChanged(prior,current,module._quests))
                await module.ProjectAsync(context,packet.Sequence,current,assets,token);
            return result;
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
            // 城镇移动/回房时再补一次：隐藏子任务的完成按钮常常要等一次位置变更才恢复。
            if(after.Phase==LocalEntryPhase.TownReady&&context.Session.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle})
            {
                if(module._towns is {} routes&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets
                    &&assets.Owner==after.OwnerGuid&&assets.Epoch==after.Epoch&&assets.CharacterId==current.Id
                    &&NearbyHandIn(current,assets,module._quests,routes) is {} meeting)
                {
                    var progress=await context.Session.SubmitAsync(meeting,token);
                    if(progress.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Progressed,Remaining:0,
                            Account.Selected:{} updated,Assets:{} bag})
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,
                            LocalQuestsPackets.Triggered(meeting.Id,0)),token);
                        await module.ProjectAsync(context,packet.Sequence,updated,bag,token);
                        await context.RecordResultAsync("LocalQuestTownHandInMet",$"quest={meeting.Id}; town={current.Town}/{current.Area}");
                    }
                }
                await AutoCompleteSatisfiedDeliveryChildren(module,context,packet.Sequence,token);
            }
            return result;
        }
    }
    // 多件剧情材料已齐时，部分客户端没有交付菜单，也就没有 C33。靠近当前场景的目标
    // 只提交会面，扣物、对话和领奖仍需玩家提交 C34。
    internal static LocalQuestTriggerCommand? NearbyHandIn(LocalCharacter character,LocalAssetsSnapshot assets,
        ILocalQuestCatalog quests,ILocalTownRoutes towns)
    {
        foreach(var (id,active) in character.Gameplay.Quests.Active)
            if(!active.NpcMet&&!active.GmReady&&quests.Get(id) is {Materials.Length:>1} quest
                &&LocalQuestsRules.TownMaterialNpc(quest) is {} npc&&active.ObjectiveHash==quest.Hash
                &&LocalQuestsRules.AcceptanceIssue(character,quest,quests) is null&&towns.NearQuestNpc(character,npc)
                &&LocalQuestsRules.Remaining(character,assets,quest,quests)==512)
                return new(id,0x10,0){HasExplicitTrigger=true};
        return null;
    }
    // Delivery/clear-map children of a joint [quest clear] parent can finish their
    // server-owned objective without the client ever sending the hidden child's
    // completion. Complete the child and its parent together on town readiness
    // (3466/3475/3521/3525/3640 observed stuck at 0/1 or a dead 完成 button).
    private static async ValueTask AutoCompleteSatisfiedDeliveryChildren(LocalQuestsModule module,RouteContext context,
        ushort sequence,CancellationToken token)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if(account?.Selected is not {} character||assets is null)return;
        foreach(var quest in module._quests.All)
        {
            if(quest is not {Parent:not 0})continue;
            bool delivery=quest.Kind is LocalQuestKind.Seeking or LocalQuestKind.ClearMap;
            bool npcHandIn=quest.Kind==LocalQuestKind.SeekAndMeetNpc;
            // 3458→3472、3640→3687、3748→3767 的猎杀计数在副本内已提交，回城时
            // 客户端不会补交这个隐藏子任务；余量 0 时由服务端走原完成事务补交。
            bool huntResume=LocalQuestsRules.IsResumableHuntChild(quest);
            if(!delivery&&!npcHandIn&&!huntResume)continue;
            if(character.Gameplay.Quests.Active.GetValueOrDefault(quest.Id) is not {GmReady:false}
                ||character.Gameplay.Quests.Active.GetValueOrDefault(quest.Parent)?.GmReady==true
                ||module._quests.Get(quest.Parent) is not {Kind:LocalQuestKind.QuestClear,Subtype:2} parent)continue;
            // 副本内 NPC 交材料的末子(如3640→3688)：回城时目标已完成(NpcMet+材料持有)，
            // 客户端常常不会自己发完成请求，这里按同一完成事务补交并连父任务完成。
            if(npcHandIn&&!LocalQuestsRules.IsDungeonNpcHandInParent(parent,module._quests))continue;
            uint remaining;
            try{remaining=LocalQuestsRules.Remaining(character,assets,quest,module._quests);}
            catch(InvalidDataException){continue;}
            if(remaining!=0)continue;
            foreach(ushort id in new[]{quest.Id,parent.Id})
            {
                try
                {
                    var result=await context.Session.SubmitAsync(new LocalQuestCompleteCommand(id),token);
                    var outcome=result.Outcome as LocalGameplayOutcome;
                    if(outcome is null)break;
                    await context.RecordResultAsync("LocalQuestsTownAutoComplete"+outcome.Result,
                        $"quest={id}; reason={outcome.Reason}; UI=NOT_OBSERVED");
                    if(outcome.Result!=LocalGameplayStatus.Completed||outcome.Account.Selected is not {} nextCharacter
                        ||outcome.Assets is not {} nextAssets)break;
                    bool refresh=await BeginCappedRewardAsync(context,sequence,outcome,token);
                    var body=await CompletionAsync(context,sequence,outcome,token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,34,sequence,body),token);
                    await module.ProjectAsync(context,sequence,nextCharacter,nextAssets,token);
                    await module._assetsProjection(context,sequence,outcome.Account,nextAssets,token);
                    if(refresh)await SendAdventureAsync(context,sequence,nextCharacter,token);
                }
                catch(InvalidDataException error)
                {
                    await context.RecordResultAsync("LocalQuestsTownAutoCompleteRejected",
                        $"quest={id}; reason={error.Message}; UI=NOT_OBSERVED");
                    break;
                }
            }
            break;
        }
    }
    private sealed class Projection(LocalQuestsModule module,IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            var result=await entry.HandleAsync(packet,context,token);
            bool duelBinding=result.Outcome=="LocalEntryDuelReady"&&Serve100.Protocol.Native.NativeGameCodec.Enabled
                &&channel is {DuelActorBound:false};
            // Each supported channel rebuilds the native task book. Publish the
            // existing completed flags so client-side entry checks see the same facts.
            if((duelBinding||result.Outcome is "LocalEntryTownLoading" or "LocalEntryDuelLoading" or "LocalEntryOculusLoading") && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character}
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
            {
                await module.ProjectAsync(context,packet.Sequence,character,assets,token);
                if(!duelBinding&&character.Level>=55&&LocalEpicProduction.Read(character,assets,DateTimeOffset.UtcNow) is {} machine)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1346,packet.Sequence,
                        ProductionInfo(character.Id,machine)),token);
            }
            // Quest interactions require a READY town：在 Loading 阶段提交完成命令会被
            // "Quest interactions require a ready town" 拒掉（3466 实测），所以自动完成
            // 放到 TownReady 这一刻。
            if(result.Outcome=="LocalEntryTownReady")
                await AutoCompleteSatisfiedDeliveryChildren(module,context,packet.Sequence,token);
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
            else if(packet.Opcode==33){var dto=LocalQuestsPackets.ReadTrigger(packet.Body);command=new LocalQuestTriggerCommand(dto.Id,dto.Trigger,dto.Increment){HasExplicitTrigger=dto.HasExplicitTrigger,Sequence=packet.Sequence};}
            else{var dto=LocalQuestsPackets.ReadComplete(packet.Body);command=new LocalQuestCompleteCommand(dto.Id,dto.Selection,dto.Multiplier,dto.Tail);}
            return await ExecuteAsync(command,(packet.Opcode,packet.Sequence),context,token);
        }
        internal async ValueTask<RouteResult> ExecuteAsync(SessionCommand command,(ushort Opcode,ushort Sequence) packet,
            RouteContext context,CancellationToken token)
        {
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
                    34=>await CompletionAsync(context,packet.Sequence,outcome,token),_=>throw new ProtocolException("Unregistered quest opcode")};
            if(awakening is not null)
            {
                // ACK34 kind2 reads the current player grow, then applies two skill
                // presets. Publish committed grow and SP/TP before this consumer runs.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!))),token);
                await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
            }
            bool cappedReward=await BeginCappedRewardAsync(context,packet.Sequence,outcome,token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            if(packet.Opcode==31&&outcome.Result==LocalGameplayStatus.Accepted
                &&module._quests.Get(outcome.QuestId)?.Grade=="wedding")
                await SendTrialHint(context,packet.Sequence,"大司祭 · "+TrialHint(outcome.QuestId),token);
            if(packet.Opcode==34&&outcome.Result==LocalGameplayStatus.Rejected&&outcome.Assets is {} bag
                &&outcome.Account.Selected is {} owner&&owner.Gameplay.Quests.Active.ContainsKey(outcome.QuestId)
                &&module._quests.Get(outcome.QuestId) is {} daily)
            {
                var shortages=LocalQuestsRules.DailyShortages(bag,daily).Select(row=>
                    $"{module._itemName?.Invoke(row.Template)??$"物品 {row.Template}"} ×{row.Missing}"+(row.Locked>0?$"（背包中有 {row.Locked} 个已锁定）":"")).ToArray();
                if(shortages.Length!=0)
                {
                    string hint="日常交付 · 还需未锁定的"+string.Join("、",shortages)+"。";
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                        packet.Sequence,LocalServerNoticePackets.SystemLine(hint)),token);
                }
            }
            if(outcome.QuestReply==LocalQuestReply.FullProjection && outcome.Assets is {} assets&&outcome.Result is not (LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure))
            {
                await module.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,assets,token);
                if(outcome.QuestItemsChanged||outcome.Result==LocalGameplayStatus.Accepted&&module._quests.Get(outcome.QuestId) is {AcceptItems.IsEmpty:false})
                    await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                if(outcome.Result==LocalGameplayStatus.Completed)
                {
                    if(inDungeon&&!cappedReward)
                    {
                        // Native NOTI37 applies cumulative EXP, level and SP/TP
                        // without rebuilding an actor or skill table in the room.
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,37,packet.Sequence,
                            LocalActorProjection.Experience(context,outcome.Account.Selected!)),token);
                    }
                    else if(!inDungeon&&awakening is null)
                    {
                        await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,LocalActorProjection.Mode0(context,LocalEntryModule.View(outcome.Account.Selected!))),token);
                        if(LocalEquipmentSlotRules.IsTerminal(outcome.QuestId))
                            await ProjectEquipmentSlotsAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                    }
                    // The assets module owns complete bag/worn/wallet projections.
                    await module._assetsProjection(context,packet.Sequence,outcome.Account,assets,token);
                    if(outcome.SpecialRewards)
                        foreach(var projection in LocalSpecialAssetsModule.BuildProjection(outcome.Account.Selected!,assets,context.PetNames))
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
                }
            }
            if(cappedReward)await SendAdventureAsync(context,packet.Sequence,outcome.Account.Selected!,token);
            // 任务物件、电影或副本内交付都可能解除最后一道结算条件。先投影任务，再检查本局清场证据。
            if(inDungeon&&packet.Opcode is 33 or 34&&outcome.Result is LocalGameplayStatus.Progressed or LocalGameplayStatus.Completed
                &&run is {DungeonCleared:true,Definition:{} definition}
                &&(definition.QuestConnections.Contains(outcome.QuestId)
                    ||module._quests.Get(outcome.QuestId) is {Parent:>0} child&&definition.QuestConnections.Contains(child.Parent)))
                await LocalDungeonCombatModule.TryScriptedSettlementAsync(context,packet.Sequence,module._quests,token,packet.Opcode);
            return new("LocalQuests"+outcome.Result,outcome.Reason);
        }
    }
    private static async ValueTask<byte[]> CompletionAsync(RouteContext context,ushort sequence,LocalGameplayOutcome outcome,CancellationToken token)
    {
        if(LocalExpertJobRules.Route(outcome.QuestId) is {} expert&&expert.Start==outcome.QuestId)
        {
            var pages=LocalSkillsModule.ExpertPages(outcome.Account.Selected!);
            return LocalExpertJobPackets.Learned(outcome.QuestId,outcome.ExperienceAward,expert.Job,pages.First,pages.Second);
        }
        var gains=outcome.QuestWindowGains;
        var replaced=gains.Where(g=>g.Replaces).Select(g=>g.Slot).ToArray();
        if(replaced.Length>0)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,sequence,
                LocalAssetsPackets.OrdinaryBagDelta(null,[],replaced)),token);
        return LocalQuestsPackets.Completed(outcome.QuestId,outcome.ExperienceAward,gains.Select(g=>(g.Slot,g.Template,g.Count)).ToArray());
    }
    // The quest acknowledgement retains the earned amount. N37 independently
    // supplies the capped character counter and the new proficiency before it.
    private static async ValueTask<bool> BeginCappedRewardAsync(RouteContext context,ushort sequence,LocalGameplayOutcome outcome,CancellationToken token)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||context.Proficiency is null
            ||outcome is not {Result:LocalGameplayStatus.Completed,ExperienceCommitted:true,Account.Selected:{Level:LocalProgressionRules.MaximumLevel} actor})
            return false;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,37,sequence,
            LocalActorProjection.Experience(context,actor)),token);
        return true;
    }
    private static async ValueTask SendAdventureAsync(RouteContext context,ushort sequence,LocalCharacter character,CancellationToken token)
    {
        uint level=LocalAdventureModule.Level(context.Session);
        if(await LocalAdventureModule.AfterRewardAsync(context,character,token) is not {} body)return;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalAdventurePackets.ProgressOpcode,sequence,body),token);
        // 冒险团升级后本体四维跟着涨；副本里不重发，下次换场景时的角色信息包会带上。
        if(level!=0&&LocalAdventureModule.Level(context.Session)!=level)
            await ProjectEquipmentSlotsAsync(context,sequence,character,token);
    }
    // The native equipment window reads the mask in N2 mode 1, not the N342 flag table or the mode 0 appearance.
    internal static ValueTask ProjectEquipmentSlotsAsync(RouteContext context,ushort sequence,LocalCharacter character,CancellationToken token)
    {
        if(context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready})
            return ValueTask.CompletedTask;
        return context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,
            LocalActorProjection.Mode1(context,LocalEntryModule.View(character),true)),token);
    }
    public async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,LocalAssetsSnapshot assets,CancellationToken token)
    {
        bool inDungeon=context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        var channel=context.Session.Snapshot.Get<LocalChannelState>();
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        LocalStoryChapter[] chapters=account is null?[]:LocalStoryBooks.Read(account,character,_quests.StoryBookIds);
        var offered=account is null?character:LocalStoryBooks.ForOffers(character,chapters);
        foreach(var packet in ProjectWithNpcRefresh(offered,assets,_quests,inDungeon,channel))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,sequence,packet.Body,compressed:packet.Opcode==356),token);
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled&&account is not null)
            foreach(var packet in StoryPackets(chapters,character.Name))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,sequence,packet.Body),token);
    }
    internal static (ushort Opcode,byte[] Body)[] StoryPackets(LocalStoryChapter[] chapters,string reader)
        =>[(690,LocalQuestsPackets.StoryReading(chapters.Select(c=>(c.Quest,c.Completed)),reader)),
            (810,LocalQuestsPackets.StoryUnlocks(chapters.Select(c=>c.Quest)))];
    public static byte[] NativeCleared(LocalCharacter character,LocalChannelState? channel=null,ILocalQuestCatalog? quests=null)
    {
        var flags=LocalQuestDuelTraining.LobbyFlags(character,channel,LocalRaid.EntryFlags(character,forQuestBook:true));
        // GM 升降觉醒保留真实任务进度。只在 N342 按当前阶段投影下篇终点，
        // 不改上篇 6413（它还决定 SP 折扣）或已完成任务的原始计数。
        const ushort thirdAwakening=6423;
        if(character.Gameplay.Progression.GrowType>>4!=3)flags=flags.Remove(thirdAwakening);
        else if(!flags.ContainsKey(thirdAwakening))flags=flags.Add(thirdAwakening,1);
        // 老存档可能只存了主线。只读真实完成位，不能用选图或频道临时通行位触发场景。
        if(quests is ILocalPastQuestCatalog past)
            foreach(var parent in past.SceneParents)
                if(character.Gameplay.Quests.Cleared.GetValueOrDefault(parent.Id)!=0)
                    foreach(ushort flag in parent.SceneFlags)flags=flags.SetItem(flag,1);
        if(channel is null or {Kind:LocalChannelKind.Town}&&LocalQuestConversationScene.HiddenFlag(character,quests) is {} hidden)
            flags=flags.Remove(hidden);
        // 保留满级进城位图的覆盖范围，未交付的入口任务显式发 0。
        return LocalQuestsPackets.ClearedNative(flags,character.Level>=100?LocalRaid.OzmaFinalQuest+1:0);
    }

    private static (ushort Opcode,byte[] Body)[] ProjectWithNpcRefresh(LocalCharacter current,LocalAssetsSnapshot assets,
        ILocalQuestCatalog quests,bool inDungeon,LocalChannelState? channel)
    {
        var packets=ProjectionPackets(current,assets,quests,inDungeon,channel);
        // 清掉客户端缓存的旧 NPC 列表后，立即重发本角色的真实进行中任务。
        if(!inDungeon&&Serve100.Protocol.Native.NativeGameCodec.Enabled&&channel is null or {Kind:LocalChannelKind.Town}
            &&LocalQuestConversationScene.HiddenFlag(current,quests) is not null)
            return [(561,LocalQuestsPackets.Active([])),..packets];
        return packets;
    }
    // N24 按到场时的任务表生成 NPC。离开临时场景只需恢复 100 版完成位图。
    internal static (ushort Opcode,byte[] Body)[] ScenePackets(LocalCharacter? before,LocalCharacter current,
        LocalAssetsSnapshot? assets,LocalChannelState? channel,ILocalQuestCatalog? quests)
    {
        if(!Serve100.Protocol.Native.NativeGameCodec.Enabled||channel is {Kind:not LocalChannelKind.Town}||quests is null)return [];
        var previous=LocalQuestConversationScene.HiddenFlag(before,quests);
        var next=LocalQuestConversationScene.HiddenFlag(current,quests);
        if(previous==next)return [];
        if(next is not null&&assets?.CharacterId==current.Id)
            return ProjectWithNpcRefresh(current,assets,quests,false,channel);
        return [(342,NativeCleared(current,channel,quests))];
    }
    public static (ushort Opcode,byte[] Body)[] ProjectionPackets(LocalCharacter character,LocalAssetsSnapshot assets,ILocalQuestCatalog quests,bool inDungeon=false,
        LocalChannelState? channel=null)
    {
        var active=character.Gameplay.Quests.Active.Keys.Order().Select(id=>new LocalActiveQuestWire(id,LocalQuestsRules.Remaining(character,assets,
            quests.Get(id)??throw new ProtocolException("Persisted quest definition is unavailable"),quests,inDungeon))).ToArray();
        if(active.Length<20&&LocalGuildFestival.ActiveMission(character,DateTimeOffset.UtcNow) is {} festival)
            active=[..active,new(festival.Quest,1)];
        var ordinary=quests.All.Where(q=>character.Gameplay.Quests.Active.ContainsKey(q.Id)||LocalQuestsRules.AcceptanceIssue(character,q,quests) is null).Select(q=>q.Id);
        var equipment=quests is ILocalQuestTicketCatalog tickets?LocalQuestTicketRules.EquipmentSlotCandidates(character,tickets):[];
        var dpl=quests is ILocalQuestTicketCatalog dplQuests?LocalQuestTicketRules.DplCandidates(character,dplQuests):[];
        ushort[] available=ordinary.Concat(equipment).Concat(dpl).Distinct().Order().ToArray();
        return [(561,LocalQuestsPackets.Active(active)),(21,LocalQuestsPackets.Available(character.Level,available)),
            Serve100.Protocol.Native.NativeGameCodec.Enabled
                ?((ushort)342,NativeCleared(character,channel,quests))
                :((ushort)356,LocalQuestsPackets.Cleared(character.Gameplay.Quests.Cleared))];
    }
}
