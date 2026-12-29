using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalLostLandRequest(SessionCommand Action,LocalLostLandVisit? Visit=null,ushort Sequence=0):SessionCommand;
public sealed record LocalLostLandCountCommand:SessionCommand;
public sealed record LocalLostLandClockCommand:SessionCommand;
public sealed record LocalLostLandAssembleCommand(ushort Slot):SessionCommand;
public sealed record LocalLostLandSpawnCommand(LocalLostLandSpawn Request):SessionCommand;
public sealed record LocalLostLandReplay(Guid Owner,long Epoch,ushort Character,ushort Sequence,SessionCommand Action) : IModuleState;
public sealed record LocalLostLandOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalLostLandSession? Island=null,LocalDungeonState? Dungeon=null,string? Reason=null) : IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges {get;init;}=[];
    public LocalLostLandWave? Wave {get;init;}
    public LocalLostLandEffects? Effects {get;init;}
    public ImmutableArray<LocalLostLandGround> Drops {get;init;}=[];
    public LocalLostLandGround? Pickup {get;init;}
    public LocalAssetsSnapshot? Before {get;init;}
    public LocalEquipmentAssembly? EquipmentAssembly {get;init;}
    public LocalDrawingAssembly? DrawingAssembly {get;init;}
    public byte? Remaining {get;init;}
    public long MailId {get;init;}
    public string? Notice {get;init;}
}

// The ordinary run is a scene mirror for death/revival, repair and town return.
// Only this owner advances the island; it never calls ordinary boss settlement.
public sealed class LocalLostLandExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,
    Func<uint,LocalItemTemplate?> templates,LocalLostLandChest chests,ICommandExecutor inner,TimeProvider? time=null,Random? rng=null,
    Func<uint,LocalDrawingRecipe?>? drawingRecipe=null,Func<uint,string?>? drawingRejection=null) : ICommandExecutor
{
    private readonly TimeProvider clock=time??TimeProvider.System;
    private readonly Random random=rng??Random.Shared;

    private static LocalDungeonState Scene(LocalAccountSnapshot a,LocalLostLandRun run,LocalDungeonState? prior=null)
    {
        var room=run.Room;
        var definition=new LocalDungeonDefinition(LocalLostLandRun.Dungeon,25,0,9,0,room)
        {DisableClearReward=true,DisableDrops=true,DisableExperience=true};
        return new(a.OwnerGuid,a.Epoch,a.Selected!.Id,LocalDungeonPhase.Loading,-1,[LocalLostLandRun.Dungeon],definition,523124044)
        {
            Room=room,ActorFirst=run.ActorFirst,RunId=run.Visit.RunId,RequestedDungeon=LocalLostLandRun.Dungeon,
            RewardLevel=a.Selected.Level,DeathCycle=prior?.DeathCycle??0,Visited=(prior?.Visited??[]).Add((room.X,room.Y))
        };
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLostLandRequest request)return await inner.ExecuteAsync(command,context,token);
        var snapshot=context.Snapshot;
        var a=snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string why)=>new("LocalLostLand",new LocalLostLandOutcome("Rejected",a,Reason:why));
        if(!LocalEntryRules.Owns(a,context.SessionId)||a.Selected is not {} c)return Reject("No selected owner");
        var island=LocalLostLandSession.Current(snapshot);
        var dungeon=snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var channel=snapshot.Get<LocalChannelState>();
        // Normal town sync publishes readiness in the durable entry phase.
        // Only the special lobbies also set LocalChannelState.Ready.
        if(channel is {Kind:LocalChannelKind.Town})channel=channel with {Ready=a.Phase==LocalEntryPhase.TownReady};
        var action=request.Action;
        if(request.Visit!=island?.Run.Visit)return Reject("Stale island visit");
        var now=clock.GetUtcNow();
        bool inTown=channel is {Kind:LocalChannelKind.Town,Ready:true}&&a.Phase==LocalEntryPhase.TownReady
            &&snapshot.Get<LocalTownRecovery>()?.Current(a)!=true&&!dungeon.Current(a);
        if(action is not LocalLostLandCountCommand&&island is null&&!inTown
            &&!(action is LocalDungeonEnterCommand or LocalDungeonSelectCommand&&dungeon.Current(a)&&dungeon.Phase==LocalDungeonPhase.Selecting
                &&channel is {Kind:LocalChannelKind.Town,Ready:true}))return Reject("Not an available island scene");

        CommandEffect Publish(LocalLostLandOutcome result,LocalLostLandReplay? replay=null)
        {
            ImmutableArray<IModuleState> changes=result.Assets is {} items?[result.Account,items]:[];
            if(result.Island is {} land)changes=changes.Add(land);
            if(result.Effects is {} effects)changes=changes.Add(effects);
            if(result.Dungeon is {} scene)changes=changes.Add(scene);
            if(result.Status=="Entered")changes=changes.Add(LocalDungeonSettlementState.Empty).Add(LocalDungeonPendingConfirmationState.Empty);
            if(replay is not null)changes=changes.Add(replay);
            return new("LocalLostLand",result with {StateChanges=changes});
        }
        try
        {
            if(action is LocalLostLandClockCommand)
            {
                if(island is null||!island.Due)return Reject("Clock unchanged");
                var elapsed=island.Run.Time;
                bool warning=elapsed.MinutesLeft is 1 or 5&&elapsed.MinutesLeft!=island.Warning;
                bool canceled=island.Warp?.Deadline<=elapsed.ElapsedMs;
                string? message=elapsed.Expired?null:canceled?"遗忘之地 · 传送超时，已保留胶囊。":
                    warning||elapsed.Period!=island.Period?$"遗忘之地 · {(elapsed.Night?"夜晚":"白天")}，剩余 {elapsed.MinutesLeft} 分钟。":null;
                var tick=island with {Ended=elapsed.Expired,Period=elapsed.Period,Warning=warning?elapsed.MinutesLeft:island.Warning,
                    Warp=canceled||elapsed.Expired?null:island.Warp};
                return Publish(new(elapsed.Expired?"Expired":"Clock",a,Island:tick){Notice=message});
            }
            if(action is LocalDungeonPlayResultCommand)
            {
                if(island is not {Ended:true,Reported:false})return Reject("Not awaiting an island result");
                return Publish(new("Finished",a,Island:island with {Reported=true}));
            }
            if(island is not null&&action is not LocalLostLandCountCommand)
            {
                if(dungeon.Death is not null||c.Gameplay.Progression.Hp==0||island.Ended||island.Run.Time.Expired)
                    return Reject("Island run is not active");
                if(action is LocalDungeonEnterCommand {Dungeon:LocalLostLandRun.Dungeon}&&dungeon.Phase==LocalDungeonPhase.Loading
                    &&island.Run.Visit.Generation==1)return Publish(new("EntryReplay",a));
                if(action is LocalDungeonLoadedCommand)
                {
                    var loaded=island.Run.Load(a,island.Run.Visit);
                    return Publish(new(island.Run.Loaded?"LoadReplay":"Loaded",a,Island:island with {Run=loaded},
                        Dungeon:dungeon with {Phase=LocalDungeonPhase.Ready}));
                }
                if(!island.Run.Loaded||dungeon.Phase!=LocalDungeonPhase.Ready)return Reject("Awaiting room load");
                if(action is LocalLostLandSpawnCommand spawn)
                {
                    var (next,wave)=island.Run.Summon(a,island.Run.Visit,spawn.Request);
                    return Publish(new("Summoned",a,Island:island with {Run=next}){Wave=wave});
                }
            }

            var before=snapshot.Get<LocalAssetsSnapshot>();
            if(before is null||!before.Current(a))before=await store.ReadAssetsAsync(a,token);
            var replay=new LocalLostLandReplay(a.OwnerGuid,a.Epoch,c.Id,request.Sequence,action);
            if(action is LocalNpcBuyCommand or LocalPotionUseCommand or LocalLostLandAssembleCommand
                &&request.Sequence!=0&&snapshot.Get<LocalLostLandReplay>()==replay)return Reject("Request already applied");

            async ValueTask<CommandEffect> Save(LocalLostLandOutcome result,LocalCharacter character,
                LocalAssetsSnapshot plan,Guid? admission=null)
            {
                var write=result.EquipmentAssembly is {} upgrade
                    ?await store.PrepareEquipmentAssemblyAsync(a,before,plan,new(upgrade.Spent[0].Slot,drawingRecipe!,templates,now,upgrade.Roll),token)
                    :await store.PrepareGameplayChangeAsync(a,before,character,plan,token);
                try
                {
                    // Mail attachment UIDs are materialized by the store, not
                    // by the bag planner. Verify the same proof as mail delivery.
                    if(result.MailId>0)
                        LocalCommerceExecutor.ValidatePrepared(a,before,character,
                            LocalBattlePassGameplayProgress.Normalize(write,a,before,character,plan),write.ProposedAccount,write.ProposedAssets);
                    else LocalPreparedGameplayProof.Validate(write,a,before,character,plan);
                    var account=write.ProposedAccount;var assets=write.ProposedAssets;
                    if(admission is {} id)
                    {
                        var run=LocalLostLandAdmission.Open(account,assets,id,clock);
                        result=result with {Island=new(run),Dungeon=Scene(account,run)};
                    }
                    if(result.Status is "Entered" or "Ticket" or "Count")
                        result=result with {Remaining=LocalLostLandAdmission.Read(assets,now).Remaining};
                    var success=Publish(result with {Account=account,Assets=assets,Before=before},
                        action is LocalNpcBuyCommand or LocalPotionUseCommand or LocalLostLandAssembleCommand?replay:null);
                    return new("LocalLostLand",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("Island transaction rolled back")));
                }
                catch{write.Dispose();throw;}
            }
            switch(action)
            {
                case LocalLostLandCountCommand:
                {
                    if(c.Level<25)return Reject("Under level");
                    if(channel is {Kind:LocalChannelKind.Town,Ready:true}&&!dungeon.Current(a)
                        &&LocalLostLandChest.RetryMail(a,before,now) is {} mail)
                        return await Save(new("Count",a){MailId=mail.MailId},mail.Character,mail.Assets);
                    return Publish(new("Count",a,before){Remaining=LocalLostLandAdmission.Read(before,now).Remaining});
                }
                case LocalDungeonSelectCommand {Target:0 or LocalLostLandRun.Dungeon}
                    when island is null&&c is {Town:40,Area:0,Level:>=25}:
                    var selector=new LocalDungeonState(a.OwnerGuid,a.Epoch,c.Id,LocalDungeonPhase.Selecting,-1,[LocalLostLandRun.Dungeon]);
                    return Publish(new("Selector",a,Dungeon:selector){Remaining=LocalLostLandAdmission.Read(before,now).Remaining});
                case LocalDungeonEnterCommand {Dungeon:LocalLostLandRun.Dungeon,NormalOptions:true,Difficulty:0,ChallengeStage:0,PartySize:1}
                    when island is null&&channel is not null:
                {
                    Guid id=Guid.NewGuid();
                    var plan=LocalLostLandAdmission.PlanEntry(a,before,id,now,channel,true,random);
                    return await Save(new("Entered",a),c,plan,id);
                }
                case LocalDungeonMoveCommand move when island is not null:
                {
                    var (next,assets)=LocalLostLandItems.Move(a,before,island,move);
                    var result=new LocalLostLandOutcome("Moved",a,Island:next,Dungeon:Scene(a,next.Run,dungeon));
                    return ReferenceEquals(assets,before)?Publish(result):await Save(result,c,assets);
                }
                case LocalPotionUseCommand {List:0,NativeReference:>0,Reserved:0} use:
                {
                    var row=LocalLostLandItems.Source(before,use.TemplateId,use.Slot);
                    if(inTown&&(LocalLostLandItems.Ticket(use.TemplateId)||LocalLostLandEffects.Experience(use.TemplateId)))
                    {
                        var effects=(snapshot.Get<LocalLostLandEffects>()??LocalLostLandEffects.Empty).Use(a,use.TemplateId,now);
                        if(LocalLostLandEffects.Experience(use.TemplateId))
                        {
                            var debit=LocalAssetMutations.Consume(a,before,new LocalAssetDebit(row.InstanceId,1,row));
                            return await Save(new("Joann",a){Effects=effects,Notice="乔安药剂已生效：对应等级地下城的通关经验翻倍，共 5 次。"},c,debit);
                        }
                        var plan=LocalLostLandAdmission.PlanTicket(a,before,Guid.NewGuid(),now,use.Slot,row.InstanceId);
                        return await Save(new("Ticket",a){Effects=effects},c,plan);
                    }
                    if(island is null)return Reject("Island-only item");
                    var (next,assets)=LocalLostLandItems.Use(a,before,island,row);
                    return ReferenceEquals(assets,before)?Publish(new("WarpPending",a,Island:next),replay):
                        await Save(new("Used",a,Island:next),c,assets);
                }
                case LocalNpcBuyCommand buy:
                    return await Save(new("Bought",a),c,LocalLostLandShop.Plan(a,before,island?.Run,buy,templates));
                case LocalLostLandAssembleCommand drawing:
                {
                    if(before.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==drawing.Slot) is not {} paper)
                        return Reject("请确认所选设计图仍在背包中。");
                    if(drawingRecipe?.Invoke(paper.Template.TemplateId) is not {} recipe||recipe.Paper!=paper.Template.TemplateId)
                        return Reject(drawingRejection?.Invoke(paper.Template.TemplateId)??"请选择可直接制作的设计图。");
                    if(recipe.Source!=0)
                    {
                        var (assets,result)=LocalDrawingCraft.PlanEquipmentAssembly(a,before,island?.Run,drawing.Slot,recipe,templates,now);
                        return await Save(new(result.Success?"Assembled":"AssemblyFailed",a){EquipmentAssembly=result},
                            LocalDrawingMastery.Advance(c,recipe,result.Success),assets);
                    }
                    var (made,normal)=LocalDrawingCraft.Plan(a,before,island?.Run,drawing.Slot,recipe,templates,now);
                    return await Save(new(normal.Success?"Assembled":"AssemblyFailed",a){DrawingAssembly=normal},
                        LocalDrawingMastery.Advance(c,recipe,normal.Success),made);
                }
                case LocalQuestTriggerCommand talk:
                    var met=LocalLostLandQuests.Talk(a,before,island?.Run,talk,quests);
                    return await Save(new("Talked",a),met,before);
                case LocalDungeonDeathCommand death when island is not null:
                {
                    if(death.ActorKey>ushort.MaxValue||death.GmAuthorized)return Reject("Invalid island actor");
                    ushort actor=(ushort)death.ActorKey;
                    var run=island.Run;
                    if(LocalLostLandChest.Handles(actor))
                    {
                        var chest=chests.Plan(a,before,run,death,templates,now);
                        if(chest.Replay)return Publish(new("ChestReplay",a));
                        return await Save(new("Chest",a){MailId=chest.MailId,Notice=chest.Queued?"背包和邮箱已满，宝箱奖励已保存，回城后将再次尝试寄送。":
                            chest.MailId>0?"背包已满，遗忘之地宝箱奖励已寄往邮箱。":"遗忘之地宝箱奖励已放入背包。"},chest.Character,chest.Assets);
                    }
                    if(actor==LocalLostLandQuests.Captive)
                    {
                        if(!LocalLostLandQuests.ObjectReport(death.CompleteBody.AsSpan()))return Reject("Expected captive object");
                    }
                    else
                    {
                        if(!LocalDungeonCombatRules.BodyMatches(death))return Reject("Invalid island death body");
                        if(run.ActiveHunter==actor)
                            return Publish(new("Removed",a,Island:island with {Run=run.RemoveHunter(a,run.Visit,actor)}));
                        if(death.ReportedOwnerKey!=c.Id||!run.Living.ContainsKey(actor))return Reject("Unknown island kill");
                    }
                    var (killed,character,drop)=LocalLostLandQuests.Kill(a,before,run,actor,quests,templates);
                    uint code=actor==LocalLostLandQuests.Captive?actor:run.Living[actor].Code;
                    var (next,drops)=island.Roll(code,random);
                    var result=new LocalLostLandOutcome("Defeated",a,Island:next with {Run=killed},
                        Dungeon:dungeon with {DeadActors=dungeon.DeadActors.Add(actor)}){Drops=drops};
                    if(character==c&&drop.Grants.IsEmpty)return Publish(result);
                    var receipt=new LocalRewardReceipt(LocalLostLandQuests.Key(run,actor),JsonSerializer.Serialize(new {actor,code}),
                        JsonSerializer.Serialize(new {drop.Receipt}));
                    var plan=LocalAssetMutations.PlanChange(a,before,[],drop.Grants,new(),receipt,character);
                    return await Save(result,character,plan);
                }
                case LocalDungeonPickupCommand pickup when island is not null:
                {
                    if(!LocalDungeonDropRules.BodyMatches(pickup)||!island.Ground.TryGetValue(pickup.ObjectKey,out var row)
                        ||row.Visit!=island.Run.Visit||templates(row.Item) is not {Kind:LocalItemKind.Stackable} template
                        ||template.TemplateId!=row.Item)return Reject("Island drop unavailable");
                    string key=$"lost-land-pickup:v1:{row.Visit.RunId:N}:{row.Key}";
                    if(before.Receipts.ContainsKey(key))return Reject("Already collected");
                    var plan=LocalAssetMutations.PlanChange(a,before,[],[LocalGiftBoxRules.Grant(template,row.Quantity,now)],new(),
                        new(key,JsonSerializer.Serialize(row),"collected"));
                    return await Save(new("Picked",a,Island:island with {Ground=island.Ground.Remove(row.Key)}){Pickup=row},c,plan);
                }
                default:return Reject("Invalid island operation");
            }
        }
        catch(LocalEntryLeaseException){return Reject("Island owner changed");}
        catch(LocalEntryPersistenceException error){return Reject(error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
        catch(OverflowException){return Reject("Island value out of range");}
    }
}
