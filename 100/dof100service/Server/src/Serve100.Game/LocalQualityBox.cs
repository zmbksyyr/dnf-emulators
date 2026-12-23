using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
namespace Serve100.Game;

public interface ILocalQualityBoxCatalog
{
    LocalItemTemplate? Source(uint id);
    LocalItemTemplate? Target(uint id);
    LocalQualityBoxTargetFacts? TargetFacts(uint id)=>null;
    // 按资源字段识别的其余调整箱（各部位黄金箱、活动箱）的使用范围；固定那几种仍走各自的规则。
    LocalQualityBoxScope? Scope(uint id)=>null;
    // Mythology single-attribute box source; absent from the ordinary grade source family.
    LocalItemTemplate? MythologySource(uint id)=>null;
    LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)=>null;
    LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)=>null;
}
// Prepared from the same equipment resource as Target; never inferred from its display name.
public sealed record LocalQualityBoxTargetFacts(string ResourceHash,byte Rarity,byte CustomAbilityCount,byte CustomAbilityType);
/// <summary>调整箱自己声明的范围：部位（空表示不限）、装备等级、不可用的稀有度，以及是否必出最高品级。</summary>
public sealed record LocalQualityBoxScope(ImmutableHashSet<ushort> WornSlots,byte MinimumLevel,byte MaximumLevel,
    ImmutableHashSet<byte> UnusedRarities,bool Highest);
public sealed record LocalQualityBoxCommand(ushort Sequence,ushort TargetSlot,uint TargetTemplate,ushort SourceSlot,ushort Mode,
    ushort Opcode=81,ushort Selection=0):SessionCommand;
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
    // The gold family and the event kaleido bands (fixed probability 80 99 / 100 100) all
    // declare the top grade tier; the frozen top seed remains the only verified mapping.
    public static bool Highest(uint source)=>source is 10150860 or 10150861 or 10150862 or 10150863 or 10150903 or 490000155
        or 2683895 or 490013009 or 490013699;
    public static LocalQualityBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalQualityBoxCommand request,
        ILocalQualityBoxCatalog catalog,long now,uint seed)
    {
        LocalAssetsRules.Validate(before,account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        var character=account.Selected!;
        if(now<=0||request.Opcode is not (81 or 1733 or 1826)||request.SourceSlot==request.TargetSlot
            ||seed==0||seed>RandomSeedCount||(request.Opcode is 1733 or 1826)&&request.TargetTemplate!=0
            ||request.Opcode==1733&&request.Selection!=0)
            throw new InvalidDataException("Quality box requires distinct slots, a supported opcode and a frozen valid random seed");
        var rows=LocalItemRules.All(before);
        var source=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)??throw new InvalidDataException("Quality box source is absent");
        var target=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.TargetSlot)??throw new InvalidDataException("Quality box target is absent");
        var mythologySource=catalog.MythologySource(source.Template.TemplateId);
        var material=mythologySource??catalog.Source(source.Template.TemplateId)??throw new InvalidDataException("Quality box source resource is unavailable");
        bool mythologyBox=mythologySource is not null;
        var scope=mythologyBox?null:catalog.Scope(source.Template.TemplateId);
        // Ordinary and event grade boxes must not carry a request mode: the client's trailing U16
        // stays the mythology attribute ordinal, so a non-zero mode there would otherwise change
        // the target while still debiting the source.
        if(!mythologyBox&&request.Mode!=0)
            throw new InvalidDataException("Quality box requires mode 0 for ordinary and event sources");
        // 1733 is the ordinary box's "all mythology attributes" tab, not a use
        // of the single-attribute box. Event and grade-limited boxes stay on 81.
        if(request.Opcode==1733&&source.Template.TemplateId is not (15 or 897)
            ||request.Opcode==1826&&!mythologyBox)
            throw new InvalidDataException("Quality box source does not support this operation");
        uint targetTemplate=request.Opcode==81?request.TargetTemplate:target.Template.TemplateId;
        var definition=catalog.Target(targetTemplate)??throw new InvalidDataException("Quality box target resource is unavailable");
        if(!(scope is null?LocalItemRules.SameBoxSourceTemplate(source.Template,material):source.Template.ResourceHash==material.ResourceHash)
            ||source.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.OrdinaryNew(source)||source.InstanceId==Guid.Empty||source.Count==0
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.Locked||!source.Detail.IsEmpty
            ||character.Level<source.Template.MinimumLevel||character.Job>15||(source.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Quality box source identity, quantity or qualification changed");
        LocalMagicSealRules.ValidateState(target);
        bool supported=SupportedTarget(target);
        if(target.Template.TemplateId!=targetTemplate||!SameTargetTemplate(target.Template,definition)
            ||target.Template.WornSlot is <12 or >25||target.Count!=1||target.InstanceId==Guid.Empty
            ||!supported||!LocalItemRules.Position(target,before)
            ||target.Slot>LocalItemRules.BagLastSlot(target,before))
            throw new InvalidDataException("Quality box requires complete equipment and validated option detail");
        if((mythologyBox||request.Opcode==1733)&&target.Attributes.Mythology is null)
        {
            if(definition.MythologyHash is not {} hash||definition.MythologyOptions is not (3 or 4))
                throw new InvalidDataException("Mythology adjustment requires mythology equipment");
            // Older grants have no variant window. Use the frozen EQU options and the
            // original quality seed so evaluating the same plan always restores the same rolls.
            var initial=new LocalMythologyState(hash,definition.MythologyOptions,0,0,0);
            if(request.Opcode!=1733)
                initial=catalog.RerollAllMythology(definition,initial,target.Attributes.QualitySeed)
                    ??throw new InvalidDataException("Mythology equipment options are unavailable");
            target=WithMythology(target with {Template=definition},initial);
        }
        // Source-declared target scope is checked for every operation, not only opcode81: a source
        // that cannot open a kind of equipment must not reach it through another mythology opcode.
        // 2683895 declares `[usable equip type] [weapon]`; the two event boxes list every worn
        // ordinary type but omit `[title]`, so the title slot stays outside their native scope.
        if(source.Template.TemplateId==2683895&&target.Template.Kind!=LocalItemKind.Weapon
            ||source.Template.TemplateId is 490013009 or 490013699&&target.Template.WornSlot==13)
            throw new InvalidDataException("Event quality box requires its declared equipment types");
        if(scope is not null&&(scope.WornSlots.Count!=0&&!scope.WornSlots.Contains(target.Template.WornSlot)
            ||target.Template.MinimumLevel<scope.MinimumLevel||target.Template.MinimumLevel>scope.MaximumLevel
            ||scope.UnusedRarities.Count!=0&&(catalog.TargetFacts(target.Template.TemplateId) is not {} grade||scope.UnusedRarities.Contains(grade.Rarity))))
            throw new InvalidDataException("Quality box does not cover this equipment type, level or rarity");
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
        LocalItemAsset changed;
        if(request.Opcode==1733)
        {
            var state=catalog.RerollAllMythology(target.Template,target.Attributes.Mythology!,seed)
                ??throw new InvalidDataException("Mythology all attribute reroll is unavailable");
            changed=WithMythology(target,state);
        }
        else if(mythologyBox)
        {
            var state=catalog.RerollMythology(target.Template,target.Attributes.Mythology!,request.Selection,seed)
                ??throw new InvalidDataException("Mythology single attribute reroll is unavailable");
            changed=WithMythology(target,state);
        }
        else
        {
            uint appliedSeed=scope?.Highest??Highest(source.Template.TemplateId)?TopSeed:seed;
            var raw=target.Raw119.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),appliedSeed);
            changed=target with {Attributes=target.Attributes with {QualitySeed=appliedSeed},Raw119=raw.ToImmutableArray()};
        }
        next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(x=>x.InstanceId==target.InstanceId?changed:x));
        LocalAssetsRules.Validate(next,account);
        return new(request,now,seed,target.InstanceId,character,next,new(source.Slot,source.Count-1),catalog);
    }
    // Equipment targets are compared as the exact stored snapshot; legacy mythology instances
    // predate the variant metadata and carry neither hash nor option count, so the definition's
    // declared profile is mirrored for the comparison only.
    private static bool SameTargetTemplate(LocalItemTemplate saved,LocalItemTemplate definition)
    {
        if(saved==definition)return true;
        return saved.MythologyHash is null&&saved.MythologyOptions==0
            &&saved with {MythologyHash=definition.MythologyHash,MythologyOptions=definition.MythologyOptions}==definition;
    }
    // Grade adjustment accepts the same reinforcement/amplify/forge/enchant surface as ordinary
    // crafting; mythology only contributes its validated five-byte variant window.
    private static bool SupportedTarget(LocalItemAsset target)
    {
        var stripped=target with {Attributes=target.Attributes with {MagicSeal=null}};
        if(stripped.Attributes.Mythology is not {} state)return LocalEquipmentCraftRules.Ordinary(stripped);
        if(!LocalMythologyRules.Valid(stripped.Template,state)||stripped.Raw119.Length!=119
            ||!stripped.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()))return false;
        var raw=stripped.Raw119.ToArray();Array.Clear(raw,114,5);
        return LocalEquipmentCraftRules.Ordinary(stripped with
        {
            Template=stripped.Template with {MythologyHash=null,MythologyOptions=0},
            Attributes=stripped.Attributes with {Mythology=null},Raw119=raw.ToImmutableArray()
        });
    }
    // Variant IDs occupy the native mythology window; every other opaque byte stays owned by the target.
    private static LocalItemAsset WithMythology(LocalItemAsset target,LocalMythologyState state)
    {
        var raw=target.Raw119.ToArray();var bytes=state.Bytes();
        for(int index=0;index<bytes.Length;index++)raw[114+index]=bytes[index];
        return target with {Attributes=target.Attributes with {Mythology=state},Raw119=raw.ToImmutableArray()};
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
