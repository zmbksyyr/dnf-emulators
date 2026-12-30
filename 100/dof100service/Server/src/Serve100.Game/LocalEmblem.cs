using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalEmblemCatalog
{
    // Native socket-type bits declared by etc/chn_equipmentsockettypelist.etc for one worn slot.
    ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot);
    // Only stackables declaring the socket-opening action supply a material hash.
    string? SocketMaterialHash(uint templateId);
    (ushort WornSlot,byte Rarity,string Hash)? SocketEquipment(uint templateId);
    // Native allowed socket mask from the item's [avatar emblem target type];0 means it is not an emblem.
    int EmblemColor(uint templateId);
}
// Client rows carry the source bag slot, an opaque per-instance reference and the socket index.
public sealed record LocalEmblemSlot(ushort Slot,uint Reference,byte Socket);
public sealed record LocalEmblemRemaining(ushort Slot,uint Count);
public sealed record LocalEmblemCommand(ushort Sequence,byte Space,ushort TargetSlot,uint TargetReference,
    ImmutableArray<LocalEmblemSlot> Rows):SessionCommand;
public sealed record LocalEquipmentEmblemCommand(ushort Sequence,ushort TargetSlot,uint TargetReference,
    ImmutableArray<LocalEmblemSlot> Rows):SessionCommand;
public sealed record LocalEquipmentSocketCommand(ushort Sequence,ushort TargetSlot,uint TargetReference,ushort MaterialSlot):SessionCommand;
public enum LocalEmblemStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }

public sealed record LocalEmblemPlan(LocalEmblemCommand Request,long UsedAt,LocalCharacter Character,LocalAssetsSnapshot Assets,
    ILocalEmblemCatalog Catalog,ImmutableArray<LocalEmblemRemaining> Remaining=default);
public sealed record LocalEquipmentEmblemPlan(LocalEquipmentEmblemCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEmblemCatalog Catalog,ImmutableArray<LocalEmblemRemaining> Remaining=default);
public sealed record LocalEquipmentSocketPlan(LocalEquipmentSocketCommand Request,long UsedAt,LocalCharacter Character,
    LocalAssetsSnapshot Assets,ILocalEmblemCatalog Catalog);

public sealed record LocalEmblemReplay(Guid Owner,long Epoch,int CharacterId,LocalEmblemCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalEquipmentEmblemReplay(Guid Owner,long Epoch,int CharacterId,LocalEquipmentEmblemCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalEquipmentSocketReplay(Guid Owner,long Epoch,int CharacterId,LocalEquipmentSocketCommand Request,long Revision,long AccountRevision):IModuleState;

public sealed record LocalEmblemOutcome(LocalEmblemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEmblemReplay? Replay=null,ImmutableArray<LocalEmblemRemaining> Remaining=default):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEmblemStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public sealed record LocalEquipmentEmblemOutcome(LocalEmblemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEquipmentEmblemReplay? Replay=null,ImmutableArray<LocalEmblemRemaining> Remaining=default):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEmblemStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}
public sealed record LocalEquipmentSocketOutcome(LocalEmblemStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null,LocalEquipmentSocketReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalEmblemStatus.Used&&Assets is not null&&Replay is not null
        ?[Account,Assets,Replay]:[];
}

public static partial class LocalEmblemRules
{
    // 201 embeds up to five avatar-bag emblems into one avatar's native sockets.
    public static LocalEmblemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemCommand request,
        ILocalEmblemCatalog catalog,long now)
    {
        var character=RequireTownCharacter(account,before,now,"Emblem");
        if(request.Rows.Length is <1 or >5)throw new InvalidDataException("Emblem request exceeds its native socket batch");
        LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
        var target=character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==request.Space&&x.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Emblem target is not in the selected avatar list");
        if(target.Template.Kind!=LocalSpecialItemKind.Avatar||target.Avatar is not {} detail
            ||target.Template.ResourceExpiration is {} deadline&&deadline<=now
            ||target.Attributes.Locked||target.Attributes.ExpiresAt is {} expiry&&expiry<=now)
            throw new InvalidDataException("Emblem requires a matching unlocked avatar in its list");
        if(detail.Sockets.Length%6!=0||detail.Sockets.Length>30)throw new InvalidDataException("Avatar socket layout is invalid");
        int sockets=detail.Sockets.Length/6;
        var inventory=LocalItemRules.All(before).Where(x=>x.Location==0).ToArray();
        // One stack may feed several sockets in the same request, so debits are
        // aggregated per source instance instead of one full-count expect each.
        var debits=new Dictionary<Guid,(LocalItemAsset Source,uint Count)>();var seenSockets=new HashSet<byte>();
        var layout=detail.Sockets.ToArray();
        foreach(var row in request.Rows)
        {
            if(row.Socket>=sockets)throw new InvalidDataException("Emblem socket index exceeds the avatar layout");
            if(!seenSockets.Add(row.Socket))throw new InvalidDataException("Emblem request repeats a socket");
            var source=inventory.SingleOrDefault(x=>x.Slot==row.Slot)??throw new InvalidDataException("Emblem source slot is empty");
            RequireEmblemSource(source,now);
            ushort type=BinaryPrimitives.ReadUInt16LittleEndian(layout.AsSpan(row.Socket*6,2));
            if(!LocalEmblemRules.Matches(type,catalog.EmblemColor(source.Template.TemplateId)))
                throw new InvalidDataException("Emblem color does not match its avatar socket");
            if(BinaryPrimitives.ReadInt32LittleEndian(layout.AsSpan(row.Socket*6+2,4))>=0)
                throw new InvalidDataException("Avatar socket already holds an emblem");
            BinaryPrimitives.WriteInt32LittleEndian(layout.AsSpan(row.Socket*6+2,4),checked((int)source.Template.TemplateId));
            debits[source.InstanceId]=debits.TryGetValue(source.InstanceId,out var used)
                ?(source,checked(used.Count+1)):(source,1);
        }
        var debitRows=debits.Values.Select(x=>new LocalAssetDebit(x.Source.InstanceId,x.Count,x.Source)).ToImmutableArray();
        var updated=detail with {Sockets=layout.ToImmutableArray()};
        var nextCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=character.Gameplay.SpecialAssets with
            {Items=character.Gameplay.SpecialAssets.Items.Select(x=>x.InstanceId==target.InstanceId?target with {Avatar=updated}:x).ToImmutableArray()}}};
        var next=LocalAssetsRules.PlanChange(account,before,debitRows,[],new(),nextCharacter:nextCharacter);
        return new(request,now,nextCharacter,next,catalog,Remaining(inventory,request.Rows));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEmblemPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!expected.Remaining.SequenceEqual(plan.Remaining))
            throw new InvalidDataException("Emblem plan alters unrelated assets, avatar identity or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets,socketedAvatars:SocketedAvatars(plan));
    }
    public static ImmutableHashSet<Guid> SocketedAvatars(LocalEmblemPlan plan)
    {
        var row=plan.Character.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==plan.Request.Space&&x.Slot==plan.Request.TargetSlot);
        return row is null?ImmutableHashSet<Guid>.Empty:ImmutableHashSet.Create(LocalSpecialAssetsRules.DetailIdentity(row));
    }
    public static ImmutableHashSet<Guid> SocketedItems(LocalEmblemPlan plan)=>ImmutableHashSet<Guid>.Empty;
    internal static LocalCharacter RequireTownCharacter(LocalAccountSnapshot account,LocalAssetsSnapshot before,long now,string name)
    {
        if(!before.Current(account))throw new LocalEntryLeaseException();
        var character=account.Selected??throw new InvalidDataException(name+" requires a selected character");
        if(account.Phase!=LocalEntryPhase.TownReady||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0||now<=0)
            throw new InvalidDataException(name+" requires a living town character");
        return character;
    }
    internal static void RequireEmblemSource(LocalItemAsset source,long now)
    {
        if(!LocalEmblemRules.IsEmblem(source.Template)||source.Count==0
            ||source.Template.ResourceExpiration is {} deadline&&deadline<=now
            ||source.InstanceId==Guid.Empty||source.Attributes.Locked||source.Attributes.ExpiresAt is {} end&&end<=now)
            throw new InvalidDataException("Emblem source is not an unlocked emblem");
    }
    internal static ImmutableArray<LocalEmblemRemaining> Remaining(IEnumerable<LocalItemAsset> inventory,IEnumerable<LocalEmblemSlot> rows)
    {
        var used=new Dictionary<ushort,uint>();foreach(var row in rows)used[row.Slot]=checked(used.GetValueOrDefault(row.Slot)+1);
        return used.OrderBy(pair=>pair.Key).Select(pair=>new LocalEmblemRemaining(pair.Key,
            checked(inventory.Single(x=>x.Slot==pair.Key).Count-pair.Value))).ToImmutableArray();
    }
}

public static class LocalEquipmentEmblemRules
{
    public const byte FirstEmblemOffset=61,SecondEmblemOffset=65;
    // 907 embeds emblems into the native socket block of an ordinary equipment row in the main bag.
    public static LocalEquipmentEmblemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentEmblemCommand request,
        ILocalEmblemCatalog catalog,long now)
    {
        var character=LocalEmblemRules.RequireTownCharacter(account,before,now,"Equipment emblem");
        if(request.Rows.Length is <1 or >2)throw new InvalidDataException("Equipment emblem request exceeds its native socket batch");
        var inventory=LocalItemRules.All(before).ToList();
        var target=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Equipment emblem target slot is empty");
        if(target.Template.Kind!=LocalItemKind.Equipment
            ||target.Template.ResourceExpiration is {} deadline&&deadline<=now
            ||target.Attributes.Locked||target.Attributes.ExpiresAt is {} expiry&&expiry<=now||target.Raw119.Length!=119)
            throw new InvalidDataException("Equipment emblem requires a matching unlocked equipment in the main bag");
        int sockets=target.Raw119[60];
        if(sockets is <1 or >2)throw new InvalidDataException("Equipment has no opened emblem socket");
        var types=catalog.EquipmentSocketTypes(target.Template.WornSlot);
        if(types.Length!=sockets)throw new InvalidDataException("Equipment socket types disagree with its opened sockets");
        var seenSockets=new HashSet<byte>();var raw=target.Raw119.ToArray();
        // Like C201, C907 can fill both sockets from a single stack.
        var debits=new Dictionary<Guid,(LocalItemAsset Source,uint Count)>();
        foreach(var row in request.Rows)
        {
            if(row.Socket>=sockets)throw new InvalidDataException("Equipment emblem socket index exceeds the opened sockets");
            if(!seenSockets.Add(row.Socket))throw new InvalidDataException("Equipment emblem request repeats a socket");
            var source=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==row.Slot)
                ??throw new InvalidDataException("Equipment emblem source slot is empty");
            LocalEmblemRules.RequireEmblemSource(source,now);
            if(!LocalEmblemRules.Matches(types[row.Socket],catalog.EmblemColor(source.Template.TemplateId)))
                throw new InvalidDataException("Emblem color does not match the equipment socket");
            var socket=raw.AsSpan(FirstEmblemOffset+row.Socket*4,4);
            if(BinaryPrimitives.ReadUInt32LittleEndian(socket)==source.Template.TemplateId)
                throw new InvalidDataException("Equipment socket already holds this emblem");
            BinaryPrimitives.WriteUInt32LittleEndian(socket,source.Template.TemplateId);
            debits[source.InstanceId]=debits.TryGetValue(source.InstanceId,out var used)
                ?(source,checked(used.Count+1)):(source,1);
        }
        inventory[inventory.IndexOf(target)]=target with {Raw119=raw.ToImmutableArray()};
        var staged=LocalItemRules.WithItems(before,inventory);
        var debitRows=debits.Values.Select(x=>new LocalAssetDebit(x.Source.InstanceId,x.Count,x.Source)).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,staged,debitRows,[],new());
        return new(request,now,character,next,catalog,LocalEmblemRules.Remaining(inventory.Where(x=>x.Location==0),request.Rows));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentEmblemPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            ||!expected.Remaining.SequenceEqual(plan.Remaining))
            throw new InvalidDataException("Equipment emblem plan alters unrelated assets or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets,socketedItems:SocketedItems(plan));
    }
    public static ImmutableHashSet<Guid> SocketedItems(LocalEquipmentEmblemPlan plan)
    {
        var row=LocalItemRules.All(plan.Assets).SingleOrDefault(x=>x.Location==0&&x.Slot==plan.Request.TargetSlot);
        return row is null?ImmutableHashSet<Guid>.Empty:ImmutableHashSet.Create(row.InstanceId);
    }
}

public static class LocalEquipmentSocketRules
{
    public const uint MaterialTemplate=2749124;
    // 908 writes the ETC-declared socket layout into an equipment row that has no opened socket.
    public static LocalEquipmentSocketPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentSocketCommand request,
        ILocalEmblemCatalog catalog,long now)
    {
        var character=LocalEmblemRules.RequireTownCharacter(account,before,now,"Equipment socket");
        var inventory=LocalItemRules.All(before).ToList();
        var target=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==request.TargetSlot)
            ??throw new InvalidDataException("Equipment socket target slot is empty");
        if(target.Template.Kind!=LocalItemKind.Equipment||!target.Template.WornSlotIsNative||!LocalItemQuickSlots.OpenInventory(target,before)
            ||target.Template.ResourceExpiration is {} deadline&&deadline<=now
            ||target.Attributes.Locked||target.Attributes.ExpiresAt is {} expiry&&expiry<=now||target.Raw119.Length!=119)
            throw new InvalidDataException("Equipment socket requires a matching unlocked equipment in the main bag");
        if(target.Raw119[60]!=0)throw new InvalidDataException("Equipment already has an opened emblem socket");
        if(catalog.SocketEquipment(target.Template.TemplateId) is not {} equipment||equipment.Rarity<2
            ||equipment.WornSlot!=target.Template.WornSlot||equipment.Hash!=target.Template.ResourceHash)
            throw new InvalidDataException("Equipment socket requires rare or better equipment of a matching type");
        var types=catalog.EquipmentSocketTypes(target.Template.WornSlot);
        if(types.Length is <1 or >2)throw new InvalidDataException("Equipment worn slot declares no native emblem socket");
        var material=inventory.SingleOrDefault(x=>x.Location==0&&x.Slot==request.MaterialSlot)
            ??throw new InvalidDataException("Equipment socket material slot is empty");
        if(material.Template is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120}
            ||material.Count==0||!LocalItemQuickSlots.OpenInventory(material,before)
            ||character.Level<material.Template.MinimumLevel||character.Job>=16||(material.Template.UsableJobs&(1<<character.Job))==0
            ||material.Template.ResourceExpiration is {} materialEnd&&materialEnd<=now
            ||material.InstanceId==Guid.Empty||material.Attributes.Locked||material.Attributes.ExpiresAt is {} end&&end<=now
            ||catalog.SocketMaterialHash(material.Template.TemplateId) is not {} hash||hash!=material.Template.ResourceHash)
            throw new InvalidDataException("Equipment socket requires its native socket-opening device");
        if(material.InstanceId==target.InstanceId)throw new InvalidDataException("Equipment socket material must be another slot");
        var raw=target.Raw119.ToArray();raw[60]=checked((byte)types.Length);
        for(int i=0;i<2;i++)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(LocalEquipmentEmblemRules.FirstEmblemOffset+i*4,4),-1);
        inventory[inventory.IndexOf(target)]=target with {Raw119=raw.ToImmutableArray()};
        var staged=LocalItemRules.WithItems(before,inventory);
        var next=LocalAssetMutations.PlanChange(account,staged,[new(material.InstanceId,1,material)],[],new());
        return new(request,now,character,next,catalog);
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentSocketPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Equipment socket plan alters unrelated assets or profile");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets,socketedItems:SocketedItems(plan));
    }
    public static ImmutableHashSet<Guid> SocketedItems(LocalEquipmentSocketPlan plan)
    {
        var row=LocalItemRules.All(plan.Assets).SingleOrDefault(x=>x.Location==0&&x.Slot==plan.Request.TargetSlot);
        return row is null?ImmutableHashSet<Guid>.Empty:ImmutableHashSet.Create(row.InstanceId);
    }
}

public sealed class LocalEmblemExecutor(ILocalAssetsStore store,ILocalEmblemCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEmblemCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEmblemStatus status,string? reason=null)=>new("LocalEmblem",new LocalEmblemOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEmblemStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalEmblemStatus.Rejected,"Emblem requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEmblemReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&(replay.Request with {Rows=use.Rows})==use
                &&replay.Request.Rows.AsSpan().SequenceEqual(use.Rows.AsSpan())
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalEmblemStatus.Replay,"Emblem already applied");
            var plan=LocalEmblemRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))());
            var write=await store.PrepareAvatarEmblemAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalEmblem",new LocalEmblemOutcome(LocalEmblemStatus.Used,next,items,Remaining:plan.Remaining,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalEmblem",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalEmblemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEmblemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEmblemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEmblemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalEmblemStatus.Rejected,"Emblem values exceed supported bounds");}
    }
}

public sealed class LocalEquipmentEmblemExecutor(ILocalAssetsStore store,ILocalEmblemCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEquipmentEmblemCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEmblemStatus status,string? reason=null)=>new("LocalEquipmentEmblem",new LocalEquipmentEmblemOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEmblemStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalEmblemStatus.Rejected,"Equipment emblem requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEquipmentEmblemReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&(replay.Request with {Rows=use.Rows})==use
                &&replay.Request.Rows.AsSpan().SequenceEqual(use.Rows.AsSpan())
                &&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalEmblemStatus.Replay,"Equipment emblem already applied");
            var plan=LocalEquipmentEmblemRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))());
            var write=await store.PrepareEquipmentEmblemAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalEquipmentEmblem",new LocalEquipmentEmblemOutcome(LocalEmblemStatus.Used,next,items,
                    Remaining:plan.Remaining,Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalEquipmentEmblem",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalEmblemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEmblemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEmblemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEmblemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalEmblemStatus.Rejected,"Equipment emblem values exceed supported bounds");}
    }
}

public sealed class LocalEquipmentSocketExecutor(ILocalAssetsStore store,ILocalEmblemCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEquipmentSocketCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalEmblemStatus status,string? reason=null)=>new("LocalEquipmentSocket",new LocalEquipmentSocketOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalEmblemStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalEmblemStatus.Rejected,"Equipment socket requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalEquipmentSocketReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalEmblemStatus.Replay,"Equipment socket already opened");
            var plan=LocalEquipmentSocketRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))());
            var write=await store.PrepareEquipmentSocketAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalEquipmentSocket",new LocalEquipmentSocketOutcome(LocalEmblemStatus.Used,next,items,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision)));
                return new("LocalEquipmentSocket",Prepared:new LocalDungeonPreparedEffect(write,success,
                    Reject(LocalEmblemStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalEmblemStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalEmblemStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalEmblemStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalEmblemStatus.Rejected,"Equipment socket values exceed supported bounds");}
    }
}
