using System.Collections.Immutable;
namespace Serve100.Game;
public sealed record LocalAccountPremium
{
    public LocalBattlePassState BattlePass {get;init;}=LocalBattlePassState.Empty;
    public static LocalAccountPremium Empty {get;}=new();
}
public sealed record LocalPremiumPurchase(ImmutableArray<LocalCashBuySelection> Lines,DateTimeOffset PurchasedAt)
{public ImmutableArray<uint> QualitySeeds {get;init;}=[];}
public static class LocalPremiumRules
{
    public static void Validate(LocalAccountPremium state)
    {if(state is null)throw new InvalidDataException("Missing account activity state");LocalBattlePassRules.Validate(state.BattlePass);}
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalPremiumPurchase purchase,ILocalCommerceCatalog catalog,ILocalCashAvatarCatalog? avatars=null,ILocalItemTemplates? templates=null)
    {
        if(!purchase.Lines.Any(line=>line.Ordinary&&catalog.ResolveCash(account.Selected!,line.Commodity).BattlePass is not null))
            throw new InvalidDataException("Activity purchase requires a Battle Pass entitlement");
        var plan=LocalCashCartRules.Plan(account,before,purchase.Lines,purchase.PurchasedAt,catalog,
            templates??EmptyTemplates.Instance,avatars,purchase.QualitySeeds);
        if(!LocalItemRules.SameAssets(plan.Assets,next)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=plan.Character},account with {Selected=character}))
            throw new InvalidDataException("Activity purchase must commit its exact payment, rights and grants");
    }
    private sealed class EmptyTemplates:ILocalItemTemplates
    {internal static EmptyTemplates Instance {get;}=new();public LocalItemTemplate? Get(uint id)=>null;}
}
