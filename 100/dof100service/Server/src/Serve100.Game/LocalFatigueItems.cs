using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record LocalFatigueItemDefinition(LocalItemTemplate Template,ushort Amount,byte MaximumLevel,
    uint CooldownMilliseconds,uint? CooldownGroup,ImmutableArray<string> UsablePlaces)
{
    public byte DailyLimit { get; init; }
}
public sealed record LocalFatigueItemUse(long Day,byte Count);
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalFatigueItemUse> FatigueItemUses { get; init; }=ImmutableDictionary<uint,LocalFatigueItemUse>.Empty;
}
public interface ILocalFatigueItemCatalog { LocalFatigueItemDefinition? GetFatigueItem(uint template); }
public sealed record LocalFatigueItemCommand(ushort Sequence,ushort Slot,byte List,uint Reserved0=0,
    uint Action=58,uint Reserved1=0,uint Reserved2=0) : SessionCommand;
public enum LocalFatigueItemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalFatigueItemReplay(string Scene,LocalFatigueItemCommand Request,long Revision,long AccountRevision) : IModuleState;
public sealed record LocalFatigueItemOutcome(LocalFatigueItemStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,bool Apply=false,LocalFatigueItemReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public sealed record LocalFatigueItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

public static class LocalFatigueItemRules
{
    public const ushort NativeMaximum=156;
    public static bool CanUse(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
        =>account.Phase==LocalEntryPhase.TownReady&&(run is null||run.Phase==LocalDungeonPhase.Idle)
            &&recovery?.Current(account)!=true&&account.Selected is {Gameplay.Initialized:true} c
            &&c.Gameplay.Progression.Hp>0;
    public static string Scene(LocalAccountSnapshot account)
        =>$"{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}";

    public static LocalFatigueItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalFatigueItemCommand use,LocalFatigueItemDefinition definition,ILocalTownRoutes towns,long now,
        LocalDungeonState? run=null,LocalTownRecovery? recovery=null)
    {
        var c=account.Selected??throw new InvalidDataException("Fatigue item requires a selected character");
        if(!CanUse(account,run,recovery))throw new InvalidDataException("Fatigue item requires a living character in a ready town");
        var template=definition.Template;
        if(now<=0||use.List!=0||use.Action!=58||use.Reserved0!=0||use.Reserved1!=0||use.Reserved2!=0
            ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
            ||template.FirstBagSlot!=65||template.LastBagSlot!=120||template.ResourceHash is not {Length:64}
            ||!template.ResourceHash.All(Uri.IsHexDigit)||definition.Amount is 0 or >NativeMaximum
            ||definition.CooldownMilliseconds>int.MaxValue||definition.MaximumLevel<template.MinimumLevel
            ||definition.MaximumLevel>100||c.Job>15||c.Level<template.MinimumLevel||c.Level>definition.MaximumLevel
            ||(template.UsableJobs&(1<<c.Job))==0)
            throw new InvalidDataException("Fatigue item identity, arguments, level or job are not qualified");
        string place=towns.IsRoom(c.Town,c.Area)?"seria room":"village";
        if(!towns.AllowsPosition(c,LocalTownRules.Point(c))||definition.UsablePlaces.IsDefaultOrEmpty
            ||definition.UsablePlaces.Any(p=>p is not ("village" or "seria room"))||!definition.UsablePlaces.Contains(place))
            throw new InvalidDataException("Fatigue item cannot be used in this town scene");
        var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
            ??throw new InvalidDataException("Fatigue item source slot is empty");
        bool lifetime=template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null;
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked
            ||source.Attributes.ExpiresAt is {} expiry&&expiry<=now/1000
            ||template.ResourceExpiration is {} resourceExpiry&&resourceExpiry<=now/1000
            ||lifetime&&source.Attributes.ExpiresAt is null||!source.Detail.IsEmpty||!LocalItemRules.OrdinaryNew(source))
            throw new InvalidDataException("Fatigue item source, frozen resource, lifetime, lock or core is not qualified");
        string key=definition.CooldownGroup is {} group?$"group:{group}":$"item:{template.TemplateId}";
        var cooldowns=c.Gameplay.PotionCooldowns;
        if(cooldowns is null||cooldowns.Count>4096||cooldowns.Any(p=>p.Value<0||p.Key.Length>32||!ValidKey(p.Key)))
            throw new InvalidDataException("Saved consumable cooldown state is invalid");
        if(cooldowns.GetValueOrDefault(key)>now)throw new InvalidDataException("Fatigue item cooldown has not elapsed");
        // Refresh the existing daily owner before applying the native fixed-156
        // eligibility check. A rollover cannot turn a full bar into a paid use.
        var progression=LocalProgressionRules.RefreshFatigue(c.Gameplay.Progression,DateTimeOffset.FromUnixTimeMilliseconds(now));
        uint restored=(uint)progression.Fatigue+definition.Amount;
        if(restored>NativeMaximum||restored>progression.FatigueLimit)
            throw new InvalidDataException("Fatigue item would exceed the native maximum or saved fatigue limit");
        var uses=c.Gameplay.FatigueItemUses;
        if(definition.DailyLimit>0)
        {
            long day=LocalProgressionRules.DayKey(DateTimeOffset.FromUnixTimeMilliseconds(now));
            if(uses is null||uses.Count>4096||uses.Any(p=>p.Key is 0 or uint.MaxValue||p.Value is null||p.Value.Day<=0))
                throw new InvalidDataException("Saved fatigue item use counts are invalid");
            var old=uses.GetValueOrDefault(template.TemplateId);
            if(old is not null&&old.Day>day)throw new InvalidDataException("Fatigue item use day is ahead of the server calendar");
            byte count=old?.Day==day?old.Count:(byte)0;
            if(count>=definition.DailyLimit)throw new InvalidDataException("Fatigue item daily use limit has been reached");
            // Per-character/template daily policy shares the fatigue 06:00 boundary.
            // Keep future rows fail-closed; expired rows have no remaining entitlement.
            uses=uses.Where(p=>p.Value.Day>=day).ToImmutableDictionary();
            if(uses.Count>=4096&&!uses.ContainsKey(template.TemplateId))throw new InvalidDataException("Fatigue item use count capacity is full");
            uses=uses.SetItem(template.TemplateId,new(day,checked((byte)(count+1))));
        }
        cooldowns=cooldowns.Where(p=>p.Value>now).ToImmutableDictionary();
        if(definition.CooldownMilliseconds>0)
        {
            if(cooldowns.Count>=4096&&!cooldowns.ContainsKey(key))throw new InvalidDataException("Consumable cooldown capacity is full");
            cooldowns=cooldowns.SetItem(key,checked(now+definition.CooldownMilliseconds));
        }
        var next=c with {Gameplay=c.Gameplay with
            {Progression=progression with {Fatigue=(ushort)restored},PotionCooldowns=cooldowns,FatigueItemUses=uses}};
        var assets=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source)],[],new(),nextCharacter:next);
        return new(next,assets);
    }
    private static bool ValidKey(string key)
    {
        int at=key.StartsWith("group:",StringComparison.Ordinal)?6:key.StartsWith("item:",StringComparison.Ordinal)?5:-1;
        return at>0&&uint.TryParse(key.AsSpan(at),NumberStyles.None,CultureInfo.InvariantCulture,out _);
    }
}

public sealed class LocalFatigueItemExecutor(ILocalAssetsStore store,ILocalFatigueItemCatalog catalog,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<long>? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalFatigueItemCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>();var recovery=context.Snapshot.Get<LocalTownRecovery>();
        CommandEffect Reject(LocalFatigueItemStatus status,string? reason=null)=>new("LocalFatigueItem",new LocalFatigueItemOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalFatigueItemStatus.LeaseLost);
        if(!LocalFatigueItemRules.CanUse(account,run,recovery))return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item requires a living character in a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            string scene=LocalFatigueItemRules.Scene(account);
            if(context.Snapshot.Get<LocalFatigueItemReplay>() is {} replay&&replay.Scene==scene&&replay.Request==use
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalFatigueItemStatus.Replay,"Already applied; return authoritative fatigue without debiting the native source twice");
            var source=LocalItemRules.All(assets).SingleOrDefault(i=>i.Location==0&&i.Slot==use.Slot)
                ??throw new InvalidDataException("Fatigue item source slot is empty");
            var definition=catalog.GetFatigueItem(source.Template.TemplateId)
                ??throw new InvalidDataException("Fatigue item resource is unavailable or requires another action owner");
            var plan=LocalFatigueItemRules.Plan(account,assets,use,definition,towns,
                (clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(),run,recovery);
            var write=await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var replayed=new LocalFatigueItemReplay(scene,use,items.Revision,items.AccountRevision);
                var success=new CommandEffect("LocalFatigueItem",new LocalFatigueItemOutcome(LocalFatigueItemStatus.Used,
                    next,items,Apply:true,Replay:replayed));
                return new("LocalFatigueItem",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalFatigueItemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalFatigueItemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalFatigueItemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalFatigueItemStatus.Rejected,ex.Message);}
        catch(ArgumentOutOfRangeException){return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item clock is outside the supported calendar");}
        catch(OverflowException){return Reject(LocalFatigueItemStatus.Rejected,"Fatigue item values exceed supported bounds");}
    }
}
