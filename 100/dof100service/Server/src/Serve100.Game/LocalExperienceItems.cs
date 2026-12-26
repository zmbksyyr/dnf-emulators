using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public enum LocalExperienceItemKind { Fixed,Percent,Table,QuestGrowth,ClearGrowth }
public sealed record LocalClearGrowthBonus(uint Percent,bool StackWithEvent,bool ExcludeValley=false);
public sealed record LocalClearGrowthState(uint Item,long ExpiresAt)
{
    public string CooldownKey {get;init;}="group:99"; // Older saves only had group 99.
    public LocalClearGrowthBonus? Bonus {get;init;}
    public long Day {get;init;}
    public ImmutableDictionary<uint,byte> Uses {get;init;}=ImmutableDictionary<uint,byte>.Empty;
}
public sealed record LocalQuestGrowthState(uint Percent,byte MaximumLevel,long ExpiresAt,long Day,
    ImmutableDictionary<uint,byte> Uses);
public sealed partial record LocalGameplayProfile
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalQuestGrowthState? QuestGrowth {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalClearGrowthState? ClearGrowth {get;init;}
}
public sealed record LocalExperienceBand(byte MinimumLevel,byte MaximumLevel,uint Amount);
public sealed record LocalExperienceItemDefinition(LocalItemTemplate Template,LocalExperienceItemKind Kind,uint Value,
    ImmutableArray<LocalExperienceBand> Bands,byte MaximumLevel,uint CooldownMilliseconds,uint? CooldownGroup,
    ImmutableArray<string> UsablePlaces)
{public ushort ImpossibleJobs {get;init;}public bool NativeBook {get;init;}public LocalSkillBookAward? SkillAward {get;init;}
    public byte DailyLimit {get;init;}
    public ImmutableArray<uint> UsableDungeons {get;init;}=[];
    public uint DurationMilliseconds {get;init;}
    public bool StackWithEvent {get;init;}
    public bool ExcludeValley {get;init;}}
public interface ILocalExperienceItemCatalog { LocalExperienceItemDefinition? GetExperienceItem(uint template); }
public sealed record LocalExperienceItemCommand(ushort Sequence,ushort Slot,byte List,uint NativeReference,uint TemplateId,
    uint Reserved=0) : SessionCommand
{public bool NativeBook {get;init;}}
public enum LocalExperienceItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalExperienceItemReplay(string Scene,LocalExperienceItemCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalExperienceItemOutcome(LocalExperienceItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalExperienceItemReplay? Replay=null,
    uint ExperienceAward=0,bool InDungeon=false) : IModuleOutcome
{
    public uint? SourceTemplateId {get;init;}=Replay?.Request.TemplateId;
    public string Status=>Result.ToString();
    public LocalTitleConsumable? TitleUse {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null||Replay is null?[]
        :TitleUse is null?[Account,Assets,Replay]:[Account,Assets,Replay,TitleUse];
}
public sealed record LocalExperienceItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,uint ExperienceAward);

public static class LocalExperienceItemRules
{
    // Both growth drugs maintain effect and cooldown on revival.
    // Ordinary potions still use their default 0/0/0 maintenance policy.
    public static ImmutableDictionary<string,long> RevivalCooldowns(LocalGameplayProfile gameplay)
    {
        const string group="group:326";
        var kept=ImmutableDictionary<string,long>.Empty;
        if(gameplay.QuestGrowth is {ExpiresAt:>0} drug&&gameplay.PotionCooldowns.GetValueOrDefault(group)==drug.ExpiresAt)
            kept=kept.Add(group,drug.ExpiresAt);
        // Some potions have a ten-minute cooldown but a thirty-minute effect.
        if(gameplay.ClearGrowth is {} clear&&gameplay.PotionCooldowns.TryGetValue(clear.CooldownKey,out long cooldown))
            kept=kept.SetItem(clear.CooldownKey,cooldown);
        return kept;
    }

    public static uint QuestExperience(LocalAccountPremium premium,LocalCharacter character,uint amount,DateTimeOffset now)
    {
        uint ordinary=LocalPremiumRules.GrowthExperience(premium,amount,now);
        // The contract and drug add separate bonuses to the original quest award.
        if(character.Gameplay.QuestGrowth is not {Percent:10 or 20 or 50,MaximumLevel:94 or 99} effect
            ||effect.ExpiresAt<=now.ToUnixTimeMilliseconds()||character.Level>effect.MaximumLevel)return ordinary;
        return (uint)Math.Min(uint.MaxValue,ordinary+(ulong)amount*effect.Percent/100);
    }

    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,
        LocalDungeonSettlementState? settlement=null)=>LocalPotionRules.CanUse(account,run,recovery,settlement);

    public static string Scene(LocalAccountSnapshot account,LocalDungeonState? run=null)
    {
        var active=run is {Phase:not LocalDungeonPhase.Idle}?run:null;
        return $"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}"
            +$":{active?.RunId:N}:{active?.Scene?.X}:{active?.Scene?.Y}:{active?.Scene?.MapId}:{active?.InCinematicLayer}";
    }

    public static LocalExperienceItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalExperienceItemCommand use,LocalExperienceItemDefinition definition,ILocalProgressionCatalog progression,
        ILocalSkillCatalog skills,ILocalTownRoutes towns,long now,CancellationToken token=default,
        LocalDungeonState? run=null,LocalTownRecovery? recovery=null,LocalDungeonSettlementState? settlement=null)
    {
        token.ThrowIfCancellationRequested();
        var character=account.Selected??throw new InvalidDataException("Experience item requires a selected character");
        if(!CanUse(account,run,recovery,settlement))
            throw new InvalidDataException("Experience item requires a living character in a ready town or loaded dungeon");
        bool inDungeon=run is not null&&LocalRevivalRules.Active(account,run);
        var template=definition.Template;
        bool nativeSkill=definition.SkillAward is not null;
        if(nativeSkill&&(!use.NativeBook||use.NativeReference!=0||!definition.NativeBook
            ||definition.Kind!=LocalExperienceItemKind.Fixed||definition.Value!=0
            ||LocalExperienceBookRules.SkillAward(template.TemplateId)!=definition.SkillAward))
            throw new InvalidDataException("Native skill book identity or award definition is invalid");
        if(now<=0||use.List!=0||use.Reserved!=0||use.TemplateId!=template.TemplateId
            ||use.NativeBook!=definition.NativeBook
            ||(use.NativeBook?use.NativeReference!=0||!nativeSkill&&(LocalExperienceBookRules.Amount(template.TemplateId)==0
                ||definition.Kind!=LocalExperienceItemKind.Fixed||definition.Value!=LocalExperienceBookRules.Amount(template.TemplateId))
                :use.NativeReference==0||nativeSkill)
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||template.ResourceHash is not {Length:64}
            ||!template.ResourceHash.All(Uri.IsHexDigit)||definition.CooldownMilliseconds>int.MaxValue
            ||definition.MaximumLevel<template.MinimumLevel||definition.MaximumLevel>LocalProgressionRules.MaximumLevel
            ||character.Job>15||character.Level<template.MinimumLevel||character.Level>definition.MaximumLevel
            ||!nativeSkill&&definition.Kind!=LocalExperienceItemKind.ClearGrowth&&character.Level>=LocalProgressionRules.MaximumLevel
            ||(template.UsableJobs&(1<<character.Job))==0
            ||(definition.ImpossibleJobs&(1<<character.Job))!=0
            ||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Experience item identity, level, job or life state is not qualified");
        string place=inDungeon?"dungeon":towns.IsRoom(character.Town,character.Area)?"seria room":"village";
        if((!inDungeon&&!towns.AllowsPosition(character,LocalTownRules.Point(character)))||definition.UsablePlaces.IsDefault
            ||definition.UsablePlaces.Any(p=>p is not ("village" or "seria room" or "dungeon"))
            ||!definition.UsablePlaces.IsEmpty&&!definition.UsablePlaces.Contains(place)
            ||!definition.UsableDungeons.IsEmpty&&(!inDungeon||run?.Definition is not {} dungeon||!definition.UsableDungeons.Contains(dungeon.Id)))
            throw new InvalidDataException("Experience item cannot be used in this scene");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
            ??throw new InvalidDataException("Experience item source slot is empty");
        bool lifetime=template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null;
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked
            ||source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000
            ||template.ResourceExpiration is {} resourceExpiry&&resourceExpiry<=now/1000
            ||lifetime&&source.Attributes.ExpiresAt is null||!source.Detail.IsEmpty||!LocalItemRules.OrdinaryNew(source))
            throw new InvalidDataException("Experience item source, resource identity, lifetime, lock or core is not qualified");
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{template.TemplateId}";
        var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidCooldownKey(p.Key)))
            throw new InvalidDataException("Saved consumable cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw new InvalidDataException("Experience item cooldown has not elapsed");
        if(definition.Kind is LocalExperienceItemKind.ClearGrowth or LocalExperienceItemKind.QuestGrowth)
        {
            bool clear=definition.Kind==LocalExperienceItemKind.ClearGrowth;
            if(clear?definition is not {DurationMilliseconds:>0,Value:>0}
                :definition is not {CooldownGroup:326,CooldownMilliseconds:1800000,Value:10 or 20 or 50,
                    MaximumLevel:94 or 99,DailyLimit:0 or 1,SkillAward:null,NativeBook:false})
                throw new InvalidDataException("Invalid growth drug policy");
            var gameplay=character.Gameplay;
            var previousClear=gameplay.ClearGrowth;
            var previousQuest=gameplay.QuestGrowth;
            // For clear potions the PVF cooldown controls reuse. Refresh the one
            // effect when it is shorter than the duration; never multiply two buffs.
            if(!clear&&previousQuest?.ExpiresAt>now)
                throw new InvalidDataException("Growth drug is already active");
            long day=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(now));
            long? previousDay=clear?previousClear?.Day:previousQuest?.Day;
            if(previousDay>day)throw new InvalidDataException("Growth drug day moved backwards");
            var uses=previousDay!=day?ImmutableDictionary<uint,byte>.Empty:clear?previousClear!.Uses:previousQuest!.Uses;
            if(definition.DailyLimit!=0)
            {
                byte used=uses.GetValueOrDefault(template.TemplateId);
                if(used>=definition.DailyLimit)throw new InvalidDataException("Growth drug daily limit reached");
                uses=uses.SetItem(template.TemplateId,(byte)(used+1));
            }
            long until=checked(now+definition.CooldownMilliseconds);
            cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
            if(definition.CooldownMilliseconds!=0)
            {
                if(cooldowns.Count>=4096)throw new InvalidDataException("Consumable cooldown capacity is full");
                cooldowns=cooldowns.SetItem(key,until);
            }
            gameplay=gameplay with {PotionCooldowns=cooldowns};
            var enhanced=character with {Gameplay=clear
                ?gameplay with {ClearGrowth=new(template.TemplateId,checked(now+definition.DurationMilliseconds))
                    {CooldownKey=key,Bonus=new(definition.Value,definition.StackWithEvent,definition.ExcludeValley),Day=day,Uses=uses}}
                :gameplay with {QuestGrowth=new(definition.Value,definition.MaximumLevel,until,day,uses)}};
            return new(enhanced,LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),
                nextCharacter:enhanced),0);
        }
        if(definition.SkillAward is {} skill)
        {
            LocalSkillsRules.Validate(character.Gameplay.Skills);LocalSkillBuilds.Validate(character.Gameplay);
            var skillProgression=character.Gameplay.Progression;
            ushort sp=skillProgression.Sp,tp=skillProgression.Tp;
            if(skill.Kind==LocalExperienceBookSkillKind.Tp)tp=checked((ushort)(tp+skill.Amount));
            else sp=checked((ushort)(sp+skill.Amount));
            // A skill book is an earned balance increase: keep the other saved
            // skill page and duel build aligned with the active page, as level
            // and quest progression do. No experience or level is awarded.
            var skillProfile=LocalSkillBuilds.ApplyProgression(character.Gameplay,skillProgression with {Sp=sp,Tp=tp});
            var skillNext=character with {Gameplay=skillProfile};
            var skillAssets=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:skillNext);
            return new(skillNext,skillAssets,0);
        }
        uint award=Award(character,definition,progression,token);
        if(character.Gameplay.Progression.Experience>ulong.MaxValue-award)
            throw new InvalidDataException("Experience item cumulative experience exceeds U64");
        LocalSkillsRules.Validate(character.Gameplay.Skills);LocalSkillBuilds.Validate(character.Gameplay);
        var change=LocalProgressionRules.AddExperience(character.Job,character.Level,character.Stats,
            character.Gameplay.Progression,award,progression);
        var profile=LocalSkillBuilds.ApplyProgression(character.Gameplay,change.Progression);
        if(change.Level!=character.Level)
            profile=LocalSkillsRules.Advance(character.Job,change.Level,profile,change.Progression.GrowType,skills);
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        var next=character with {Level=change.Level,Stats=change.Stats,Gameplay=profile with {PotionCooldowns=cooldowns}};
        // Ordinary repeated consumption has no permanent reward identity. The
        // source quantity, growth and shared cooldown are committed together.
        var assets=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return new(next,assets,award);
    }

    public static uint Award(LocalCharacter character,LocalExperienceItemDefinition definition,
        ILocalProgressionCatalog progression,CancellationToken token=default)
    {
        if(character.Level is 0 or >=LocalProgressionRules.MaximumLevel||definition.Bands.IsDefault)
            throw new InvalidDataException("Experience item level or award definition is invalid");
        var thresholds=new long[LocalProgressionRules.MaximumLevel];long previous=0;
        for(byte level=1;level<LocalProgressionRules.MaximumLevel;level++)
        {
            token.ThrowIfCancellationRequested();long threshold=progression.ThresholdForNext(level);
            if(threshold<=previous)throw new InvalidDataException("Experience item requires strictly increasing positive experience thresholds");
            thresholds[level]=threshold;previous=threshold;
        }
        ulong saved=character.Gameplay.Progression.Experience;
        if(saved<(ulong)thresholds[character.Level-1]||saved>=(ulong)thresholds[character.Level])
            throw new InvalidDataException("Saved experience does not match the current level thresholds");
        switch(definition.Kind)
        {
            case LocalExperienceItemKind.Fixed:
                if(definition.Value is 0 or >int.MaxValue||!definition.Bands.IsEmpty)throw new InvalidDataException("Fixed experience item award is outside the native positive I32 range");
                return definition.Value;
            case LocalExperienceItemKind.Percent:
                if(definition.Value is 0 or >int.MaxValue||!definition.Bands.IsEmpty)throw new InvalidDataException("Percent experience item parameter is outside the native positive I32 range");
                ulong width=checked((ulong)(thresholds[character.Level]-thresholds[character.Level-1]));
                ulong amount=checked(width*definition.Value)/100;
                if(amount>uint.MaxValue)throw new InvalidDataException("Percent experience item award exceeds U32");
                return (uint)amount;
            case LocalExperienceItemKind.Table:
                if(definition.Value!=0||definition.Bands.IsEmpty||definition.Bands.Length>100||definition.Bands.Any(b=>b is null))
                    throw new InvalidDataException("Experience table shape is invalid");
                byte maximum=0;LocalExperienceBand? selected=null;
                foreach(var band in definition.Bands.OrderBy(b=>b.MinimumLevel))
                {
                    if(band.MinimumLevel<=maximum||band.MaximumLevel<band.MinimumLevel||band.MaximumLevel>100||band.Amount is 0 or >int.MaxValue)
                        throw new InvalidDataException("Experience table ranges overlap or have invalid endpoints or amounts");
                    maximum=band.MaximumLevel;
                    if(character.Level>=band.MinimumLevel&&character.Level<=band.MaximumLevel)selected=band;
                }
                return selected?.Amount??throw new InvalidDataException("Experience table has no award for this level");
            default:throw new InvalidDataException("Experience item kind is unsupported");
        }
    }
    private static bool ValidCooldownKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
}

public sealed class LocalExperienceItemExecutor(ILocalAssetsStore store,ILocalExperienceItemCatalog catalog,
    ILocalProgressionCatalog progression,ILocalSkillCatalog skills,ILocalTownRoutes towns,ICommandExecutor inner,
    Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var use=command as LocalExperienceItemCommand;var book=command as LocalExperienceBookCommand;
        if(use is null&&book is null)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        var settlement=context.Snapshot.Get<LocalDungeonSettlementState>();
        bool inDungeon=run is not null&&LocalRevivalRules.Active(account,run);
        CommandEffect Reject(LocalExperienceItemStatus status,string? reason=null,uint? replayTemplate=null)=>
            new("LocalExperienceItem",new LocalExperienceItemOutcome(status,account,assets,reason,InDungeon:inDungeon)
                {SourceTemplateId=replayTemplate??use?.TemplateId});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalExperienceItemStatus.LeaseLost);
        if(!LocalExperienceItemRules.CanUse(account,run,recovery,settlement))
            return Reject(LocalExperienceItemStatus.Rejected,"Experience item requires a living character in a ready town or loaded dungeon");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalExperienceItemRules.Scene(account,run);
            if(context.Snapshot.Get<LocalExperienceItemReplay>() is {} replay&&replay.Scene==scene
                &&(book is null?replay.Request==use:replay.Request.NativeBook&&replay.Request.Sequence==book.Sequence&&replay.Request.Slot==book.Slot)
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalExperienceItemStatus.Replay,"Already applied; return authoritative growth without applying the native callback twice",replay.Request.TemplateId);
            if(book is not null)
            {
                var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==book.Slot)
                    ??throw new InvalidDataException("Experience book source slot is empty");
                use=new(book.Sequence,book.Slot,0,0,source.Template.TemplateId){NativeBook=true};
            }
            var definition=catalog.GetExperienceItem(use!.TemplateId)??throw new InvalidDataException("Experience item resource is unavailable or requires another action owner");
            var plan=LocalExperienceItemRules.Plan(account,assets,use,definition,progression,skills,towns,
                (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),token,run,recovery,settlement);
            var write=await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var saved=new LocalExperienceItemReplay(scene,use,items.Revision,items.AccountRevision);
                var success=new CommandEffect("LocalExperienceItem",new LocalExperienceItemOutcome(LocalExperienceItemStatus.Used,
                    next,items,Apply:true,Replay:saved,ExperienceAward:plan.ExperienceAward,InDungeon:inDungeon){TitleUse=LocalTitleConsumable.Used(run,assets,use.Slot)});
                return new("LocalExperienceItem",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalExperienceItemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalExperienceItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalExperienceItemStatus.PersistenceFailure,ex.Phase);}
        catch(LocalSkillRuleException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(InvalidDataException ex){return Reject(LocalExperienceItemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalExperienceItemStatus.Rejected,"Experience item values exceed supported bounds");}
    }
}
