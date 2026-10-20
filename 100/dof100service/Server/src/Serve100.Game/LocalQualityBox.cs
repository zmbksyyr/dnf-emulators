using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;

public interface ILocalQualityBoxCatalog
{
    LocalItemTemplate? Source(uint id);
    LocalItemTemplate? Target(uint id);
    LocalQualityBoxTargetFacts? TargetFacts(uint id)=>null;
}
// Prepared from the same equipment resource as Target; never inferred from its display name.
public sealed record LocalQualityBoxTargetFacts(string ResourceHash,byte Rarity,byte CustomAbilityCount,byte CustomAbilityType);
public sealed record LocalQualityBoxCommand(ushort Sequence,ushort TargetSlot,uint TargetTemplate,ushort SourceSlot,ushort Mode):SessionCommand;
public sealed record LocalQualityBoxResult(ushort SourceSlot,uint Remaining);
public sealed record LocalQualityBoxPlan(LocalQualityBoxCommand Request,long UsedAt,uint Seed,Guid Target,
    LocalCharacter Character,LocalAssetsSnapshot Assets,LocalQualityBoxResult Result,ILocalQualityBoxCatalog Catalog);
public enum LocalQualityBoxStatus { Used,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalQualityBoxReplay(Guid Owner,long Epoch,int CharacterId,LocalQualityBoxCommand Request,long Revision,long AccountRevision,LocalQualityBoxResult Result):IModuleState;
public sealed record LocalQualityBoxOutcome(LocalQualityBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalQualityBoxResult? Applied=null,string? Reason=null,LocalQualityBoxReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalQualityBoxStatus.Used&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalQualityBoxRules
{
    // Explicit server policy adopted from 90CN itemquality.NewRandomSeed; not a recovered100 distribution.
    public const int RandomSeedCount=999999997;
    public const uint TopSeed=999999998;
    public static byte? RequiredRarity(uint source)=>source switch
    {10150860=>2,10150861=>3,10150862=>6,10150863=>4,10150903=>5,10302434=>4,_=>null};
    public static bool Highest(uint source)=>source is 10150860 or 10150861 or 10150862 or 10150863 or 10150903 or 490000155;
    public static LocalQualityBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQualityBoxCommand request,
        ILocalQualityBoxCatalog catalog,long now,uint seed)
    {
        LocalAssetsRules.Validate(before,account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        var character=account.Selected!;
        if(now<=0||request.Mode!=0||request.SourceSlot==request.TargetSlot||seed==0||seed>RandomSeedCount)
            throw new InvalidDataException("Quality box requires mode0, distinct slots and a frozen valid random seed");
        var rows=LocalItemRules.All(before);
        var source=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)??throw new InvalidDataException("Quality box source is absent");
        var target=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.TargetSlot)??throw new InvalidDataException("Quality box target is absent");
        var material=catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Quality box source resource is unavailable");
        var definition=catalog.Target(request.TargetTemplate)??throw new InvalidDataException("Quality box target resource is unavailable");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,material)||source.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked||!source.Detail.IsEmpty
            ||character.Level<source.Template.MinimumLevel||character.Job>15||(source.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Quality box source identity, quantity or qualification changed");
        LocalMagicSealRules.ValidateState(target);
        if(target.Template.TemplateId!=request.TargetTemplate||!LocalItemRules.SameBoxSourceTemplate(target.Template,definition)
            ||target.Template.WornSlot is <12 or >25||target.Count!=1||target.InstanceId==Guid.Empty
            ||!LocalEquipmentCraftRules.Ordinary(target with {Attributes=target.Attributes with {MagicSeal=null}})||!LocalItemRules.Position(target,before)
            ||target.Slot>LocalItemRules.BagLastSlot(target,before)||target.Template.WornSlot!=13&&target.Attributes.Durability!=target.Template.MaximumDurability)
            throw new InvalidDataException("Quality box requires complete ordinary equipment, full durability except title, and validated option detail");
        foreach(var row in new[]{source,target})
            if(row.Attributes.ExpiresAt is {} end&&end<=now||row.Template.ResourceExpiration is {} resourceEnd&&resourceEnd<=now)
                throw new InvalidDataException("Quality box source or target has expired");
        if(RequiredRarity(source.Template.TemplateId) is {} rarity)
        {
            var facts=catalog.TargetFacts(target.Template.TemplateId);
            if(target.Template.WornSlot==13||facts is null||facts.ResourceHash!=definition.ResourceHash||facts.Rarity!=rarity
                ||source.Template.TemplateId==10302434&&(facts.CustomAbilityCount==0||facts.CustomAbilityType!=2))
                throw new InvalidDataException("Special quality box requires its verified rarity, non-title target and production qualifier");
        }
        if(source.Template.TemplateId==490000155)
        {
            var facts=catalog.TargetFacts(target.Template.TemplateId);
            // Exact source snapshot has native usable-equip vector[22,23] and an empty ID denylist.
            if(target.Template.WornSlot is not (22 or 23)||facts is null||facts.ResourceHash!=definition.ResourceHash||facts.Rarity==7)
                throw new InvalidDataException("Gold quality box requires support or magic stone equipment outside native rarity7");
        }
        var next=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
        uint appliedSeed=Highest(source.Template.TemplateId)?TopSeed:seed;
        var raw=target.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),appliedSeed);
        var changed=target with {Attributes=target.Attributes with {QualitySeed=appliedSeed},Raw119=raw.ToImmutableArray()};
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==target.InstanceId?changed:x));
        LocalAssetsRules.Validate(next,account);
        return new(request,now,seed,target.InstanceId,character,next,new(source.Slot,source.Count-1),catalog);
    }
    public static LocalAssetsSnapshot RestoreTarget(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalQualityBoxPlan plan)
    {
        var original=LocalItemRules.All(before).Single(x=>x.InstanceId==plan.Target);
        return LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==plan.Target?original:x));
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQualityBoxPlan plan)
    {
        var expected=Plan(account,before,plan.Request,plan.Catalog,plan.UsedAt,plan.Seed);
        if(expected.Target!=plan.Target||expected.Result!=plan.Result||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Quality box plan changes unrelated assets or account facts");
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,RestoreTarget(before,plan.Assets,plan));
    }
}
public sealed class LocalQualityBoxExecutor(ILocalAssetsStore store,ILocalQualityBoxCatalog catalog,ICommandExecutor inner,
    Func<long>? clock=null,Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalQualityBoxCommand use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalQualityBoxStatus status,string? reason=null,LocalQualityBoxResult? applied=null)=>new("LocalQualityBox",new LocalQualityBoxOutcome(status,account,assets,applied,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalQualityBoxStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalQualityBoxStatus.Rejected,"Quality box requires a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(assets,account);
            if(context.Snapshot.Get<LocalQualityBoxReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
                &&replay.CharacterId==account.Selected!.Id&&replay.Request==use&&replay.Revision==assets.Revision&&replay.AccountRevision==assets.AccountRevision)
                return Reject(LocalQualityBoxStatus.Replay,applied:replay.Result);
            int ticket=(draw??RandomNumberGenerator.GetInt32)(LocalQualityBoxRules.RandomSeedCount);
            if(ticket<0||ticket>=LocalQualityBoxRules.RandomSeedCount)throw new InvalidDataException("Quality seed generator is out of range");
            var plan=LocalQualityBoxRules.Plan(account,assets,use,catalog,(clock??(()=>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))(),checked((uint)ticket+1));
            var write=await store.PrepareQualityBoxAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var items=write.ProposedAssets;
                var success=new CommandEffect("LocalQualityBox",new LocalQualityBoxOutcome(LocalQualityBoxStatus.Used,next,items,plan.Result,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,use,items.Revision,items.AccountRevision,plan.Result)));
                return new("LocalQualityBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalQualityBoxStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalQualityBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalQualityBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalQualityBoxStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalQualityBoxStatus.Rejected,"Quality box values exceed native range");}
    }
}
