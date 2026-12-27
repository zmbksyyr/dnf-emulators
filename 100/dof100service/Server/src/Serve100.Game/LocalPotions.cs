using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPotionRecovery(bool Percent,decimal Amount,uint DurationMilliseconds)
{
    // Native built-in item8 multiplies signed maximum HP/MP by single-precision 0.3.
    // Ordinary PVF recovery keeps its existing decimal resource calculation.
    public bool NativeFloatPercent {get;init;}
    public bool NativeWideMaximum {get;init;}
    // Built-in1085/6500/6501 first multiply maximum by the integer percent,
    // then multiply by the native float0.01; this has different rounding from item8.
    public bool NativeMultiplyThenScale {get;init;}
}
// Raw PVF values executed by the delegated native client, never permanent Stats.
public sealed record LocalPotionNativeSelfStats(int JumpPower,int AttackSpeed,int MoveSpeed,uint DurationMilliseconds);
// Native0522C1D0 values. Only the nine single-status self-cure branches
// verified against ordinary waste0 resources are admitted here.
public enum LocalPotionNativeAbnormalStatus : byte
{Freeze=1,Poison=2,Stun=3,Blind=5,Stone=7,Sleep=8,Burn=9,Bleeding=11,Confuse=15}
public sealed record LocalPotionSpecificStatusRecovery(LocalPotionNativeAbnormalStatus Status,uint MaximumLevel);
// The matched ordinary-item callback consumes all five native summon fields.
// 任务 6543/6544 中的普通人偶与活动 8008 分开核对。2600154 是 NPC，不能代替战斗 APC。
public sealed record LocalPotionNativeApcSummon(uint ActorCode,byte Level,uint DurationMilliseconds,int NativeFlag)
{
    // 存档收据在没有 PVF 的重读路径也要验证原道具与 APC 的对应关系。
    private static readonly Dictionary<uint,(uint Actor,byte Level,byte Minimum)> Dolls=new()
    {
        [8008]=(5409,60,1), [2600029]=(5405,25,25), [2600030]=(10407,25,25),
        [2600031]=(15407,25,25), [2600032]=(20413,25,25), [2600033]=(20414,30,30),
        [2600034]=(415,30,30), [2600035]=(416,30,30), [2600036]=(10406,30,30),
        [2600037]=(15408,35,35), [2600038]=(20409,35,35), [2600039]=(413,35,35),
        [2600040]=(414,35,35), [2600041]=(10405,40,40), [2600042]=(20410,40,40),
        [2600043]=(20411,40,40), [2600044]=(5401,40,40), [2600045]=(5404,55,55),
        [2600046]=(10408,45,45), [2600047]=(15405,45,45), [2600048]=(15406,50,50),
        [2600049]=(5403,50,50), [2600050]=(5402,50,50), [2600051]=(418,55,55),
        [2600052]=(20412,45,45), [2600053]=(417,55,55), [2600258]=(15409,70,60),
        [2600259]=(15410,70,60), [2600260]=(20417,70,60), [2600261]=(5409,70,60),
        [2600262]=(5311,70,35), [2600263]=(5410,70,35), [2600264]=(25301,70,35),
        [2600265]=(424,70,35), [2600578]=(10415,70,70), [2600579]=(30411,65,65),
        [2600580]=(36405,60,60), [2600581]=(20901,50,50), [2600582]=(40900,50,50),
        [10015717]=(1303,85,80), [10015719]=(56300,75,70), [10015720]=(11303,80,75),
        [10015721]=(26302,80,75),
    };
    public static (uint Actor,byte Level,byte Minimum) Source(uint template)=>Dolls.GetValueOrDefault(template);
    public bool Supported=>DurationMilliseconds==900000&&NativeFlag==1&&Dolls.Values.Any(d=>d.Actor==ActorCode&&d.Level==Level);
    public bool Matches(uint template)=>Dolls.TryGetValue(template,out var d)&&d.Actor==ActorCode&&d.Level==Level
        &&DurationMilliseconds==900000&&NativeFlag==1;
}
// These names identify verified PVF properties, not protocol enum values or
// server stat units. The native effect63 keeps the raw signed amount itself.
public enum LocalPotionNativeStat : byte
{AllActiveStatusResistance=1,PhysicalAttack,MagicalAttack,HpMaximum,MpMaximum,MoveSpeed,CastSpeed,AttackSpeed,
    PhysicalDefense,MagicalDefense,PhysicalCriticalHit,MagicalCriticalHit}
public readonly record struct LocalPotionNativeStatChange(LocalPotionNativeStat Stat,int Amount);
public sealed record LocalPotionNativeSelfStatChanges(uint DurationMilliseconds,ImmutableArray<LocalPotionNativeStatChange> Changes)
{
    // Catalog preparation can encounter an identical resource through several
    // acquisition paths. Array storage identity must not make it look changed.
    public bool Equals(LocalPotionNativeSelfStatChanges? other)=>other is not null
        &&DurationMilliseconds==other.DurationMilliseconds&&Changes.AsSpan().SequenceEqual(other.Changes.AsSpan());
    public override int GetHashCode()
    {
        var hash=new HashCode();hash.Add(DurationMilliseconds);
        if(!Changes.IsDefault)foreach(var change in Changes)hash.Add(change);
        return hash.ToHashCode();
    }
}
public sealed record LocalPotionDefinition(uint TemplateId,string ResourceHash,byte MinimumLevel,byte MaximumLevel,
    ushort UsableJobs,LocalPotionRecovery? Hp,LocalPotionRecovery? Mp,uint CooldownMilliseconds,uint? CooldownGroup)
{
    public LocalItemTemplate? AcquisitionTemplate {get;init;}
    public LocalWisdomPotion? Wisdom {get;init;}
    public LocalUpgradePotion? Upgrade {get;init;}
    // The matching client's ordinary use callback owns transient abnormal states
    // in local delegated combat. This is a qualified native effect, not a saved
    // server status list or a promise that every abnormal state can be removed.
    public uint? NativeAnyStatusRecoveryLevel {get;init;}
    public LocalPotionSpecificStatusRecovery? NativeSelfStatusRecovery {get;init;}
    // Transient self attributes and their native timer remain client-owned in
    // delegated combat. Never convert these raw values into saved base Stats.
    public LocalPotionNativeSelfStatChanges? NativeSelfStatChanges {get;init;}
    public LocalRaidAttackBuff? NativeRaidAttack {get;init;}
    public LocalPotionNativeApcSummon? NativeApcSummon {get;init;}
    public ImmutableHashSet<uint> Dungeons { get; init; }=ImmutableHashSet<uint>.Empty;
    // 临时增益、异常解除等由客户端按 PVF 自行执行；服务端只管扣除、回血回蓝、冷却和使用场景。
    public bool ClientEffect { get; init; }
    // PVF 的 action usable place 为 [dungeon]，但没有限定具体副本。
    public bool DungeonOnly { get; init; }
    public byte? WeeklyDeletionDay { get; init; }
    public LocalPotionNativeSelfStats? NativeSelfStats { get; init; }
}
public interface ILocalPotionCatalog
{
    LocalPotionDefinition? GetPotion(uint template);
    uint DungeonLimit(uint template,uint dungeon)=>0;
}
public sealed partial record LocalGameplayProfile
{
    // A missing PVF group is item-specific. Group 0 is a real shared group.
    public ImmutableDictionary<string,long> PotionCooldowns { get; init; }=ImmutableDictionary<string,long>.Empty;
}
public sealed record LocalPotionUseCommand(ushort Sequence,ushort Slot,byte List,uint NativeReference,uint TemplateId,uint Reserved=0) : SessionCommand;
public enum LocalPotionStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalPotionReplay(string Scene,LocalPotionUseCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalDungeonPotionUses(Guid RunId,uint Dungeon,uint Used) : IModuleState;
public sealed record LocalPotionOutcome(LocalPotionStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,bool Apply=false,LocalPotionReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public bool PetFed {get;init;}
    public LocalDungeonState? SummonRun {get;init;}
    public LocalDungeonPotionUses? DungeonUses {get;init;}
    public LocalTitleConsumable? TitleUse {get;init;}
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply||Assets is null||Replay is null)return [];
            ImmutableArray<IModuleState> states=[Account,Assets,Replay];
            if(SummonRun is not null)states=states.Add(SummonRun);
            if(TitleUse is not null)states=states.Add(TitleUse);
            return DungeonUses is null?states:states.Add(DungeonUses);
        }
    }
}
public sealed record LocalPotionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

public static class LocalPotionRules
{
    public static LocalPotionNativeSelfStats? OculusStats(uint id)=>id switch
    {
        10313330 or 490015881=>new(20,0,0,30000),
        10313331 or 490015882=>new(0,150,150,60000),
        10313949 or 490015883=>new(0,0,180,60000),
        _=>null
    };
    // Existing character/native HP and MP use tenths of a displayed point.
    public const uint HealthUnitsPerPoint=10;
    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery,
        LocalDungeonSettlementState? settlement)
    {
        if(account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Gameplay.Initialized:true} character
            ||recovery?.Current(account)==true||character.Gameplay.Progression.Hp==0)return false;
        if(run is null||run.Phase==LocalDungeonPhase.Idle)return true;
        return LocalRevivalRules.Active(account,run)&&run.Death is null
            &&settlement?.Current(account,run)!=true;
    }
    public static string Scene(LocalAccountSnapshot account,LocalDungeonState? run)
        =>$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{run?.RunId:N}:{run?.Room?.X}:{run?.Room?.Y}:{run?.Definition?.Id}:{run?.Definition?.ResourceHash}";
    public static LocalPotionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPotionUseCommand use,
        LocalPotionDefinition definition,long now,LocalDungeonState? run=null,bool guildMember=false)
    {
        var character=account.Selected??throw new InvalidDataException("Potion requires a selected character");
        bool townEffect=definition.Wisdom is not null||definition.Upgrade is not null;
        if(townEffect&&(account.Phase!=LocalEntryPhase.TownReady||run is {Phase:not LocalDungeonPhase.Idle}
            ||definition.Wisdom is not null&&definition.Upgrade is not null||definition.Dungeons is not {Count:0}
            ||definition.Hp is not null||definition.Mp is not null||definition.NativeSelfStats is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatChanges is not null||definition.NativeApcSummon is not null))
            throw new InvalidDataException("Town potions require a single qualified effect outside a dungeon");
        var expectedStats=OculusStats(definition.TemplateId);
        if((expectedStats is not null||definition.NativeSelfStats is not null)&&(definition.NativeSelfStats is not {} stats||stats!=expectedStats
            ||definition.Hp is not null||definition.Mp is not null||definition.WeeklyDeletionDay!=4
            ||definition.CooldownGroup!=10||definition.CooldownMilliseconds!=stats.DurationMilliseconds
            ||definition.MinimumLevel!=(stats.JumpPower!=0?45:1)||definition.MaximumLevel!=255||definition.UsableJobs!=ushort.MaxValue
            ||definition.Dungeons is null||!definition.Dungeons.SetEquals(definition.TemplateId is 10313330 or 10313331 or 10313949
                ?new uint[]{100000007,100002669}:new uint[]{400000389})))
            throw new InvalidDataException("Native Oculus stat potion differs from its complete matched resource effect");
        var raidScope=LocalRaidPotions.Dungeons(definition.TemplateId);
        if(definition.NativeRaidAttack!=LocalRaidPotions.Attack(definition.TemplateId)
            ||definition.NativeRaidAttack is not null&&(definition.Hp is not null||definition.Mp is not null
                ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
                ||definition.NativeSelfStatChanges is not null||definition.NativeApcSummon is not null))
            throw new InvalidDataException("Raid attack potion differs from its native effect");
        if(definition.Dungeons is null||(raidScope is null?definition.Dungeons.Count>2&&!definition.ClientEffect:!raidScope.SetEquals(definition.Dungeons))
            ||definition.Dungeons.Any(id=>id is 0 or uint.MaxValue)
            ||(definition.DungeonOnly||!definition.Dungeons.IsEmpty)&&(run is null||!LocalRevivalRules.Active(account,run)||run.Death is not null
                ||run.DungeonCleared||run.Definition is null||!definition.Dungeons.IsEmpty&&!definition.Dungeons.Contains(run.Definition.Id)
                ||run.Room is not {} room||!run.InitializedRooms.Contains((room.X,room.Y))
                ||!LocalDungeonNavigation.OrderedRooms(run.Definition).Contains(room)))
            throw new InvalidDataException("Potion requires its resource-authorized live dungeon");
        if(now<=0||use.List!=0||use.Reserved!=0||use.NativeReference==0||use.TemplateId!=definition.TemplateId
            ||!townEffect&&!definition.ClientEffect&&definition.Hp is null&&definition.Mp is null&&definition.NativeSelfStats is null&&definition.NativeAnyStatusRecoveryLevel is null
                &&definition.NativeSelfStatusRecovery is null&&definition.NativeSelfStatChanges is null&&definition.NativeApcSummon is null&&definition.NativeRaidAttack is null
            ||definition.NativeApcSummon is {} summon&&(!summon.Matches(definition.TemplateId)
                ||LocalPotionNativeApcSummon.Source(definition.TemplateId).Minimum!=definition.MinimumLevel
                ||definition.CooldownGroup!=100||definition.CooldownMilliseconds!=900000||definition.Hp is not null||definition.Mp is not null
                ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null||definition.NativeSelfStatChanges is not null||definition.NativeSelfStats is not null)
            ||definition.NativeSelfStatChanges is {} ordinaryStats&&!ValidNativeSelfStats(ordinaryStats)
            ||definition.NativeAnyStatusRecoveryLevel is >int.MaxValue
            ||definition.NativeAnyStatusRecoveryLevel is not null&&definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatusRecovery is {} cure&&(cure.MaximumLevel>int.MaxValue||cure.Status is not
                (LocalPotionNativeAbnormalStatus.Freeze or LocalPotionNativeAbnormalStatus.Poison or LocalPotionNativeAbnormalStatus.Stun
                    or LocalPotionNativeAbnormalStatus.Blind or LocalPotionNativeAbnormalStatus.Stone or LocalPotionNativeAbnormalStatus.Sleep
                    or LocalPotionNativeAbnormalStatus.Burn or LocalPotionNativeAbnormalStatus.Bleeding or LocalPotionNativeAbnormalStatus.Confuse))
            ||definition.MinimumLevel==0||definition.MaximumLevel<definition.MinimumLevel
            ||definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit)||definition.CooldownMilliseconds>int.MaxValue
            ||character.Job>15||character.Level<definition.MinimumLevel||character.Level>definition.MaximumLevel
            ||(definition.UsableJobs&(1<<character.Job))==0||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Potion identity, level, job or life state is not qualified");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
            ??throw new InvalidDataException("Potion source slot is empty");
        if(definition.WeeklyDeletionDay is {} day&&(day>6||!source.Template.PvfGiftItem
            ||source.Template.WeeklyDeletionDay!=day||source.Attributes.ExpiresAt is null))
            throw new InvalidDataException("Potion source has no frozen resource deletion deadline");
        if(definition.NativeSelfStats is not null&&(source.Template.StackLimit!=5||source.Template.DailyDeletion
            ||source.Template.MinimumLevel!=definition.MinimumLevel||source.Template.UsableJobs!=definition.UsableJobs
            ||source.Template.RelativeLifetimeSeconds!=0||source.Template.ResourceExpiration is not null
            ||source.Template.AccountAfterFirstTrade||source.Template.InitialSealed))
            throw new InvalidDataException("Native Oculus stat potion source has a different acquisition policy");
        if(source.Template.TemplateId!=use.TemplateId||source.Template.Kind!=LocalItemKind.Stackable
            ||source.Template.ResourceHash!=definition.ResourceHash||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Template.FirstBagSlot!=65
            ||source.Attributes.Locked||source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000
            ||source.Template.ResourceExpiration is {} resourceExpiry&&resourceExpiry<=now/1000
            ||!source.Detail.IsEmpty||!LocalItemRules.OrdinaryNew(source))
            throw new InvalidDataException("Potion source, resource identity, expiry, lock or core is not qualified");
        if(definition.AcquisitionTemplate is {} acquired
            &&(source.Template.ResourceExpiration!=acquired.ResourceExpiration||source.Template.RelativeLifetimeSeconds!=acquired.RelativeLifetimeSeconds
                ||source.Template.DailyDeletion!=acquired.DailyDeletion||!LocalItemRules.SameAcquisitionWeekday(source.Template,acquired)
                ||source.Template.FatigueTimeMonthlyDeletion!=acquired.FatigueTimeMonthlyDeletion
                ||(acquired.ResourceExpiration is not null||acquired.RelativeLifetimeSeconds!=0||acquired.DailyDeletion
                    ||acquired.WeeklyDeletionDay is not null||acquired.FatigueTimeMonthlyDeletion)
                    &&source.Attributes.ExpiresAt is null))
            throw new InvalidDataException("Potion source lacks its frozen acquisition lifetime");
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{definition.TemplateId}";
        var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidKey(p.Key)))
            throw new InvalidDataException("Saved potion cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw new InvalidDataException("Potion cooldown has not elapsed");
        var progression=character.Gameplay.Progression;
        uint hp=Recover(progression.Hp,character.Stats.Get("hp_max"),definition.Hp);
        uint mp=Recover(progression.Mp,character.Stats.Get("mp_max"),definition.Mp);
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Potion cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        var profile=character.Gameplay with {Progression=progression with {Hp=hp,Mp=mp},PotionCooldowns=cooldowns};
        if(definition.Wisdom is {} wisdom)profile=LocalWisdomPotionRules.Activate(profile,wisdom,now);
        if(definition.Upgrade is {} upgrade)profile=upgrade.Activate(profile,definition,now,guildMember);
        if(LocalCargoOwl.Matches(use.TemplateId))return new(character with {Gameplay=profile},before);
        var next=LocalTitleItemEvents.Used(character with {Gameplay=profile},source.Template.TemplateId);
        // This is an inventory decrement, not a one-time reward. Quantity and
        // cooldown are the durable facts; do not grow a permanent reward ledger
        // on every potion use or pretend the native reference is a business ID.
        var assets=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return new(next,assets);
    }
    private static bool ValidNativeSelfStats(LocalPotionNativeSelfStatChanges effect)=>effect.DurationMilliseconds is >0 and <=int.MaxValue
        &&!effect.Changes.IsDefaultOrEmpty&&effect.Changes.Length<=12
        &&effect.Changes.Select(c=>c.Stat).Distinct().Count()==effect.Changes.Length
        &&effect.Changes.All(c=>c.Amount>0&&c.Stat is LocalPotionNativeStat.AllActiveStatusResistance
            or LocalPotionNativeStat.PhysicalAttack or LocalPotionNativeStat.MagicalAttack or LocalPotionNativeStat.HpMaximum
            or LocalPotionNativeStat.MpMaximum or LocalPotionNativeStat.MoveSpeed or LocalPotionNativeStat.CastSpeed or LocalPotionNativeStat.AttackSpeed
            or LocalPotionNativeStat.PhysicalDefense or LocalPotionNativeStat.MagicalDefense
            or LocalPotionNativeStat.PhysicalCriticalHit or LocalPotionNativeStat.MagicalCriticalHit);
    private static bool ValidKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _);
    }
    private static uint Recover(uint current,long maximum,LocalPotionRecovery? effect)
    {
        if(maximum is <0 or >uint.MaxValue||current>maximum)throw new InvalidDataException("Potion health snapshot is outside its maximum");
        if(effect is null)return current;
        if(effect.Amount<=0||effect.Percent&&effect.Amount>100||effect.DurationMilliseconds>int.MaxValue
            ||effect.NativeMultiplyThenScale&&!effect.NativeFloatPercent)
            throw new InvalidDataException("Potion recovery definition is invalid");
        decimal amount=effect.Percent?maximum*effect.Amount/100:effect.Amount*HealthUnitsPerPoint;
        if(effect.NativeFloatPercent)
        {
            if(!effect.Percent||!effect.NativeWideMaximum&&maximum>int.MaxValue)
                throw new InvalidDataException("Native recovery requires a signed maximum and percentage effect");
            float nativeAmount=MathF.Truncate(effect.NativeMultiplyThenScale
                ?((float)maximum*(float)effect.Amount)*0.01f
                :(float)maximum*((float)effect.Amount/100f));
            if(nativeAmount>=2147483648f)throw new InvalidDataException("Native recovery amount exceeds signed I32");
            amount=checked((uint)nativeAmount);
        }
        return checked((uint)Math.Min(maximum,current+decimal.Floor(amount)));
    }
}

public sealed class LocalPotionExecutor(ILocalAssetsStore store,ILocalPotionCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null,bool clientDelegatedCombatEnabled=false,Func<ushort,bool>? guildMember=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPotionUseCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalPotionStatus status,string? reason=null)=>new("LocalPotion",new LocalPotionOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalPotionStatus.LeaseLost);
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(!LocalPotionRules.CanUse(account,run,context.Snapshot.Get<LocalTownRecovery>(),context.Snapshot.Get<LocalDungeonSettlementState>()))
            return Reject(LocalPotionStatus.Rejected,"Potion requires a living character in a ready town or loaded dungeon");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalPotionRules.Scene(account,run);
            if(context.Snapshot.Get<LocalPotionReplay>() is {} replay&&replay.Scene==scene&&replay.Request==use
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalPotionStatus.Replay,"Already applied; do not execute the native potion callback twice");
            bool owl=LocalCargoOwl.Matches(use.TemplateId);
            LocalDungeonState? summonRun=null;
            var definition=owl?LocalCargoOwl.Definition(account,assets,run,context.Snapshot.Get<LocalTownRecovery>(),use,out summonRun)
                :catalog.GetPotion(use.TemplateId)??throw new InvalidDataException("Potion resource is unavailable or requires unsupported effects");
            LocalDungeonPotionUses? dungeonUses=null;
            if(!owl&&run?.Definition is {} dungeon&&LocalRevivalRules.Active(account,run))
            {
                uint maximum=catalog.DungeonLimit(use.TemplateId,dungeon.Id);
                if(maximum>0)
                {
                    // All listed potions share the same counter across rooms. A new
                    // entry gets a new RunId. Only the committed outcome publishes it.
                    var prior=context.Snapshot.Get<LocalDungeonPotionUses>();
                    uint used=prior?.RunId==run.RunId&&prior.Dungeon==dungeon.Id?prior.Used:0;
                    if(used>=maximum)return Reject(LocalPotionStatus.Rejected,"Dungeon potion limit reached");
                    dungeonUses=new(run.RunId,dungeon.Id,used+1);
                }
            }
            if(definition.NativeRaidAttack is not null&&(!clientDelegatedCombatEnabled||run is null||run.InCinematicLayer))
                return Reject(LocalPotionStatus.Rejected,"Raid attack potion requires delegated combat in a battle room");
            if(definition.NativeApcSummon is not null&&(!clientDelegatedCombatEnabled||run is null
                ||!LocalRevivalRules.Active(account,run)||run.InCinematicLayer))
                return Reject(LocalPotionStatus.Rejected,"APC summon requires a loaded combat dungeon with local delegated combat enabled");
            long now=(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))();
            var plan=LocalPotionRules.Plan(account,assets,use,definition,now,run,
                definition.Upgrade is {RequiresGuild:true}&&guildMember?.Invoke(account.Selected!.Id)==true);
            if(definition.NativeApcSummon is not null)
                (plan,summonRun)=LocalDungeonSummonRules.Authorize(account,assets,plan,run!,use,definition,now);
            var write=await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var saved=new LocalPotionReplay(scene,use,items.Revision,items.AccountRevision);
                var success=new CommandEffect("LocalPotion",new LocalPotionOutcome(LocalPotionStatus.Used,next,items,Apply:true,Replay:saved)
                    {SummonRun=summonRun,DungeonUses=dungeonUses,TitleUse=LocalTitleConsumable.Used(run,assets,use.Slot)});
                return new("LocalPotion",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalPotionStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalPotionStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalPotionStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalPotionStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalPotionStatus.Rejected,"Potion values exceed supported bounds");}
    }
}
