using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalGmAuditInput(string Source,string Version,string Account,Guid Owner,long Epoch,
    ushort Character,Guid OperationId,string Text,LocalGmRequest Request,string ResourceHash,LocalGmGrantIntent? Grant);
public sealed record LocalGmGrantIntent(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes);
public sealed record LocalGmAuditResult(LocalGmStatus Status,uint Id,uint Count,LocalActiveQuest? Active=null,byte Cleared=0);
// 网页 GM 操作只作用于本次会话命令，不更改玩家的聊天指令权限。
public sealed record LocalGmWebCommand(SessionCommand Intent) : SessionCommand;
public sealed record LocalGmResetSkillsCommand(string Account,ushort Character,long Revision) : SessionCommand;
public enum LocalGmWebQuestAction { Accept,Complete,Abandon,Uncomplete,Ready }
public sealed record LocalGmSelection(Guid Owner,string Account,ushort Character,long Epoch,long? SelectionGeneration)
{
    public bool Matches(Guid owner,SessionSnapshot snapshot)=>owner==Owner&&snapshot.Active
        &&snapshot.Get<LocalAccountSnapshot>() is {} current&&LocalEntryRules.Owns(current,owner,Account)
        &&current.Epoch==Epoch&&current.Selected?.Id==Character
        &&snapshot.Get<LocalChannelState>()?.SelectionGeneration==SelectionGeneration;
}
public sealed record LocalGmWebQuestCommand(LocalGmSelection Target,LocalGmWebQuestAction Action,ushort QuestId,Guid OperationId)
    : SessionCommand;

/// <summary>GM intents use the existing session owner and shared prepared asset transaction.
/// OperationId identifies one accepted server intent and its audit; another typed //item is a new grant.</summary>
public sealed class LocalGmExecutor(ILocalAssetsStore store,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items,
    LocalGmPolicy playerPolicy,ICommandExecutor inner,Func<uint,LocalGiftSpecialProduct?>? specialItems=null,
    Func<uint,LocalGmApcDefinition?>? apcs=null,bool delegatedCombat=false,Func<DateTimeOffset>? clock=null,
    ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null) : ICommandExecutor
{
    public ILocalSelfLoopStore? SelfLoop {get;init;}
    public const string Source="GameMaster",Version="AuthorizedLocalGm/v1";
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var policy=playerPolicy;
        if(command is LocalGmWebCommand webCommand)
        {
            command=webCommand.Intent;
            policy=new LocalGmPolicy([LocalAccountSnapshot.LocalAccount,LocalAccountContext.Current]);
        }
        if(command is LocalGmWebQuestCommand editQuest)
        {
            // The owner may have selected another character while the web request was queued.
            var target=editQuest.Target;
            if(!target.Matches(context.SessionId,context.Snapshot))
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.LeaseLost,
                    context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId),null,
                    Reason:"目标角色会话已变化，请刷新角色列表。"));
            command=editQuest.Action switch
            {
                LocalGmWebQuestAction.Accept=>new LocalGmCommand($"//quest {editQuest.QuestId}",editQuest.OperationId.ToString("N")),
                LocalGmWebQuestAction.Ready=>editQuest,
                LocalGmWebQuestAction.Complete=>new LocalGmCommand($"//questclear2 {editQuest.QuestId}",editQuest.OperationId.ToString("N")),
                LocalGmWebQuestAction.Abandon=>new LocalQuestAbandonCommand(editQuest.QuestId),
                LocalGmWebQuestAction.Uncomplete=>new LocalGmQuestUncompleteCommand(target.Account,target.Character,editQuest.QuestId,
                    editQuest.OperationId,"网页 GM 取消任务完成"),
                _=>throw new InvalidDataException("未知的 GM 任务操作。")
            };
        }
        if(command is LocalGmResetSkillsCommand reset)
        {
            var owner=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
            CommandEffect Reject(LocalGmStatus status,string reason)=>new("LocalGm",
                new LocalGmOutcome(status,owner,context.Snapshot.Get<LocalAssetsSnapshot>(),LocalGmOperation.ResetSkills,Reason:reason));
            if(!LocalEntryRules.Owns(owner,context.SessionId,reset.Account))
                return Reject(LocalGmStatus.LeaseLost,"角色会话已切换，请刷新后再操作。");
            if(!policy.CanUse(reset.Account))return Reject(LocalGmStatus.Forbidden,"当前账号未获 GM 权限。");
            if(owner.Selected is not {Gameplay.Initialized:true} target||target.Id!=reset.Character||target.Revision!=reset.Revision)
                return Reject(LocalGmStatus.Rejected,"目标角色或技能页数据已变化，请刷新后再操作。");
            if(owner.Phase!=LocalEntryPhase.TownReady||LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>())
                ||!LocalAssetsRules.CanMove(owner,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Reject(LocalGmStatus.Rejected,"请用目标角色进入普通城镇后再洗点。");
            // Resolve the active ordinary page once, in the same owner turn as the reset.
            return await inner.ExecuteAsync(new LocalSkillResetCommand(target.Gameplay.SkillStyles?.Active??0,0),context,token);
        }
        // 自循环商店是玩家功能，不看 GM 权限；价格和限购由它自己的库决定。
        if(command is LocalSelfLoopCommand exchange)
            return await LocalSelfLoopExecution.ExecuteAsync(store,SelfLoop,items,specialItems,exchange,context,token);
        if(command is LocalPickupRewardCommand pickupReward)
            return await LocalPickupRewardExecution.ExecuteAsync(store,items,pickupReward,context,token);
        if(command is LocalGmLiveEditCommand live)
            return await LocalGmLiveEdits.ExecuteAsync(policy,live,context,token);
        if(command is LocalGmItemCommand edit)
            return await LocalGmItemRules.OnlineAsync(store,policy,edit,context,token);
        if(command is LocalGmAuctionCommand auction)
            return await LocalGmItemRules.OnlineAsync(store,policy,auction.Account,auction.Character,context,
                (storage,current,held)=>LocalGmAuction.ExecuteAsync(storage,null,current,held,auction,token),token);
        if(command is LocalGmCargoCommand cargo)
            return await LocalGmItemRules.OnlineAsync(store,policy,cargo.Account,cargo.Character,context,
                (storage,current,held)=>LocalGmCargoRules.ExecuteAsync(storage,null,current,held,cargo,token),token);
        if(command is LocalGmMainQuestCommand main)
            return await LocalGmItemRules.OnlineAsync(store,policy,main.Account,main.Character,context,
                (storage,current,held)=>LocalGmMainQuests.ExecuteAsync(storage,null,current,held,quests,main,token),token);
        if(command is LocalGmWebValueCommand web)
            return await LocalGmWebValues.ExecuteAsync(store,policy,progression,skills,quests,web,context,token);
        if(command is LocalGmWisdomSupplyCommand supply)
            return await LocalGmWisdomSupplyExecution.ExecuteAsync(store,policy,items,supply,context,token);
        if(command is LocalGmWalletGrantCommand wallet)
            return await LocalGmWalletExecution.ExecuteAsync(store,policy,wallet,context,token);
        if(command is LocalGmWalletDecreaseCommand decrease)
            return await LocalGmWalletDecreaseExecution.ExecuteAsync(store,policy,decrease,context,token);
        if(command is LocalGiftMailCommand giftMail)
            return await LocalGiftMailExecution.ExecuteAsync(store,items,giftMail,context,token);
        if(command is LocalGmWebMailCommand webMail)
            return await LocalGmMailExecution.ExecuteAsync(store,policy,items,webMail.Intent,context,token,webOperator:true);
        if(command is LocalGmMailGrantCommand mail)
            return await LocalGmMailExecution.ExecuteAsync(store,policy,items,mail,context,token);
        if(command is LocalGmCeraGrantCommand cera)
            return await LocalGmCeraExecution.ExecuteAsync(store,policy,cera,context,token);
        if(command is LocalGmLevelGrantCommand or LocalGmExperienceGrantCommand or LocalGmSetSpCommand or LocalGmSetTpCommand
            or LocalGmResetFatigueCommand)
            return await LocalGmProgressionExecution.ExecuteAsync(store,policy,progression,skills,command,context,token);
        if(command is LocalGmQuestUncompleteCommand uncomplete)
            return await LocalGmQuestUncompleteExecution.ExecuteAsync(store,policy,quests,uncomplete,context,token);
        if(command is not (LocalGmCommand or LocalGmKillPlanCommand or LocalGmKillActorCommand or LocalGmWebQuestCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        LocalGmRequest? request=null;
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGm",
            new LocalGmOutcome(status,account,assets,request?.Operation??LocalGmOperation.Kill,request?.Id??0,request?.Count??0,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalGmStatus.LeaseLost);
        if(!policy.CanUse(account.Account))return Result(LocalGmStatus.Forbidden,"Account is not authorized for GM commands");
        if(account.Selected is not {Gameplay.Initialized:true} character)return Result(LocalGmStatus.Rejected,"No initialized selected character");
        if(command is LocalGmWebQuestCommand ready)
        {
            // 复用 GM 的事务和操作回执，不开放同名聊天命令。
            request=new(LocalGmOperation.QuestReady,ready.QuestId);
            command=new LocalGmCommand($"quest.ready {ready.QuestId}",ready.OperationId.ToString("N"));
        }
        else if(command is LocalGmCommand text&&!LocalGmParser.TryParse(text.Text,out request,out string? issue))return Result(LocalGmStatus.Rejected,issue);
        bool kill=command is LocalGmKillPlanCommand or LocalGmKillActorCommand||request?.Operation==LocalGmOperation.Kill;
        bool apc=request?.Operation==LocalGmOperation.Apc;
        var run=context.Snapshot.Get<LocalDungeonState>();
        var recovery=context.Snapshot.Get<LocalTownRecovery>();
        if(kill||apc)
        {
            if(kill)request=new(LocalGmOperation.Kill);
            if(run is not {Phase:LocalDungeonPhase.Ready,Definition:not null,Room:not null}||!run.Current(account)
                ||run.RunId==Guid.Empty||run.Death is not null||character.Gameplay.Progression.Hp==0
                ||!run.InitializedRooms.Contains((run.Room.X,run.Room.Y))||recovery?.Current(account)==true
                ||context.Snapshot.Get<LocalDungeonSettlementState>()?.Current(account,run)==true)
                return Result(LocalGmStatus.Rejected,"请在副本房间加载完成且角色存活时使用此命令");
            if(apc&&(!delegatedCombat||run.InCinematicLayer))return Result(LocalGmStatus.Rejected,"APC召唤需要开启本地战斗委托，且不能在剧情层使用");
        }
        else if(run is {Phase:not LocalDungeonPhase.Idle}&&!run.Current(account)
            ||!LocalAssetsRules.CanMove(account,run,recovery))return Result(LocalGmStatus.Rejected,"GM item and quest commands require a ready town");
        try
        {
            // ReadAssets rechecks durable owner, epoch, selected character and revision even for a no-op or plan.
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(apc)return new("LocalGm",LocalGmApcRules.Spawn(account,assets,run!,context.Snapshot.Get<LocalDungeonActorSpace>(),request!,apcs?.Invoke(request!.Id)));
            if(kill)
            {
                ushort first=LocalDungeonNavigation.ActorBase(run!);
                if(run!.DungeonCleared&&run.Room!.Monsters.Select((_,i)=>checked((ushort)(first+i))).Any(a=>!run.DeadActors.Contains(a)))
                    return Result(LocalGmStatus.Rejected,"The cleared run's death and reward facts are already frozen");
                if(command is LocalGmKillActorCommand actor)
                {
                    int index=actor.Actor-first;
                    if(actor.RunId!=run!.RunId||index<0||index>=run.Room!.Monsters.Length||run.DeadActors.Contains(actor.Actor))
                        return Result(LocalGmStatus.Rejected,"GM kill actor no longer belongs to this live room");
                    byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor.Actor);
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character.Id);
                    // The private marker can only be created in Game after the GM policy and owner fence.
                    return await inner.ExecuteAsync(new LocalDungeonDeathCommand(actor.Actor,character.Id,body.ToImmutableArray())
                        {GmAuthorized=true},context,token);
                }
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.KillPlanned,account,assets,LocalGmOperation.Kill)
                {KillRunId=run!.RunId,KillActors=run.Room!.Monsters.Select((monster,i)=>(monster,i))
                    .OrderBy(row=>row.monster.BlocksRoom).Select(row=>checked((ushort)(first+row.i)))
                    .Where(a=>!run.DeadActors.Contains(a)).ToImmutableArray()});
            }
            var intent=(LocalGmCommand)command;
            if(!Guid.TryParse(intent.OperationId,out Guid operationId)||operationId==Guid.Empty)
                return Result(LocalGmStatus.Rejected,"GM command has no server intent identity");
            string key=$"gm:{operationId:N}";
            LocalAssetGrant? grant=null;LocalQuestDefinition? quest=null;string resourceHash;
            if(request!.Operation==LocalGmOperation.Item)
            {
                if(items(request.Id) is null && specialItems?.Invoke(request.Id) is {} special)
                    return await LocalGmSpecialExecution.ExecuteAsync(store,account,assets,intent,operationId,request,special,token);
                var template=items(request.Id)??throw new InvalidDataException("Unknown or unsupported prepared item template");
                if(template.TemplateId!=request.Id||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Prepared item template is invalid");
                byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"gm:{operationId:N}:{request.Id}:{template.ResourceHash}"));
                uint quality=template.Kind==LocalItemKind.Stackable?0:1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
                // The committed audit owns relative deadlines and quality. Replaying an
                // intent must neither reroll them nor extend their lifetime (even after expiry).
                if(assets.Receipts.TryGetValue(key,out var committed))
                {
                    var saved=JsonSerializer.Deserialize<LocalGmAuditInput>(committed.Input)?.Grant
                        ??throw new InvalidDataException("GM item audit has no frozen grant");
                    grant=new(template,request.Count,saved.Attributes);
                }
                else grant=template.PvfGiftItem || template.CashPackage || template.CashPackageReward
                    ?LocalGiftBoxRules.Grant(template,request.Count,(clock??(()=>DateTimeOffset.UtcNow))(),quality)
                    :new(template,request.Count,new(quality,template.MaximumDurability));resourceHash=template.ResourceHash;
            }
            else
            {
                quest=quests.Get(checked((ushort)request.Id))??throw new InvalidDataException("Unknown quest");
                if(quest.Id!=request.Id)throw new InvalidDataException("Prepared quest identity differs from the requested task");
                LocalGmQuestRules.RequireBranch(character,quest);resourceHash=quest.Hash;
            }
            string input=JsonSerializer.Serialize(new LocalGmAuditInput(Source,Version,account.Account,account.OwnerGuid,account.Epoch,
                character.Id,operationId,intent.Text,request,resourceHash,grant is null?null:new(grant.Template,grant.Count,grant.Attributes)));
            if(assets.Receipts.TryGetValue(key,out var prior))
            {
                if(prior.Key!=key||prior.Input!=input||prior.Revision<=0||prior.Revision>assets.Revision)
                    throw new InvalidDataException("GM intent conflicts with its committed complete input");
                LocalGmStatus expected=request.Operation switch {LocalGmOperation.Item or LocalGmOperation.QuestReady=>LocalGmStatus.Granted,
                    LocalGmOperation.Quest=>LocalGmStatus.QuestAccepted,_=>LocalGmStatus.QuestCleared};
                var expectedResult=new LocalGmAuditResult(expected,request.Id,request.Count,
                    request.Operation==LocalGmOperation.Quest?LocalQuestsRules.InitialActive(quest!):null,
                    request.Operation==LocalGmOperation.QuestClear2?(byte)1:(byte)0);
                if(prior.Result!=JsonSerializer.Serialize(expectedResult)||prior.Grants.IsDefault
                    ||request.Operation!=LocalGmOperation.Item&&!prior.Grants.IsEmpty
                    ||request.Operation==LocalGmOperation.Item&&(prior.Grants.Any(g=>g.InstanceId==Guid.Empty||g.TemplateId!=request.Id
                        ||g.Granted==0||g.Location!=(grant!.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(grant.Template))
                        ||!(grant.Template.AccountCommonInventory?g.Slot<LocalItemRules.CommonInventorySlotCount:LocalSharedMaterialRules.GrantSlot(grant.Template,g.Slot)))
                        ||prior.Grants.Select(g=>g.InstanceId).Distinct().Count()!=prior.Grants.Length
                        ||prior.Grants.Aggregate(0UL,(sum,g)=>checked(sum+g.Granted))!=request.Count))
                    throw new InvalidDataException("GM audit result differs from the committed intent");
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Replay,account,assets,request.Operation,request.Id,request.Count)
                    {Grants=prior.Grants});
            }
            var nextCharacter=character;LocalGmStatus status;LocalActiveQuest? active=null;byte cleared=0;
            if(request.Operation==LocalGmOperation.Item)status=LocalGmStatus.Granted;
            else if(request.Operation==LocalGmOperation.QuestReady)
            {
                nextCharacter=LocalGmQuestRules.Ready(character,quest!,assets);status=LocalGmStatus.Granted;
            }
            else if(request.Operation==LocalGmOperation.Quest)
            {
                nextCharacter=LocalGmQuestRules.Accept(character,quest!,quests);status=LocalGmStatus.QuestAccepted;
                active=nextCharacter.Gameplay.Quests.Active.GetValueOrDefault(quest!.Id);
            }
            else
            {
                nextCharacter=LocalGmQuestRules.Clear(character,quest!);status=LocalGmStatus.QuestCleared;
                cleared=nextCharacter.Gameplay.Quests.Cleared[quest!.Id];
            }
            if(ReferenceEquals(nextCharacter,character)&&request.Operation!=LocalGmOperation.Item)
                return new("LocalGm",new LocalGmOutcome(LocalGmStatus.Unchanged,account,assets,request.Operation,request.Id,request.Count));
            string result=JsonSerializer.Serialize(new LocalGmAuditResult(status,request.Id,request.Count,active,cleared));
            var planned=LocalAssetMutations.PlanChange(account,assets,[],grant is null?[]:[grant],new(),new(key,input,result),nextCharacter);
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,planned);
                var next=write.ProposedAccount;var committed=write.ProposedAssets;
                var replay=request.Operation==LocalGmOperation.Item?null:LocalQuestAcceptReplay.For(next,context.Snapshot.Get<LocalQuestAcceptReplay>()).Forget(quest!.Id);
                var success=new CommandEffect("LocalGm",new LocalGmOutcome(status,next,committed,request.Operation,request.Id,request.Count,Apply:true)
                    {Grants=committed.Receipts[key].Grants,QuestReplay=replay});
                return new("LocalGm",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalGmStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalGmStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalGmStatus.Rejected,ex.Message);}
        catch(JsonException){return Result(LocalGmStatus.Rejected,"GM audit result is invalid");}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"GM value exceeds native limits");}
    }
}

public static class LocalGmQuestRules
{
    public static void RequireBranch(LocalCharacter character,LocalQuestDefinition quest)
    {
        if(quest.UnsupportedReason is {} unsupported)throw new InvalidDataException(unsupported);
        if(quest.Kind==LocalQuestKind.Unsupported)throw new InvalidDataException("Quest has no fully prepared character eligibility");
        if(!character.Gameplay.Initialized||quest.Id is 0 or >=30000||quest.Hash is not {Length:64}||!quest.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Quest has no valid prepared identity");
        if(quest.Job>=0&&quest.Job!=character.Job||quest.Grow>=0&&quest.Grow!=(character.Gameplay.Progression.GrowType&15)
            ||!quest.Targets.IsEmpty&&!quest.Targets.Any(t=>t.Matches(character))||quest.NonTargets.Any(t=>t.Matches(character)))
            throw new InvalidDataException("Quest character branch does not match");
    }
    public static LocalCharacter Accept(LocalCharacter character,LocalQuestDefinition quest,ILocalQuestCatalog catalog)
    {
        RequireBranch(character,quest);
        if(character.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id)!=0)throw new InvalidDataException("Quest is already cleared");
        // 先补前置，再检查是否已接取，旧 GM 留下的断链也能原地补齐。
        character=CompletePrerequisites(character,quest,catalog,[])
            ??throw new InvalidDataException($"任务 #{quest.Id} 没有适用的前置任务分支，未修改任务。");
        var state=character.Gameplay.Quests;
        if(state.Active.TryGetValue(quest.Id,out var existing)){LocalQuestsRules.ValidateActive(quest,existing);return character;}
        if(state.Active.Count>=20)throw new InvalidDataException("Active quest capacity is full");
        return character with {Gameplay=character.Gameplay with {Quests=state with {Active=state.Active.Add(quest.Id,LocalQuestsRules.InitialActive(quest))}}};
    }
    // 组间任选一组，组内全部完成。每个候选分支从原角色计算，只有完整的一条随接取事务保存。
    private static LocalCharacter? CompletePrerequisites(LocalCharacter character,LocalQuestDefinition quest,
        ILocalQuestCatalog catalog,HashSet<ushort> path)
    {
        if(quest.Required.IsEmpty||quest.Required.Any(group=>group.All(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)))
            return character;
        if(!path.Add(quest.Id))return null;
        try
        {
            foreach(var group in quest.Required)
            {
                var next=character;
                bool valid=true;
                foreach(ushort id in group)
                {
                    if(next.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0)continue;
                    if(catalog.Get(id) is not {} required||path.Contains(id)){valid=false;break;}
                    try{RequireBranch(next,required);}
                    catch(InvalidDataException){valid=false;break;}
                    if(CompletePrerequisites(next,required,catalog,path) is not {} ready){valid=false;break;}
                    next=Clear(ready,required);
                }
                if(valid)return next;
            }
            return null;
        }
        finally{path.Remove(quest.Id);}
    }
    public static LocalCharacter Ready(LocalCharacter character,LocalQuestDefinition quest,LocalAssetsSnapshot assets)
    {
        RequireBranch(character,quest);
        var state=character.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(quest.Id)!=0||!state.Active.TryGetValue(quest.Id,out var active))
            throw new InvalidDataException("只能将已接取、未完成的任务标记为可交。");
        LocalQuestsRules.ValidateActive(quest,active);
        if(quest.Kind==LocalQuestKind.Question&&active.Answer is null)
            throw new InvalidDataException("该任务有剧情分支，请先在游戏中选择答案。");
        if((!LocalDailyQuestRules.Supported(quest)||state.DailyDay!=0)
            &&assets.Receipts.ContainsKey(LocalDailyQuestRules.CompletionKey(character.Gameplay,quest)))
            throw new InvalidDataException("该任务已有领奖记录，不能重复领取。");
        if(active.GmReady)return character;
        return character with {Gameplay=character.Gameplay with {Quests=state with
            {Active=state.Active.SetItem(quest.Id,active with {GmReady=true})}}};
    }
    // Administrative clear flag only. It does not invent normal completion evidence or award EXP, materials, items or awakening.
    public static LocalCharacter Clear(LocalCharacter character,LocalQuestDefinition quest)
    {
        RequireBranch(character,quest);var state=character.Gameplay.Quests;
        if(state.Cleared.GetValueOrDefault(quest.Id)!=0)return character;
        return character with {Gameplay=character.Gameplay with {Quests=state with {Active=state.Active.Remove(quest.Id),Cleared=state.Cleared.SetItem(quest.Id,1)}}};
    }
}
