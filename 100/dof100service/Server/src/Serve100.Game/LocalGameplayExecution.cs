using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalGameplayStatus { Initialized, Unchanged, Learned, Slotted, Accepted, Abandoned, Progressed, Completed, Rejected, LeaseLost, PersistenceFailure, ClassChanged, SkillsReset, SkillCommandLocked, SkillStyleSwitched, SkillCommandsSaved, ComboChainsSaved, SkillSwitchesSaved }
public sealed record LocalGameplayOutcome(LocalGameplayStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalSkillTrainingPlan? Training=null,ushort QuestId=0,uint Remaining=0,uint ExperienceAward=0,ushort Error=7,string? Reason=null,bool Apply=false) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalQuestAcceptReplay? QuestReplay { get; init; }
    public bool QuestItemsChanged {get;init;}
    public ImmutableArray<LocalQuestWindowGain> QuestWindowGains {get;init;}=[];
    public LocalEpicProductionReply? Production {get;init;}
    public bool ExperienceCommitted {get;init;}
    // 奖励里有宠物或装扮，要重发对应的物品栏。
    public bool SpecialRewards {get;init;}
    public LocalDuelTrainingSkills? TrainingSkills {get;init;}
    public LocalDuelAutoAllocation? AutoAllocation {get;init;}
    public LocalQuestReply QuestReply { get; init; }=LocalQuestReply.FullProjection;
    private ImmutableArray<IModuleState> Changes=>Apply && Assets is not null
        ? TrainingSkills is {} training ? [Account,Assets,training] : QuestReplay is {} replay ? [Account,Assets,replay] : [Account,Assets] : [];
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&AutoAllocation is {} automatic?Changes.Add(automatic):Changes;
}
public sealed record LocalGameplayInitializeCommand : SessionCommand;
public sealed record LocalGameplayDayCommand(long Epoch,ushort Character,long Selection) : SessionCommand;
public sealed record LocalSkillTrainCommand(LocalSkillTrainingRequest Request) : SessionCommand;
public sealed record LocalSkillResetCommand(byte Tree,byte Action) : SessionCommand
{
    internal bool FromGm {get;init;}
}
public sealed record LocalSkillStyleSwitchCommand(byte Current) : SessionCommand;
public sealed record LocalSkillSlotCommand(byte Tree,byte Source,byte Destination,int ContextIndex=-1,byte Mode=0) : SessionCommand;
public sealed record LocalSkillCommandLockCommand(ImmutableArray<byte> Configuration) : SessionCommand;
public sealed record LocalSkillCommandSaveCommand(ImmutableArray<LocalSkillCommandUpdate> Entries) : SessionCommand;
public sealed record LocalSkillSwitchSaveCommand(ImmutableDictionary<ushort,bool> Switches) : SessionCommand;

public static class LocalGameplayInitialization
{
    internal static LocalGameplayProfile RepairComboSlots(byte job,LocalGameplayProfile profile,ILocalSkillCatalog catalog)
    {
        if(job!=9)return profile;
        var page=LocalComboSkills.Repair(profile.Skills,catalog);
        if(page!=profile.Skills)profile=profile with {Skills=page};
        if(profile.SkillStyles is {} style)
        {
            var other=LocalComboSkills.Repair(style.Other.Skills,catalog);
            if(other!=style.Other.Skills)profile=profile with {SkillStyles=style with {Other=style.Other with {Skills=other}}};
        }
        if(profile.DuelSkills is {} duel)
        {
            var pvp=LocalComboSkills.Repair(duel.Skills,catalog);
            if(pvp!=duel.Skills)profile=profile with {DuelSkills=duel with {Skills=pvp}};
        }
        return profile;
    }

    public static bool DayDue(LocalGameplayProfile profile,DateTimeOffset now,LocalAccountPremium premium)
    {
        long day=LocalProgressionRules.DayKey(now);
        var p=profile.Progression;
        return p.FatigueDay<day||profile.Quests.DailyDay>0&&profile.Quests.DailyDay<day
            ||LocalPremiumRules.DiamondFatigue(p,premium,now)!=p;
    }

    internal static LocalGameplayProfile RefreshDay(LocalGameplayProfile profile,ILocalQuestCatalog? quests,DateTimeOffset now,
        LocalAccountPremium premium)
    {
        var progress=LocalProgressionRules.RefreshFatigue(profile.Progression,now);
        progress=LocalPremiumRules.DiamondFatigue(progress,premium,now);
        if(progress!=profile.Progression)profile=profile with {Progression=progress};
        return quests is null?profile:LocalDailyQuestRules.Refresh(profile,quests,now);
    }

    // Explicit one-time local migration policy. Missing fields use level-one grants,
    // even for an old high-level character; no historical SP/items are awarded.
    public static LocalGameplayProfile Initialize(byte job,LocalCharacterStats saved,LocalGameplayProfile before,
        ILocalSkillCatalog skills,ILocalProgressionCatalog progression,DateTimeOffset now)
    {
        before=RepairComboSlots(job,before,skills);
        if(before.Initialized)return before;
        long Read(string name,long fallback)=>saved.Values.TryGetValue(name,out long value)?value:fallback;
        uint hpMax=checked((uint)saved.Get("hp_max")),mpMax=checked((uint)saved.Get("mp_max"));
        var state=new LocalProgressionState(checked((ulong)Read("exp",0)),checked((ushort)Read("sp",progression.SkillPointsAtLevel(1))),
            checked((ushort)Read("tp",0)),checked((byte)Read("grow_type",0)),checked((ushort)Read("fatigue",156)),
            checked((ushort)Read("fatigue_limit",156)),Read("fatigue_day",LocalProgressionRules.DayKey(now)),
            checked((uint)Read("hp",hpMax)),checked((uint)Read("mp",mpMax)));
        if(state.Hp>hpMax || state.Mp>mpMax || state.GrowType>0x3f || (state.GrowType&15)>5 || state.Fatigue>state.FatigueLimit || state.FatigueDay<0)
            throw new InvalidDataException("Saved gameplay fields exceed their supported limits");
        var learned=before.Skills.IsDefaultOrEmpty?skills.Initial(job):before.Skills;
        LocalSkillsRules.Validate(learned);
        return before with {Skills=learned,Progression=state,Initialized=true};
    }
}

public sealed class LocalGameplayCharacterTemplates(ILocalCharacterTemplates inner,ILocalSkillCatalog skills,
    ILocalProgressionCatalog progression,Func<DateTimeOffset>? clock=null,ILocalTutorialCatalog? tutorials=null,ILocalItemTemplates? items=null) : ILocalCharacterTemplates
{
    // 建角装备由服务端按资源生成并写入穿戴位。
    // 这里只生成内容（InstanceId 空），存储在建角事务里分配 UID 并写库。模板缺失/职业不符的件跳过。
    private ImmutableArray<LocalItemAsset> Starter(byte job,ImmutableArray<uint> ids)
    {
        if(items is null||ids.IsDefaultOrEmpty)return [];
        var rows=ImmutableArray.CreateBuilder<LocalItemAsset>();
        foreach(uint id in ids)
        {
            var t=items.Get(id);
            if(t is null||!LocalItemRules.ValidTemplate(t)||(t.UsableJobs&(1<<job))==0)continue;
            ushort slot;
            if(t.Kind==LocalItemKind.Weapon)slot=12;
            else if(t.Kind==LocalItemKind.Equipment&&t.WornSlotIsNative)slot=t.WornSlot;
            else continue;
            if(rows.Any(r=>r.Slot==slot))continue;
            uint quality=1+(uint)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"create-equipment:{job}:{id}:{t.ResourceHash}")))%999_999_997);
            var row=new LocalItemAsset(Guid.Empty,t,1,3,slot,new(quality,t.MaximumDurability),ImmutableArray.CreateRange(new byte[119]),[]);
            if(!LocalItemRules.WearSlot(row))continue;
            rows.Add(row);
        }
        return rows.ToImmutable();
    }
    // 新角色默认跳过教程：原生客户端在教程副本 7115 回完 1/1499 后不发 1/1873，会卡在加载。
    // 教程完成本来只改 Completed 和返回点（LocalTutorialRules.Complete），新角色出生点就是返回点 38/0/1677,222，
    // 所以建角直接写 Completed=true，1/4 首登尾部发 03 01 1E 1F 后正常进城。SERVE100_TUTORIAL_SKIP=0 关闭。
    private static bool SkipOpening=>Environment.GetEnvironmentVariable("SERVE100_TUTORIAL_SKIP")=="1"; // 默认关：成品服新号照常进教程
    public LocalCharacterTemplate? Get(byte job)=>Get(job,0);
    public LocalCharacterTemplate? Get(byte job,byte growType)
    {
        if(growType>5 || growType!=0 && !skills.SupportsBranch(job,growType))return null;
        var template=inner.Get(job);
        if(template is null)return null;
        var gameplay=LocalGameplayInitialization.Initialize(job,template.Stats,
            template.Gameplay,skills,progression,(clock??(()=>DateTimeOffset.UtcNow))()) with
            {Tutorial=tutorials?.Get(job) is {} opening?new(opening.Dungeon.Id,opening.Hash,opening.ReturnPoint,SkipOpening):null};
        // Explicit new-character policy: level one in the selected profession.
        // Reuse resource grants at that level; do not grant awakening, quest
        // completion, level15 rewards or alter existing characters.
        return template with
        {
            Gameplay=growType==0?gameplay:LocalSkillsRules.Advance(job,1,gameplay,growType,skills),
            StarterEquipment=Starter(job,growType<template.CreateEquipmentByBranch.Length?template.CreateEquipmentByBranch[growType]:[])
        };
    }
}

public sealed class LocalSkillsExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,ILocalProgressionCatalog progression,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,ILocalQuestCatalog? quests=null,bool delegatedCombat=false) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalGameplayInitializeCommand or LocalGameplayDayCommand or LocalSkillTrainCommand or LocalSkillSlotCommand or LocalSkillResetCommand or LocalSkillCommandLockCommand or LocalSkillStyleSwitchCommand or LocalSkillCommandSaveCommand or LocalSkillSwitchSaveCommand or LocalComboChainSaveCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus result,string? reason=null,ushort error=7)=>new("LocalSkills",new LocalGameplayOutcome(result,account,assets,Error:error,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        if(account.Selected is not {} selected)return Reject(LocalGameplayStatus.Rejected,"No selected character");
        bool refresh=command is LocalGameplayDayCommand;
        bool initialize=command is LocalGameplayInitializeCommand||refresh;
        if(command is LocalGameplayDayCommand day&&(day.Epoch!=account.Epoch||day.Character!=selected.Id
            ||day.Selection!=(context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0)
            ||!selected.Gameplay.Initialized||account.Phase!=LocalEntryPhase.TownReady))
            return Reject(LocalGameplayStatus.Rejected,"Daily refresh no longer belongs to this selection");
        bool commandLocks=command is LocalSkillCommandLockCommand;
        bool commandSave=command is LocalSkillCommandSaveCommand or LocalSkillSwitchSaveCommand or LocalComboChainSaveCommand;
        bool gmReset=command is LocalSkillResetCommand {FromGm:true};
        bool duel=!gmReset&&LocalSkillBuilds.IsDuel(context.Snapshot.Get<LocalChannelState>());
        var dungeon=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        // Duel lobbies deliberately retain Selected, so the general town asset
        // gate cannot authorize skills here. Keep this exception local to skills.
        bool duelLobby=LocalAssetsRules.InDuelLobby(account,context.Snapshot);
        // Rearranging learned shortcuts does not train/reset skills or move assets.
        // Keep the dungeon exception local to C28 and the current loaded run.
        bool canEdit=gmReset?LocalGmLiveAccess.Ready(context.Snapshot,account):command is LocalSkillSlotCommand && !duel && dungeon is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}
            ? CanMoveSlotsInDungeon(account,dungeon,recovery)
            : duelLobby||LocalAssetsRules.CanMove(account,dungeon,recovery);
        if(initialize ? account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
            : commandLocks||commandSave ? !selected.Gameplay.Initialized || account.Phase is not (LocalEntryPhase.Selected or LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady)
            : !canEdit)
            return Reject(LocalGameplayStatus.Rejected,"Gameplay change requires a ready town, an idle duel lobby or a loaded dungeon shortcut move");
        try
        {
            DateTimeOffset? dayInstant=refresh?clock?.Invoke()??DateTimeOffset.UtcNow:null;
            if(dayInstant.HasValue&&!LocalGameplayInitialization.DayDue(selected.Gameplay,dayInstant.Value,account.Premium))
                return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,assets));
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            var original=selected.Gameplay;
            bool trainingLobby=delegatedCombat&&quests is not null
                &&LocalQuestDuelTraining.LobbyReady(account,context.Snapshot.Get<LocalChannelState>(),
                    context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>())
                &&context.Snapshot.Get<LocalArcadeState>() is not {Closed:false};
            LocalDuelAutoAllocation Automatic(LocalAccountSnapshot saved)=>trainingLobby&&command is LocalSkillResetCommand {Action:1} automatic
                ?LocalDuelAutoAllocation.Arm(saved,quests!,automatic.Tree):LocalDuelAutoAllocation.Empty;
            if(duel && !initialize && original.DuelSkills is null)return Reject(LocalGameplayStatus.Rejected,"Duel skills are not initialized");
            var profile=duel && !initialize?LocalSkillBuilds.ForDuel(original):original;
            LocalSkillTrainingPlan? training=null;LocalGameplayStatus status;LocalSkillMasterExpiry? contractExpiry=null;
            DateTimeOffset now=dayInstant??clock?.Invoke()??DateTimeOffset.UtcNow;
            if(initialize)
            {
                var initialized=LocalGameplayInitialization.Initialize(selected.Job,selected.Stats,profile,skills,progression,now);
                if(!refresh)initialized=LocalAwakeningSkills.Recover(selected with {Gameplay=initialized},account.Premium,skills,now);
                initialized=LocalGameplayInitialization.RefreshDay(initialized,quests,now,account.Premium);
                if(duel)initialized=LocalSkillBuilds.InitializeDuel(selected.Job,selected.Level,initialized,skills);
                if(refresh&&ReferenceEquals(initialized,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                if(ReferenceEquals(initialized,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true){TrainingSkills=LocalDuelTrainingSkills.Empty,AutoAllocation=LocalDuelAutoAllocation.Empty});
                profile=initialized;status=LocalGameplayStatus.Initialized;
            }
            else if(command is LocalSkillCommandLockCommand commandLock)
            {
                var updated=LocalSkillCommandLocks.Save(profile,commandLock.Configuration);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.SkillCommandLocked;
            }
            else if(command is LocalComboChainSaveCommand combo)
            {
                var updated=LocalComboSkills.Save(selected.Job,profile,combo,skills);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.ComboChainsSaved;
            }
            else if(command is LocalSkillSwitchSaveCommand toggle)
            {
                // 只保存技能开关偏好，不授予技能、不变更等级、快捷键或决斗页。
                var next=toggle.Switches;
                if(duel||next.Count>5||next.Keys.Any(id=>id==0||skills.Get(selected.Job,id)==null))
                    return Reject(LocalGameplayStatus.Rejected,"Unknown skill switch or duel channel",19);
                var old=profile.SkillSwitches??ImmutableDictionary<ushort,bool>.Empty;
                if(old.Count==next.Count&&next.All(row=>old.TryGetValue(row.Key,out var on)&&on==row.Value))
                    return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=profile with {SkillSwitches=next.IsEmpty?null:next};
                status=LocalGameplayStatus.SkillSwitchesSaved;
            }
            else if(command is LocalSkillCommandSaveCommand saveCommands)
            {
                if(duel)return Reject(LocalGameplayStatus.Rejected,"Ordinary skill commands are unavailable in duel channels",19);
                var updated=LocalSkillCommands.Save(profile,saveCommands.Entries);
                if(ReferenceEquals(updated,profile))return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before));
                profile=updated;status=LocalGameplayStatus.SkillCommandsSaved;
            }
            else if(command is LocalSkillStyleSwitchCommand change)
            {
                if(duel)return Reject(LocalGameplayStatus.Rejected,"Ordinary skill style switching is unavailable in duel channels",19);
                profile=LocalSkillStyles.Switch(profile,change.Current);status=LocalGameplayStatus.SkillStyleSwitched;
            }
            else if(command is LocalSkillResetCommand reset)
            {
                if(reset.Tree>1 || reset.Action>1)return Reject(LocalGameplayStatus.Rejected,"Unsupported reset style or duel mode",19);
                training=LocalSkillResetRules.Reset(selected.Job,selected.Level,profile,reset.Tree,skills,
                    !duel&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0);
                if(training.Sp==profile.Progression.Sp && training.Tp==profile.Progression.Tp && training.Skills.SequenceEqual(profile.Skills))
                    return new("LocalSkills",new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,account,before,Apply:true){TrainingSkills=LocalDuelTrainingSkills.Empty,AutoAllocation=Automatic(account)});
                profile=profile with {Skills=training.Skills,Progression=profile.Progression with {Sp=training.Sp,Tp=training.Tp}};
                status=LocalGameplayStatus.SkillsReset;
            }
            else if(command is LocalSkillTrainCommand train)
            {
                training=LocalSkillsRules.Train(selected.Job,selected.Level,profile,train.Request,skills,
                    !duel&&LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.SkillMaster,now)>0);
                profile=profile with {Skills=training.Skills,Progression=profile.Progression with {Sp=training.Sp,Tp=training.Tp}};status=LocalGameplayStatus.Learned;
            }
            else
            {
                var move=(LocalSkillSlotCommand)command;
                profile=profile with {Skills=LocalSkillsRules.SwapSlots(selected.Job,profile,move.Tree,move.Source,move.Destination,skills,move.ContextIndex,move.Mode)};status=LocalGameplayStatus.Slotted;
            }
            if(duel && !initialize)profile=LocalSkillBuilds.SaveDuel(original,profile);
            var character=selected with {Gameplay=profile};
            if(!duel&&status==LocalGameplayStatus.SkillsReset)character=LocalTitleItemEvents.SkillReset(character);
            ushort trainingQuest=0;
            if(trainingLobby&&command is LocalSkillTrainCommand {Request.Mode:1} automaticTrain
                &&context.Snapshot.Get<LocalDuelAutoAllocation>() is {} pending
                &&pending.Matches(account,quests!,automaticTrain.Request.Tree))
            {
                character=LocalQuestDuelTraining.Advance(character,quests!.Get(pending.QuestId)!,0);
                trainingQuest=pending.QuestId;
            }
            var write=contractExpiry is not null
                ?await store.PrepareSkillMasterExpiryAsync(account,before,character,contractExpiry,skills,token)
                :initialize&&!refresh&&!ReferenceEquals(original.SkillStyles,profile.SkillStyles)
                ?await store.PrepareAwakeningRecoveryAsync(account,before,character,new(now,duel,quests),skills,token)
                :await store.PrepareGameplayChangeAsync(account,before,character,before,token);
            try{return new("LocalSkills",Prepared:new LocalGameplayPrepared(write,account,before,character,before,
                (next,items)=>new LocalGameplayOutcome(status,next,items,training,QuestId:trainingQuest,Apply:true)
                    {TrainingSkills=commandLocks||commandSave||refresh?null:LocalDuelTrainingSkills.Empty,AutoAllocation=commandLocks||commandSave||refresh?null:Automatic(next)}));}
            catch{write.Dispose();throw;}
        }
        catch(LocalSkillRuleException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message,ex.Code);}
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGameplayStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalGameplayStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalGameplayStatus.Rejected,"Gameplay value exceeds native limits");}
    }
    private static bool CanMoveSlotsInDungeon(LocalAccountSnapshot account,LocalDungeonState? dungeon,LocalTownRecovery? recovery)=>
        account.Selected is {Gameplay.Initialized:true,Gameplay.Progression.Hp:>0}
        && dungeon is {Death:null,InCinematicLayer:false} && LocalRevivalRules.Active(account,dungeon)
        && recovery?.Current(account)!=true;
}

// A complete immutable outcome is read and validated before the session commits.
internal sealed class LocalGameplayPrepared : IPreparedCommandEffect
{
    private readonly IPreparedLocalAssetsWrite _write;
    private readonly CommandEffect _failure;
    private int _disposed;
    public CommandEffect Success {get;}
    public LocalGameplayPrepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned,Func<LocalAccountSnapshot,LocalAssetsSnapshot,LocalGameplayOutcome> outcome)
    {
        _write=write;var next=write.ProposedAccount;var items=write.ProposedAssets;
        LocalPreparedGameplayProof.Validate(write,account,before,character,planned);
        Success=new("LocalGameplay",outcome(next,items));
        _failure=new("LocalGameplay",new LocalGameplayOutcome(LocalGameplayStatus.PersistenceFailure,account,before,Reason:"Commit"));
    }
    public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
    public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
}
