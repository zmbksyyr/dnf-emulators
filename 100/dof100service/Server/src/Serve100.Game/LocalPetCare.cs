using System.Collections.Immutable;

namespace Serve100.Game;

// Server clock metadata is not the native N105 evolution discriminator (ModeFlag).
public enum LocalPetClockMode { Paused, Recovering, Spending }
public sealed record LocalPetSatietyClock(Guid Owner,long Epoch,long SinceMilliseconds,double Baseline,
    LocalPetClockMode Mode,uint SpendSeconds,uint RecoverSeconds,byte Maximum,string ResourceHash);
public sealed record LocalPetCareDefinition(uint TemplateId,string EquipmentHash,uint SpeciesId,string SpeciesHash,
    byte StartLevel,byte MaximumLevel,byte PermissionLevel,byte OverskillLevel,uint SpendSeconds,uint RecoverSeconds,
    byte MaximumSatiety,byte AutomaticFeedThreshold,string CommonHash)
{
    public bool QuestForm {get;init;}
}
public sealed record LocalPetFeedDefinition(LocalItemTemplate Source,byte MinimumPetLevel,uint CooldownMilliseconds,
    byte SatietyRecovery,uint NativeBuffSeconds,int NativeChargePercent);
public interface ILocalPetCareCatalog
{
    LocalPetCareDefinition? GetPet(uint template);
    LocalPetFeedDefinition? GetFeed(uint template);
}
public sealed record LocalPetClockCommand(bool Pause=false):SessionCommand;
public sealed record LocalPetCarePlan(LocalCharacter Character,LocalAssetsSnapshot Assets,long Now,
    LocalPetClockMode Mode,bool Pause,LocalPotionUseCommand? Feed,ILocalPetCareCatalog Catalog);
public sealed record LocalPetCareOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,bool Apply=false,bool Failed=false):IModuleOutcome
{
    public string Status=>Apply?"Synchronized":"Unchanged";
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null?[Account,Assets]:[];
}

public static class LocalPetCareRules
{
    public static void ValidateClock(LocalPetSatietyClock c)
    {
        if(c.Owner==Guid.Empty||c.Epoch<=0||c.SinceMilliseconds<=0||!double.IsFinite(c.Baseline)
            ||c.Baseline<0||c.Baseline>c.Maximum||c.Maximum is 0 or >100||c.SpendSeconds is 0 or >2147483
            ||c.RecoverSeconds is 0 or >2147483||!Enum.IsDefined(c.Mode)||c.ResourceHash is not {Length:64}
            ||!c.ResourceHash.All(Uri.IsHexDigit))throw new InvalidDataException("Pet clock is invalid");
    }
    public static double Value(LocalPetSatietyClock c,long now)
    {
        ValidateClock(c);
        double elapsed=Math.Max(0,now-c.SinceMilliseconds);
        // 03EB87A0 suppresses a spent amount below 0.5 (RVA07251CC8),
        // then retains the double. Do not round/reset on each ping.
        double spent=elapsed/(c.SpendSeconds*1000d);
        double delta=c.Mode switch {LocalPetClockMode.Spending=>-(spent<0.5?Math.Truncate(spent):spent),
            LocalPetClockMode.Recovering=>elapsed/(c.RecoverSeconds*1000d),_=>0};
        return Math.Clamp(c.Baseline+delta,0,c.Maximum);
    }
    // Called under the existing owner-release transaction; a newer owner is
    // fenced by that transaction. No offline duration is awarded on reconnect.
    public static LocalGameplayProfile Freeze(LocalGameplayProfile profile,Guid owner,long epoch,long now)
    {
        var state=profile.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        return profile with {SpecialAssets=state with {Items=state.Items.Select(row=>
        {
            if(row.Pet is not {SatietyClock:{} c} pet||c.Owner!=owner||c.Epoch!=epoch||c.Mode==LocalPetClockMode.Paused)return row;
            double value=Value(c,now);
            return row with {Pet=pet with {Satiety=(byte)value,SatietyClock=c with {Baseline=value,SinceMilliseconds=now,Mode=LocalPetClockMode.Paused}}};
        }).ToImmutableArray()}};
    }
    public static LocalPetClockMode Mode(LocalAccountSnapshot account,LocalDungeonState? run)
    {
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Gameplay.Initialized:true})return LocalPetClockMode.Paused;
        if(run is null||!run.Current(account)||run.Phase==LocalDungeonPhase.Selecting)return LocalPetClockMode.Recovering;
        // Only the ordinary loaded dungeon scene is qualified here. Special
        // cinematic/tournament modes retain their separate unverified boundary.
        if(run.InCinematicLayer||run.Definition?.Tournament is not null)return LocalPetClockMode.Paused;
        return run.Phase==LocalDungeonPhase.Ready||!run.InitializedRooms.IsEmpty
            ?LocalPetClockMode.Spending:LocalPetClockMode.Recovering;
    }
    public static LocalCharacter Advance(LocalAccountSnapshot account,ILocalPetCareCatalog catalog,long now,LocalPetClockMode mode,bool pause)
    {
        if(now<=0||account.Selected is not {} character)throw new InvalidDataException("Pet clock lacks a selected owner or time");
        var state=character.Gameplay.SpecialAssets;LocalSpecialAssetsRules.Validate(state);
        // Artifact fill-point modifiers have a distinct native consumer. Never
        // silently use zero for an equipped, unverified modifier.
        bool artifacts=state.Items.Any(x=>x.Location==3&&x.Template.Kind==LocalSpecialItemKind.PetArtifact);
        var rows=state.Items.Select(row=>
        {
            if(row.Pet is not {} pet||catalog.GetPet(row.Template.TemplateId) is not {} rule)return row;
            if(rule.EquipmentHash!=row.Template.ResourceHash)throw new InvalidDataException("Pet care resource identity changed");
            var old=pet.SatietyClock;
            bool owned=old is not null&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch;
            if(owned&&old!.ResourceHash==rule.CommonHash&&(old.SpendSeconds!=rule.SpendSeconds||old.RecoverSeconds!=rule.RecoverSeconds||old.Maximum!=rule.MaximumSatiety))
                throw new InvalidDataException("Saved pet clock differs from its resource");
            double value=owned?Value(old!,now):pet.Satiety;
            var target=pause||row.Location!=3||row.Slot!=26||artifacts
                ||row.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000?LocalPetClockMode.Paused:mode;
            var clock=owned&&old!.Mode==target&&old.ResourceHash==rule.CommonHash?old:
                new LocalPetSatietyClock(account.OwnerGuid,account.Epoch,now,value,target,rule.SpendSeconds,rule.RecoverSeconds,rule.MaximumSatiety,rule.CommonHash);
            ValidateClock(clock);
            if(pet.Satiety==(byte)value&&Equals(old,clock))return row;
            return row with {Pet=pet with {Satiety=(byte)value,SatietyClock=clock}};
        }).ToImmutableArray();
        return character with {Gameplay=character.Gameplay with {SpecialAssets=state with {Items=rows}}};
    }
    public static LocalPetCarePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,ILocalPetCareCatalog catalog,
        long now,LocalPetClockMode mode,bool pause,LocalPotionUseCommand? feed=null)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var next=Advance(account,catalog,now,mode,pause);
        var planned=before;
        if(feed is not null)
        {
            var definition=catalog.GetFeed(feed.TemplateId)??throw new InvalidDataException("Feed resource is not verified");
            if(feed.List!=7||feed.Reserved!=0||feed.NativeReference==0||pause)throw new InvalidDataException("Feed request is not qualified");
            var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==7&&x.Slot==feed.Slot)
                ??throw new InvalidDataException("Feed source slot is empty");
            if(source.Template.TemplateId!=feed.TemplateId||!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)
                ||!source.Template.PetConsumable||!LocalItemRules.Position(source,before)||source.InstanceId==Guid.Empty
                ||source.Count==0||source.Attributes.Locked||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
                ||source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000||source.Template.ResourceExpiration is {} end&&end<=now/1000
                ||next.Job>15||(source.Template.UsableJobs&(1<<next.Job))==0||next.Level<source.Template.MinimumLevel)
                throw new InvalidDataException("Feed source identity, lifetime or qualification changed");
            var target=next.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==3&&x.Slot==26)
                ??throw new InvalidDataException("Feeding requires an equipped pet");
            var rule=catalog.GetPet(target.Template.TemplateId)??throw new InvalidDataException("Equipped pet care is not verified");
            var pet=target.Pet??throw new InvalidDataException("Equipped pet detail is absent");
            if(target.Attributes.Locked||target.Attributes.Binding!=0||pet.Level<definition.MinimumPetLevel||pet.Level>rule.MaximumLevel
                ||pet.Satiety>=rule.MaximumSatiety||pet.SatietyClock is not {} clock||clock.Mode==LocalPetClockMode.Paused
                ||definition.SatietyRecovery==0||definition.CooldownMilliseconds>int.MaxValue)
                throw new InvalidDataException("Equipped pet cannot be fed in this state");
            string key=$"item:{feed.TemplateId}";var cooldowns=next.Gameplay.PotionCooldowns;
            if(cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0)||cooldowns.GetValueOrDefault(key)>now)
                throw new InvalidDataException("Feed cooldown is active or invalid");
            cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
            if(definition.CooldownMilliseconds>0)
            {
                if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
                cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
            }
            // N103 sets an integer absolute value and restarts the native clock.
            byte filled=checked((byte)Math.Min(rule.MaximumSatiety,pet.Satiety+definition.SatietyRecovery));
            var changed=target with {Pet=pet with {Satiety=filled,SatietyClock=clock with {Baseline=filled,SinceMilliseconds=now}}};
            next=next with {Gameplay=next.Gameplay with {PotionCooldowns=cooldowns,SpecialAssets=next.Gameplay.SpecialAssets with
                {Items=next.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?changed:x).ToImmutableArray()}}};
            planned=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        }
        return new(next,planned,now,mode,pause,feed,catalog);
    }
    public static LocalCharacter RestoreDetails(LocalCharacter changed,LocalCharacter original)=>changed with
        {Gameplay=changed.Gameplay with {SpecialAssets=original.Gameplay.SpecialAssets}};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPetCarePlan plan)
    {
        var expected=Plan(account,before,plan.Catalog,plan.Now,plan.Mode,plan.Pause,plan.Feed);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Pet care plan changes unrelated facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,RestoreDetails(plan.Character,account.Selected!),plan.Assets);
    }
}

public sealed class LocalPetCareExecutor(ILocalAssetsStore store,ILocalPetCareCatalog catalog,ICommandExecutor inner,Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var feed=command as LocalPotionUseCommand;var sync=command as LocalPetClockCommand;
        if(sync is null&&(feed is null||catalog.GetFeed(feed.TemplateId) is null))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>();
        CommandEffect Failure(LocalPotionStatus status,string reason)=>feed is null
            ?throw new InvalidDataException("Pet clock synchronization failed: "+reason)
            :new("LocalPetFeed",new LocalPotionOutcome(status,account,assets,reason){PetFed=true});
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalPotionStatus.LeaseLost,"Owner is retired");
        if(account.Selected is null)return new("LocalPetClock",new LocalPetCareOutcome(account,assets));
        try
        {
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();var mode=LocalPetCareRules.Mode(account,run);
            if(sync is not null&&LocalSpecialAssetsRules.SameState(account.Selected.Gameplay.SpecialAssets,
                LocalPetCareRules.Advance(account,catalog,now,mode,sync.Pause).Gameplay.SpecialAssets))
                return new("LocalPetClock",new LocalPetCareOutcome(account,assets));
            if(feed is not null&&!LocalPotionRules.CanUse(account,run,context.Snapshot.Get<LocalTownRecovery>(),context.Snapshot.Get<LocalDungeonSettlementState>()))
                return Failure(LocalPotionStatus.Rejected,"Feeding requires a living town or loaded dungeon character");
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalPotionRules.Scene(account,run);
            if(feed is not null&&context.Snapshot.Get<LocalPotionReplay>() is {} replay&&replay.Scene==scene&&replay.Request==feed
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Failure(LocalPotionStatus.Replay,"Feed already committed; native buff must not run twice");
            var plan=LocalPetCareRules.Plan(account,assets,catalog,now,mode,sync?.Pause??false,feed);
            var write=await store.PreparePetCareAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var saved=write.ProposedAssets;
                IModuleOutcome outcome=feed is null?new LocalPetCareOutcome(next,saved,true):
                    new LocalPotionOutcome(LocalPotionStatus.Used,next,saved,Apply:true,Replay:new(scene,feed,saved.Revision,saved.AccountRevision)){PetFed=true};
                var failure=feed is null?new CommandEffect("LocalPetClock",new LocalPetCareOutcome(account,assets,Failed:true)):
                    Failure(LocalPotionStatus.PersistenceFailure,"Commit rolled back");
                return new("LocalPetCare",Prepared:new LocalDungeonPreparedEffect(write,new("LocalPetCare",outcome),failure));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Failure(LocalPotionStatus.LeaseLost,"Pet owner changed");}
        catch(LocalEntryPersistenceException ex){return Failure(LocalPotionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex) when(feed is not null){return Failure(LocalPotionStatus.Rejected,ex.Message);}
        catch(OverflowException) when(feed is not null){return Failure(LocalPotionStatus.Rejected,"Feed values exceed supported bounds");}
    }
}
