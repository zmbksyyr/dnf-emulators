using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalBuffRegistration(ushort Skill,ImmutableDictionary<byte,Guid> Items);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalBuffRegistration? BuffRegistration {get;init;}
}
public sealed record LocalBuffRegistrationCommand(ushort Skill,byte Part,byte List,ushort Slot):SessionCommand;
public sealed record LocalBuffRegistrationSlot(byte Part,byte List,ushort Slot);

public static class LocalBuffRegistrationRules
{
    public const byte PartCount=38,NoList=49;
    public static void Validate(LocalBuffRegistration? state)
    {
        if(state is not null&&(state.Items is null||state.Items.Count>PartCount
            ||state.Items.Any(p=>p.Key>=PartCount||p.Value==Guid.Empty)
            ||state.Items.Values.Distinct().Count()!=state.Items.Count))
            throw new InvalidDataException("Invalid saved buff registration");
    }
    public static bool Same(LocalBuffRegistration? a,LocalBuffRegistration? b)=>a==b
        ||a is not null&&b is not null&&a.Skill==b.Skill&&a.Items.Count==b.Items.Count
            &&a.Items.All(p=>b.Items.TryGetValue(p.Key,out var id)&&id==p.Value);
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalBuffRegistrationCommand command,ILocalSkillCatalog skills,long now)
    {
        LocalAssetsRules.Validate(assets,account);
        var character=account.Selected??throw new InvalidDataException("No selected character");
        var saved=character.Gameplay.BuffRegistration;Validate(saved);
        if(!character.Gameplay.Initialized||!assets.Current(account))throw new InvalidDataException("Character is not ready");
        // This is a saved preference, not a skill grant or a new damage rule.
        if(command.Skill!=0&&(!character.Gameplay.Skills.Any(s=>s.Id==command.Skill&&s.Level>0)
            ||skills.Get(character.Job,command.Skill) is not {Active:true}))
            throw new InvalidDataException("Buff selection must reference a learned active skill");
        bool selection=command.Part==PartCount&&command.List==NoList&&command.Slot==ushort.MaxValue;
        if(!selection&&command.Part>=PartCount)throw new InvalidDataException("Unsupported buff registration part");
        if(!selection&&saved is not null&&command.Skill!=saved.Skill)
            throw new InvalidDataException("Buff selection changed; refresh the registered equipment");
        var items=saved?.Items??ImmutableDictionary<byte,Guid>.Empty;
        if(!selection)
        {
            if(command.List==NoList&&command.Slot==ushort.MaxValue)items=items.Remove(command.Part);
            else
            {
                var source=Sources(account,assets,now).SingleOrDefault(s=>s.List==command.List&&s.Slot==command.Slot
                    &&s.Part==command.Part)??throw new InvalidDataException("Registered equipment source is unavailable or has another part");
                items=items.SetItem(command.Part,source.Id);
            }
        }
        LocalBuffRegistration? next=command.Skill==0&&items.IsEmpty?null:new(command.Skill,items);
        Validate(next);
        return Same(saved,next)?character:character with {Gameplay=character.Gameplay with {BuffRegistration=next}};
    }
    // Resolve the current location of the original complete instance. Slots and
    // template IDs are never durable identities; missing/expired items stay absent.
    // 成品服 C19 把登记装备移入个人仓库后仍以 list2 投影（对拍 20261231），
    // 因此仓库（list2/12）也参与解析，不再只限背包与穿戴。
    public static ImmutableArray<LocalBuffRegistrationSlot> Slots(LocalAccountSnapshot account,LocalAssetsSnapshot assets,long now,out long refresh)
    {
        refresh=long.MaxValue;
        var state=account.Selected?.Gameplay.BuffRegistration;Validate(state);
        if(state is null||state.Items.Count==0)return [];
        var sources=Sources(account,assets,now).ToDictionary(s=>s.Id);
        var result=ImmutableArray.CreateBuilder<LocalBuffRegistrationSlot>();
        foreach(var (part,id) in state.Items.OrderBy(p=>p.Key))
            if(sources.TryGetValue(id,out var source)&&source.Part==part)
            {
                result.Add(new(part,source.List,source.Slot));
                refresh=Math.Min(refresh,source.Until);
            }
        return result.ToImmutable();
    }
    private sealed record Source(Guid Id,byte Part,byte List,ushort Slot,long Until);
    private static IEnumerable<Source> Sources(LocalAccountSnapshot account,LocalAssetsSnapshot assets,long now)
    {
        var character=account.Selected!;
        foreach(var row in LocalItemRules.All(assets))
            // SkillSwitchCN.SwitchPart: a worn source must be in the requested
            // part. A saber equipped in slot 24 is not the main weapon (12).
            if((row.Location is 0 or 2 or 12||row.Location==3&&row.Slot==row.Template.WornSlot)
                &&row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
                &&row.Template.WornSlot is >=12 and <=23 or 25
                &&(row.Template.Kind==LocalItemKind.Weapon||row.Template.WornSlotIsNative)
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now)
                &&LocalAssetsRules.WearerAllows(account,row,row.Template.WornSlot,now,true))
            {
                long until=row.Attributes.ExpiresAt??long.MaxValue;
                if(character.Level<row.Template.MinimumLevel)until=Math.Min(until,account.Premium.ConquerorExpiresAt);
                yield return new(row.InstanceId,(byte)row.Template.WornSlot,row.Location,row.Slot,until);
            }
        foreach(var row in character.Gameplay.SpecialAssets.Items)
            if(row.Template.Kind is LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet
                &&row.Location is 1 or 3 or 7&&row.Template.WornSlot<PartCount
                &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now))
                yield return new(row.InstanceId,(byte)row.Template.WornSlot,row.Location,row.Slot,row.Attributes.ExpiresAt??long.MaxValue);
    }
}

public sealed class LocalBuffRegistrationExecutor(ILocalAssetsStore store,ILocalSkillCatalog skills,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalBuffRegistrationCommand registration)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalGameplayStatus status,string? reason=null)=>new("LocalBuffRegistration",new LocalGameplayOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalGameplayStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalGameplayStatus.Rejected,"Buff registration requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var character=LocalBuffRegistrationRules.Plan(account,assets,registration,skills,(clock??(()=>DateTimeOffset.UtcNow))().ToUnixTimeSeconds());
            if(ReferenceEquals(character,account.Selected))return Reject(LocalGameplayStatus.Unchanged);
            var write=await store.PrepareGameplayChangeAsync(account,assets,character,assets,token);
            try{return new("LocalBuffRegistration",Prepared:new LocalGameplayPrepared(write,account,assets,character,assets,
                (next,items)=>new(LocalGameplayStatus.Accepted,next,items,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException e){return Reject(LocalGameplayStatus.PersistenceFailure,e.Phase);}
        catch(InvalidDataException e){return Reject(LocalGameplayStatus.Rejected,e.Message);}
    }
}
