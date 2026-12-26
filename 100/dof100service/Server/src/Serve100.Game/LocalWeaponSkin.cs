using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalWeaponSkinState? WeaponSkins {get;init;}
}

public sealed record LocalWeaponSkinState(ImmutableArray<uint> Owned,uint Selected);
public sealed record LocalWeaponSkinRecipe(uint Id,LocalItemTemplate Mould,LocalItemTemplate Product);
public sealed record LocalWeaponSkinDefinition(LocalItemTemplate Weapon,LocalWeaponSkinRecipe? Recipe);
public enum LocalWeaponSkinAction {Make,Unlock,Select}
public sealed record LocalWeaponSkinCommand(ushort Sequence,LocalWeaponSkinAction Action,ushort Slot,Guid Source,
    uint Weapon,LocalWeaponSkinDefinition? Definition):SessionCommand;
public sealed record LocalWeaponSkinPlan(LocalWeaponSkinCommand Request,LocalCharacter Character,LocalAssetsSnapshot Assets);
public interface ILocalWeaponSkinStore:ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeaponSkinAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalWeaponSkinPlan plan,CancellationToken token);
}

public static class LocalWeaponSkinRules
{
    public const uint AccountSkin=490012391,CharacterSkin=10308800;
    public static uint RecipeFor(uint product)=>product switch { AccountSkin=>1,CharacterSkin=>2,_=>0 };
    public static uint Appearance(LocalItemAsset item)=>RecipeFor(item.Template.TemplateId)!=0&&item.Raw119.Length==119
        ?BinaryPrimitives.ReadUInt32LittleEndian(item.Raw119.AsSpan(14,4)):0;
    internal static LocalItemAsset SetAppearance(LocalItemAsset item,uint id)
    {
        var core=item.Raw119.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(14,4),id);
        return item with {Raw119=core.ToImmutableArray()};
    }
    public static bool Same(LocalWeaponSkinState? left,LocalWeaponSkinState? right)=>ReferenceEquals(left,right)
        ||left is not null&&right is not null&&left.Selected==right.Selected&&left.Owned.AsSpan().SequenceEqual(right.Owned.AsSpan());

    public static LocalWeaponSkinPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeaponSkinCommand request)
    {
        LocalAssetsRules.Validate(before,account);
        var character=account.Selected!;
        var state=character.Gameplay.WeaponSkins??new LocalWeaponSkinState([],0);
        if(account.Phase!=LocalEntryPhase.TownReady||!character.Gameplay.Initialized||character.Gameplay.Progression.Hp==0
            ||state.Owned.IsDefault||state.Owned.Length>ushort.MaxValue||state.Owned.Contains(0u)
            ||state.Owned.Distinct().Count()!=state.Owned.Length||state.Selected!=0&&!state.Owned.Contains(state.Selected))
            throw new InvalidDataException("Weapon skins require a living town character and a valid wardrobe");
        var weapon=request.Definition?.Weapon;
        bool allowed=weapon is {Kind:LocalItemKind.Weapon,WornSlot:12}&&weapon.TemplateId==request.Weapon
            &&LocalItemRules.ValidTemplate(weapon)&&character.Job<16&&(weapon.UsableJobs&(1<<character.Job))!=0
            &&weapon.WeaponQualification.Allows(character.Job,character.Gameplay.Skills);
        LocalCharacter WithState(LocalWeaponSkinState next)=>character with {Gameplay=character.Gameplay with {WeaponSkins=next}};
        if(request.Action==LocalWeaponSkinAction.Select)
        {
            if(request.Weapon!=0&&(!allowed||!state.Owned.Contains(request.Weapon)))
                throw new InvalidDataException("Weapon skin is not owned or usable by this character");
            return new(request,state.Selected==request.Weapon?character:WithState(state with {Selected=request.Weapon}),before);
        }

        var recipe=request.Definition?.Recipe;
        if(weapon is not {Kind:LocalItemKind.Weapon,WornSlot:12}||weapon.TemplateId!=request.Weapon||!LocalItemRules.ValidTemplate(weapon)
            ||recipe is null||recipe.Id is not (1 or 2)||RecipeFor(recipe.Product.TemplateId)!=recipe.Id
            ||recipe.Mould.TemplateId!=(recipe.Id==1?490704427u:490704411u)||recipe.Mould is not {Kind:LocalItemKind.Stackable,FirstBagSlot:121}
            ||recipe.Product is not {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120,StackLimit:1}
            ||!LocalItemRules.ValidTemplate(recipe.Mould)||!LocalItemRules.ValidTemplate(recipe.Product))
            throw new InvalidDataException("Weapon skin recipe or appearance resource is missing");
        var rows=LocalItemRules.All(before);
        var source=rows.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        if(source is null||source.InstanceId!=request.Source||source.Attributes.Locked||source.Attributes.ExpiresAt is not null
            ||source.Count!=1||!LocalItemQuickSlots.OpenInventory(source,before))
            throw new InvalidDataException("Weapon skin source moved, expired or is locked");
        if(request.Action==LocalWeaponSkinAction.Unlock)
        {
            if(!allowed||state.Owned.Contains(request.Weapon)||state.Owned.Length==ushort.MaxValue
                ||source.Template!=recipe.Product||Appearance(source)!=request.Weapon||!LocalItemRules.OrdinaryNew(SetAppearance(source,0)))
                throw new InvalidDataException("Weapon skin is already registered, invalid or incompatible");
            var changed=WithState(state with {Owned=state.Owned.Add(request.Weapon)});
            return new(request,changed,LocalAssetMutations.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source)));
        }
        if(request.Action!=LocalWeaponSkinAction.Make||character is not {Town:38,Area:0}||source.Slot is <9 or >64||source.Template.Kind!=LocalItemKind.Weapon
            ||source.Template.TemplateId!=weapon.TemplateId||source.Template.ResourceHash!=weapon.ResourceHash
            ||source.Attributes.DisjointRestricted||source.Attributes.HasUnidentifiedAmplification||source.Attributes.Binding!=0
            ||recipe.Id==2&&(!allowed||character.Level<weapon.MinimumLevel||!LocalQuestRewardWeapons.CanEquip(request.Weapon,character)||state.Owned.Contains(request.Weapon)
                ||rows.Any(x=>x.Template.TemplateId==CharacterSkin&&Appearance(x)==request.Weapon)))
            throw new InvalidDataException("Linus requires a disassemblable bag weapon and an eligible mould");
        var mould=rows.Where(x=>x.Location==0&&LocalItemQuickSlots.OpenInventory(x,before)&&x.Attributes.ExpiresAt is null
            &&LocalItemRules.SameBoxSourceTemplate(x.Template,recipe.Mould)&&LocalItemRules.OrdinaryNew(x))
            .OrderBy(x=>x.Slot).FirstOrDefault()??throw new InvalidDataException("Linus mould is missing or locked");
        var granted=LocalAssetMutations.PlanChange(account,before,[new(source.InstanceId,1,source),new(mould.InstanceId,1,mould)],
            [new(recipe.Product,1,new(0,0))],new(),preferQuickSlots:false);
        var pending=granted.Items.Single(x=>x.InstanceId==Guid.Empty);
        return new(request,character,granted with {Items=granted.Items.Replace(pending,SetAppearance(pending,request.Weapon))});
    }

    // After the dedicated proof, generic grant validation still checks the entire ordinary row.
    public static LocalAssetsSnapshot RestoreCore(LocalAssetsSnapshot assets)=>assets with
        {Items=assets.Items.Select(x=>x.InstanceId==Guid.Empty?SetAppearance(x,0):x).ToImmutableArray()};
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeaponSkinPlan plan)
    {
        var expected=Plan(account,before,plan.Request);
        var restored=plan.Character with {Gameplay=account.Selected!.Gameplay};
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)||!LocalItemRules.SameProfile(expected.Character.Gameplay,plan.Character.Gameplay)
            ||!LocalAssetsRules.SameAccountFacts(account,account with {Selected=restored,Characters=account.Characters.Select(c=>c.Id==restored.Id?restored:c).ToImmutableArray()}))
            throw new InvalidDataException("Weapon skin proof changed an unrelated fact or the exact appearance grant");
    }
}

public enum LocalWeaponSkinStatus {Committed,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalWeaponSkinOutcome(LocalWeaponSkinStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalWeaponSkinStatus.Committed&&Assets is not null?[Account,Assets]:[];
}
public sealed class LocalWeaponSkinExecutor(ILocalWeaponSkinStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeaponSkinCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalWeaponSkinStatus status,string? reason=null)=>new("LocalWeaponSkin",new LocalWeaponSkinOutcome(status,account,assets,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalWeaponSkinStatus.LeaseLost);
        if(!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject(LocalWeaponSkinStatus.Rejected,"Weapon skins require a ready town");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);
            var plan=LocalWeaponSkinRules.Plan(account,assets,request);
            var write=await store.PrepareWeaponSkinAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var success=new CommandEffect("LocalWeaponSkin",new LocalWeaponSkinOutcome(LocalWeaponSkinStatus.Committed,write.ProposedAccount,write.ProposedAssets));
                return new("LocalWeaponSkin",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalWeaponSkinStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalWeaponSkinStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalWeaponSkinStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalWeaponSkinStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalWeaponSkinStatus.Rejected,"Weapon skin exceeds supported bounds");}
    }
}
