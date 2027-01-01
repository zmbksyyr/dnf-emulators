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
public sealed record LocalPotionNativeApcSummon(uint ActorCode,byte Level,uint DurationMilliseconds,int NativeFlag)
{
    public bool Supported=>ActorCode>0&&Level>0&&DurationMilliseconds is >0 and <=int.MaxValue;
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
    // 无限次使用的道具不扣数量，只计冷却。
    public bool Unlimited { get; init; }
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
        if(LocalWeiyangRules.ConsumablesDisabled(run))throw LocalUseItemRules.Refuse("本次未央幻境的司南词条禁止使用消耗品。");
        bool townEffect=definition.Wisdom is not null||definition.Upgrade is not null;
        if(townEffect&&(account.Phase!=LocalEntryPhase.TownReady||run is {Phase:not LocalDungeonPhase.Idle}
            ||definition.Wisdom is not null&&definition.Upgrade is not null||definition.Dungeons is not {Count:0}
            ||definition.Hp is not null||definition.Mp is not null||definition.NativeSelfStats is not null
            ||definition.NativeAnyStatusRecoveryLevel is not null||definition.NativeSelfStatusRecovery is not null
            ||definition.NativeSelfStatChanges is not null||definition.NativeApcSummon is not null))
            throw new InvalidDataException("Town potions require a single qualified effect outside a dungeon");
        // 场景限制来自 PVF 的可使用场所和副本列表。
        if(definition.Dungeons is null||(definition.DungeonOnly||!definition.Dungeons.IsEmpty)
            &&(run is null||!LocalRevivalRules.Active(account,run)||run.Death is not null||run.Definition is null
                ||!definition.Dungeons.IsEmpty&&!definition.Dungeons.Contains(run.Definition.Id)))
            throw LocalUseItemRules.Refuse("该道具只能在指定副本内使用。");
        if(now<=0||use.List!=0||use.TemplateId!=definition.TemplateId||definition.CooldownMilliseconds>int.MaxValue
            ||definition.NativeSelfStatChanges is {} ordinaryStats&&!ValidNativeSelfStats(ordinaryStats)
            ||character.Job>15||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Potion request or life state is not qualified");
        LocalUseItemRules.RequireCharacter(character,definition.MinimumLevel,definition.MaximumLevel,definition.UsableJobs);
        var source=LocalUseItemRules.Source(before,use.Slot,use.TemplateId,now);
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{definition.TemplateId}";
        var cooldowns=character.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidKey(p.Key)))
            throw new InvalidDataException("Saved potion cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw LocalUseItemRules.Refuse("道具冷却中，请稍后再用。");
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
        if(definition.Unlimited||LocalCargoOwl.Matches(use.TemplateId))return new(character with {Gameplay=profile},before);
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
                :catalog.GetPotion(use.TemplateId)??throw LocalUseItemRules.Refuse("服务端还没有这个道具的功能，道具已保留。");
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
                    if(used>=maximum)return Reject(LocalPotionStatus.Rejected,"本副本内该道具的使用次数已用完。");
                    dungeonUses=new(run.RunId,dungeon.Id,used+1);
                }
            }
            if(definition.NativeRaidAttack is not null&&(!clientDelegatedCombatEnabled||run is null||run.InCinematicLayer))
                return Reject(LocalPotionStatus.Rejected,"该道具只能在副本战斗中使用。");
            if(definition.NativeApcSummon is not null&&(!clientDelegatedCombatEnabled||run is null
                ||!LocalRevivalRules.Active(account,run)||run.InCinematicLayer))
                return Reject(LocalPotionStatus.Rejected,"该道具只能在副本战斗中使用。");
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
