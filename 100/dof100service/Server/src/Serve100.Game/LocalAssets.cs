using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>A single ordinary weapon instance; list0 bag or native list3/slot12 wear.</summary>
public sealed record LocalWeaponAsset(LocalEquippedWeapon Weapon, byte Location, ushort Slot, ImmutableArray<byte> Raw119,
    LocalItemAttributes? Attributes=null, ImmutableArray<byte> Detail=default);
public sealed record LocalAssetMove(ushort Sequence, byte SourceList, ushort SourceSlot, uint SourceTemplate, uint Count,
    byte DestinationList, ushort DestinationSlot, uint DestinationTemplate, uint DestinationStack,
    uint ActorIndex, byte State0, byte State1);
public sealed record LocalAssetMoveResult(byte SourceList, ushort SourceSlot, uint Count, byte DestinationList, ushort DestinationSlot);
public sealed record LocalAssetMoveReceipt(LocalAssetMove Request, LocalAssetMoveResult Result, long Revision);
public sealed record LocalAssetsSnapshot(Guid Owner, long Epoch, ushort CharacterId, long Revision,
    ImmutableArray<LocalWeaponAsset> Weapons, LocalAssetMoveReceipt? LastMove=null) : IModuleState
{
    public ImmutableArray<LocalItemAsset> Items { get; init; } = [];
    public long Gold { get; init; }
    public long Coin { get; init; }
    public long Cera { get; init; }
    public long AccountRevision { get; init; }
    public ushort PersonalCargoCapacity { get; init; } = 152;
    public ushort AccountCargoCapacity { get; init; }
    public ImmutableDictionary<string,LocalRewardReceipt> Receipts { get; init; } = ImmutableDictionary<string,LocalRewardReceipt>.Empty;
    public bool Current(LocalAccountSnapshot account)=>account.Selected is {} character
        && Owner==account.OwnerGuid && Epoch==account.Epoch && CharacterId==character.Id && Revision==character.Revision;
    public LocalEquippedWeapon? Equipped=>Weapons.SingleOrDefault(w=>w.Location==3)?.Weapon;
    public ImmutableArray<LocalItemAsset> Worn=>LocalItemRules.All(this).Where(row=>row.Location==3).OrderBy(row=>row.Slot).ToImmutableArray();
}
public enum LocalAssetsStatus { Projected, Moved, Replayed, Rejected, LeaseLost, PersistenceFailure }
public sealed record LocalAssetsOutcome(LocalAssetsStatus Result, LocalAccountSnapshot Account, LocalAssetsSnapshot? Assets,
    LocalAssetMoveResult? Move=null, bool Apply=false, bool ApplyAccount=false, string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null ? [] : ApplyAccount ? [Account,Assets] : [Assets];
}
public sealed record LocalAssetsReadCommand : SessionCommand;
public sealed record LocalAssetsMoveCommand(LocalAssetMove Move) : SessionCommand;
public interface IPreparedLocalAssetsWrite : IDisposable
{
    LocalAccountSnapshot ProposedAccount { get; }
    LocalAssetsSnapshot ProposedAssets { get; }
    // LocalEntryPersistenceException means a proved rollback; every uncertain commit must retain its original exception.
    void Commit();
}
public interface ILocalAssetsStore
{
    Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
        =>throw new NotSupportedException("This store does not support shared gameplay commits");
}

public static partial class LocalAssetsRules
{
    public const ushort FirstBagSlot=9,LastBagSlot=64,WeaponSlot=12;
    public static bool CanProject(LocalAccountSnapshot account)=>account.Selected is not null
        && account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;
    public static bool CanMove(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null)=>recovery?.Current(account)!=true && account.Selected is not null
        && account.Phase==LocalEntryPhase.TownReady
        && (run is null || !run.Current(account) || run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting);
    public static void Validate(LocalAssetsSnapshot assets,LocalAccountSnapshot account)
    {
        if(!assets.Current(account) || assets.Weapons.IsDefault || assets.Weapons.Length>721)
            throw new LocalEntryLeaseException();
        var selected=account.Selected!;
        var instances=new HashSet<Guid>();var positions=new HashSet<(byte,ushort)>();
        foreach(var row in assets.Weapons)
        {
            LocalItemRules.Validate(LocalItemRules.FromWeapon(row),assets);
            if(!LocalItemRules.Position(LocalItemRules.FromWeapon(row),assets) || !Enumerable.Range(0,16).Any(job=>row.Weapon.IsValidFor((byte)job,byte.MaxValue))
                || row.Raw119.IsDefault || row.Raw119.Length!=119 || !instances.Add(row.Weapon.InstanceId)
                || !positions.Add((row.Location,row.Slot))
                || row.Attributes is {} attributes && (attributes.QualitySeed!=row.Weapon.QualitySeed || attributes.Durability!=row.Weapon.Durability)
                || row.Location==3 && !row.Weapon.IsValidFor(selected.Job,selected.Level))
                throw new InvalidDataException("Invalid ordinary weapon instance or position");
        }
        foreach(var row in assets.Items)
        {
            LocalItemRules.Validate(row,assets);
            if(row.Location==3 && (selected.Job>15 || selected.Level<row.Template.MinimumLevel || (row.Template.UsableJobs&(1<<selected.Job))==0))
                throw new InvalidDataException("Saved ordinary equipment is incompatible with its character");
            if(!instances.Add(row.InstanceId)||!positions.Add((row.Location,row.Slot)))throw new InvalidDataException("Asset identity or position is duplicated");
        }
        if(assets.Gold is <0 or >uint.MaxValue || assets.Coin is <0 or >uint.MaxValue || assets.Cera is <0 or >int.MaxValue
            || assets.Cera!=account.Cera || assets.AccountRevision!=account.AssetRevision || assets.PersonalCargoCapacity>152
            || assets.AccountCargoCapacity>256 || assets.Items.IsDefault)throw new InvalidDataException("Asset wallet or capacity is invalid");
        if(assets.Equipped!=selected.Weapon)throw new InvalidDataException("Actor weapon and asset position disagree");
        if(!selected.Worn.IsDefaultOrEmpty && (selected.Worn.Length!=assets.Worn.Length
            || selected.Worn.Any(row=>!assets.Worn.Any(other=>LocalItemRules.Same(row,other)))))
            throw new InvalidDataException("Actor ordinary wear and complete asset positions disagree");
    }
    public static LocalAccountSnapshot ProposedAccount(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        Validate(before,account);
        if(account.Phase!=LocalEntryPhase.TownReady || !next.Current(account with {Selected=account.Selected! with {Revision=next.Revision}})
            || next.Weapons.IsDefault || next.Revision!=checked(before.Revision+1) || before.Weapons.Length!=next.Weapons.Length
            || !before.Weapons.All(row=>next.Weapons.Any(other=>row.Weapon==other.Weapon
                && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan()))))
            throw new InvalidDataException("Asset movement must preserve the owner, every instance and every opaque byte");
        var selected=account.Selected! with {Revision=next.Revision,Weapon=next.Equipped,Worn=next.Worn};
        if(account.Characters.Count(c=>c.Id==selected.Id)!=1)throw new InvalidDataException("Selected character is absent from the roster");
        var proposed=account with {Selected=selected,Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
        Validate(next,proposed);return proposed;
    }
    public static bool SameWeapons(LocalAssetsSnapshot left,LocalAssetsSnapshot right)=>left.Weapons.Length==right.Weapons.Length
        && left.Weapons.All(row=>right.Weapons.Any(other=>row.Weapon==other.Weapon && row.Location==other.Location
            && row.Slot==other.Slot && row.Raw119.AsSpan().SequenceEqual(other.Raw119.AsSpan())));
    public static bool SameAccountFacts(LocalAccountSnapshot left,LocalAccountSnapshot right)
    {
        if((left with {Characters=right.Characters,Selected=right.Selected})!=right || left.Characters.Length!=right.Characters.Length
            || (left.Selected is null)!=(right.Selected is null))return false;
        if(left.Selected is {} selected && !SameCharacter(selected,right.Selected!))return false;
        return left.Characters.Zip(right.Characters).All(pair=>SameCharacter(pair.First,pair.Second));
        static bool SameCharacter(LocalCharacter left,LocalCharacter right)=>(left with {Stats=right.Stats,Gameplay=right.Gameplay,Worn=right.Worn})==right
            && left.Stats.Values.Count==right.Stats.Values.Count
            && left.Stats.Values.All(pair=>right.Stats.Values.TryGetValue(pair.Key,out long value) && value==pair.Value)
            && LocalItemRules.SameProfile(left.Gameplay,right.Gameplay) && left.Worn.Length==right.Worn.Length
            && left.Worn.All(row=>right.Worn.Any(other=>LocalItemRules.Same(row,other)));
    }
    private static bool ValidPosition(byte list,ushort slot)=>list==0 && slot is >=FirstBagSlot and <=LastBagSlot
        || list==3 && slot==WeaponSlot;
    public static (LocalAssetsSnapshot Next,LocalAssetMoveResult Result) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalAssetMove move)
    {
        if(!before.Items.IsEmpty || move.SourceList is 2 or 12 || move.DestinationList is 2 or 12 || move.Count!=1)
            return PlanContainerMove(account,before,move);
        Validate(before,account);
        if(move.Count!=1 || move.DestinationStack!=0 || move.ActorIndex!=uint.MaxValue || move.State0!=0 || move.State1!=0
            || !ValidPosition(move.SourceList,move.SourceSlot)
            || !(ValidPosition(move.DestinationList,move.DestinationSlot) || move.DestinationList==0 && move.DestinationSlot==ushort.MaxValue)
            || move.SourceList==move.DestinationList && move.SourceSlot==move.DestinationSlot)
            throw new InvalidDataException("Unsupported ordinary weapon move fields");
        ushort destination=move.DestinationSlot;
        if(destination==ushort.MaxValue)
        {
            if(move.SourceList!=3 || move.DestinationTemplate!=0)throw new InvalidDataException("Automatic bag selection requires a worn weapon and empty target");
            int free=Enumerable.Range(FirstBagSlot,LastBagSlot-FirstBagSlot+1)
                .FirstOrDefault(slot=>before.Weapons.All(w=>w.Location!=0 || w.Slot!=slot),-1);
            if(free<0)throw new InvalidDataException("Equipment bag is full");
            destination=checked((ushort)free);
        }
        var source=before.Weapons.SingleOrDefault(w=>w.Location==move.SourceList && w.Slot==move.SourceSlot);
        var target=before.Weapons.SingleOrDefault(w=>w.Location==move.DestinationList && w.Slot==destination);
        // Wire instance fields identify templates, not our durable Guid identities.
        // The empty-main -> occupied-worn native orientation is a valid unequip.
        if((source?.Weapon.TemplateId ?? 0)!=move.SourceTemplate
            || (target?.Weapon.TemplateId ?? 0)!=move.DestinationTemplate || source is null && target is null)
            throw new InvalidDataException("Weapon move no longer matches the current slots");
        if(move.DestinationList==3 && source is not null && !source.Weapon.IsValidFor(account.Selected!.Job,account.Selected!.Level)
            || move.SourceList==3 && target is not null && !target.Weapon.IsValidFor(account.Selected!.Job,account.Selected!.Level))
            throw new InvalidDataException("Weapon is not eligible for the selected character");
        var rows=before.Weapons.Select(row=>row==source ? row with {Location=move.DestinationList,Slot=destination}
            : row==target ? row with {Location=move.SourceList,Slot=move.SourceSlot} : row).ToImmutableArray();
        long revision=checked(before.Revision+1);
        var result=new LocalAssetMoveResult(move.SourceList,move.SourceSlot,1,move.DestinationList,destination);
        return (before with {Revision=revision,Weapons=rows,LastMove=new(move,result,revision)},result);
    }
}

/// <summary>Assets use the existing session queue and account lease. No independent owner or writer.</summary>
public sealed class LocalAssetsExecutor(ILocalAssetsStore store,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAssetsReadCommand or LocalAssetsMoveCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var previous=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalAssetsStatus status,string? reason=null)=>new("LocalAssets",new LocalAssetsOutcome(status,account,previous,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalAssetsStatus.LeaseLost);
        if(!LocalAssetsRules.CanProject(account))return Result(LocalAssetsStatus.Rejected,"Selected character is not loaded");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            if(account.Phase==LocalEntryPhase.TownReady && previous is not null && previous.Current(account) && LocalItemRules.SameAssets(previous,before))
                before=before with {LastMove=previous.LastMove};
            if(command is LocalAssetsReadCommand)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,before,Apply:true));
            if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Result(LocalAssetsStatus.Rejected,"Weapon moves require a ready town scene");
            var request=((LocalAssetsMoveCommand)command).Move;
            // This module's bounded immediate retransmission policy: same sequence,
            // exact body and unchanged post-commit revision only. New sequences are new moves.
            if(before.LastMove is {} receipt && receipt.Request==request && receipt.Revision==before.Revision)
                return new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Replayed,account,before,receipt.Result,Apply:true));
            var plan=LocalAssetsRules.Plan(account,before,request);
            var write=await store.PrepareAssetsAsync(account,before,plan.Next,token);
            try{return new("LocalAssets",Prepared:new Prepared(write,account,before,plan.Next,plan.Result));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalAssetsStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Result(LocalAssetsStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Result(LocalAssetsStatus.Rejected,ex.Message);}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;
        private readonly CommandEffect _failure;
        private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot before,LocalAssetsSnapshot assets,
            LocalAssetsSnapshot planned,LocalAssetMoveResult move)
        {
            _write=write;
            // Read and validate every proposed value before the owner may COMMIT.
            var proposedAccount=write.ProposedAccount;var proposedAssets=write.ProposedAssets;
            var expected=LocalAssetsRules.ProposedGameplayAccount(before,assets,before.Selected!,proposedAssets);
            LocalAssetsRules.Validate(proposedAssets,proposedAccount);
            if(!LocalAssetsRules.SameAccountFacts(proposedAccount,expected)
                || !proposedAssets.Current(expected) || !LocalAssetsRules.MatchesMaterialization(assets,planned,proposedAssets))
                throw new InvalidDataException("Prepared assets differ from the authorized complete container move");
            Success=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.Moved,proposedAccount,proposedAssets,move,true,true));
            _failure=new("LocalAssets",new LocalAssetsOutcome(LocalAssetsStatus.PersistenceFailure,before,assets,Reason:"Commit"));
        }
        public CommandEffect? Commit()
        {try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}
