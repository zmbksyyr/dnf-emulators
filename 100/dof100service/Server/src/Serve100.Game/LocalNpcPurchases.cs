using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalNpcPayment(LocalItemTemplate Template,uint Count);
public sealed record LocalNpcPurchaseLimit(bool Account,LocalCashPurchasePeriod Period,uint Count,bool Legacy=false);
public sealed record LocalNpcPurchaseDefinition(LocalItemTemplate Product,ImmutableArray<LocalNpcPayment> Payments,
    LocalNpcPurchaseLimit? Limit,byte MinimumLevel)
{
    public ImmutableArray<LocalNpcPurchaseLimit> AdditionalLimits {get;init;}=[];
    public bool ChooseOneMaterial {get;init;}
    public bool FreeEventGrant {get;init;}
    // [refund purchase item]：买下返还商品时，把这些商品的已购次数退回来。
    public ImmutableArray<LocalNpcPurchaseRefund> Refunds {get;init;}=[];
}
public sealed record LocalNpcPurchaseRefund(uint Template,ImmutableArray<LocalNpcPurchaseLimit> Limits);
public sealed record LocalNpcPurchaseProof(LocalNpcBuyCommand Request,DateTimeOffset PurchasedAt,uint QualitySeed)
{public LocalDungeonState? Dungeon {get;init;}}
public sealed record LocalNpcPurchasePlan(LocalCharacter Character,LocalAssetsSnapshot Assets);

public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<uint,LocalCashPurchaseCount> NpcPurchases {get;init;}=ImmutableDictionary<uint,LocalCashPurchaseCount>.Empty;
}

public static class LocalNpcPurchaseRules
{
    // Preserve the already released Seria key; cash restriction IDs are signed-positive.
    public static uint Counter(uint product)=>product is >0 and <=int.MaxValue?0x80000000u|product
        :throw new InvalidDataException("NPC purchase product identity is outside the native signed range");
    public static bool IsCounter(uint key)=>(key&0x80000000u)!=0;
    public static LocalCashPurchaseWindow Window(LocalCharacter buyer,LocalAssetsSnapshot assets,uint product,
        LocalNpcPurchaseLimit limit,DateTimeOffset now)
        =>LocalCashPurchaseLimits.Resolve(limit.Period,now,limit.Account?assets.CashPurchases.GetValueOrDefault(Counter(product))
            :buyer.Gameplay.NpcPurchases.GetValueOrDefault(product));

    public static LocalNpcPurchasePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var buyer=account.Selected!;var request=proof.Request;
        if(account.Phase!=LocalEntryPhase.TownReady)throw new InvalidDataException("NPC purchase requires a ready town");
        var offer=Resolve(account,proof,catalog);
        if(request.Shop==LocalGoldenDustRules.Shop||request.Npc==LocalGoldenDustRules.Npc)
            LocalGoldenDustRules.RequireShop(buyer,proof,offer);
        var rule=offer.Purchase??throw new InvalidDataException("NPC purchase rule is unavailable");
        var product=rule.Product;
        uint count=offer.Equipment&&request.Count==0?1:request.Count;
        if(product.TemplateId!=request.Template||offer.TemplateId!=request.Template||offer.Equipment!=(product.Kind!=LocalItemKind.Stackable)
            ||proof.QualitySeed!=(product.Kind==LocalItemKind.Stackable?0:proof.QualitySeed)
            ||product.Kind!=LocalItemKind.Stackable&&proof.QualitySeed is 0 or >=999999999
            ||rule.Payments.IsDefault||rule.Payments.Any(p=>p.Count==0||p.Template.Kind!=LocalItemKind.Stackable||p.Template.TemplateId==product.TemplateId)
            ||offer.UnitPrice==0&&rule.Payments.IsEmpty&&!rule.FreeEventGrant)
            throw new InvalidDataException("NPC product, quantity or payment rules are invalid");
        if(count is <1 or >ushort.MaxValue||offer.Equipment&&count!=1||rule.FreeEventGrant&&count!=1)
            throw LocalGiftBoxRules.Refusal(offer.Equipment||rule.FreeEventGrant?"这件商品每次只能购买1个。":"购买数量不正确，请重新输入。");
        if(buyer.Level<rule.MinimumLevel)throw LocalGiftBoxRules.Refusal($"角色需要达到{rule.MinimumLevel}级才能购买。");
        long gold=checked((long)offer.UnitPrice*count);
        if(gold>before.Gold)throw new InvalidDataException("Insufficient NPC purchase gold");
        var limits=Limits(rule);
        foreach(var limit in limits)
        {
            var window=Window(buyer,before,product.TemplateId,limit,proof.PurchasedAt);
            if(window.Future||count>limit.Count||window.Used>limit.Count-count)
                throw new InvalidDataException("NPC purchase limit reached");
        }
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var payment in rule.Payments)
        {
            int start=debits.Count;
            ulong left=checked((ulong)payment.Count*count);
            byte location=LocalItemRules.GrantLocation(payment.Template);
            foreach(var row in LocalItemRules.All(before).Where(r=>(r.Location==location||r.Location==0)&&r.Template.Kind==LocalItemKind.Stackable
                &&r.Template.TemplateId==payment.Template.TemplateId).OrderByDescending(r=>r.Location).ThenBy(r=>r.Slot))
            {
                if(row.Attributes.Locked||row.Attributes.ExpiresAt is {} end&&end<=proof.PurchasedAt.ToUnixTimeSeconds())continue;
                uint take=(uint)Math.Min(left,row.Count);if(take==0)continue;
                debits.Add(new(row.InstanceId,take,row));left-=take;if(left==0)break;
            }
            if(rule.ChooseOneMaterial)
            {
                // BUY21 carries no option index. Use the first affordable complete
                // alternative in PVF order without charging any partial alternative.
                if(left==0)break;
                debits.Count=start;
            }
            else if(left!=0)throw new InvalidDataException("Insufficient eligible NPC purchase material: "+payment.Template.TemplateId);
        }
        if(rule.ChooseOneMaterial&&debits.Count==0)
            throw new InvalidDataException("No complete NPC purchase material alternative is available");
        var grant=LocalGiftBoxRules.Grant(product,count,proof.PurchasedAt,proof.QualitySeed);
        var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[grant],new(Gold:-gold));
        foreach(var quota in limits)
        {
            var window=Window(buyer,before,product.TemplateId,quota,proof.PurchasedAt);
            var purchased=new LocalCashPurchaseCount(window.Start,checked(window.Used+count));
            if(quota.Account)next=next with {CashPurchases=next.CashPurchases.SetItem(Counter(product.TemplateId),purchased)};
            else buyer=buyer with {Gameplay=buyer.Gameplay with {NpcPurchases=buyer.Gameplay.NpcPurchases.SetItem(product.TemplateId,purchased)}};
        }
        foreach(var refund in rule.Refunds)
            foreach(var quota in refund.Limits)
            {
                var window=Window(buyer,next,refund.Template,quota,proof.PurchasedAt);
                if(window.Used==0)continue;
                var left=window.Used>count?new LocalCashPurchaseCount(window.Start,window.Used-count):null;
                if(quota.Account)
                {
                    uint key=Counter(refund.Template);
                    next=next with {CashPurchases=left is null?next.CashPurchases.Remove(key):next.CashPurchases.SetItem(key,left)};
                }
                else
                {
                    var used=buyer.Gameplay.NpcPurchases;
                    buyer=buyer with {Gameplay=buyer.Gameplay with
                        {NpcPurchases=left is null?used.Remove(refund.Template):used.SetItem(refund.Template,left)}};
                }
            }
        return new(buyer,next);
    }

    public static ImmutableArray<LocalNpcPurchaseLimit> Limits(LocalNpcPurchaseDefinition definition)
    {
        if(definition.AdditionalLimits.IsDefault)throw new InvalidDataException("NPC additional quota is invalid");
        var limits=definition.Limit is {} first?definition.AdditionalLimits.Insert(0,first):definition.AdditionalLimits;
        if(limits.Length>2||limits.Select(l=>l.Account).Distinct().Count()!=limits.Length
            ||limits.Any(l=>l.Count is 0 or >int.MaxValue||l.Legacy))
            throw new InvalidDataException("NPC purchase quotas must have distinct native scopes");
        return limits;
    }

    public static LocalNpcOffer Resolve(LocalAccountSnapshot account,LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog)
    {
        var request=proof.Request;
        if(request.Shop==uint.MaxValue && proof.Dungeon is null)
            return catalog.ResolveTradingNpc(account.Selected!,request.Npc,request.Template,request.Kind);
        if(request.Kind!=0)throw new InvalidDataException("Invalid purchase type for an ordinary NPC shop");
        if(proof.Dungeon is null)return catalog.ResolveNpc(account.Selected!,request.Npc,request.Shop,request.Template);
        var room=LocalDungeonCommerceRules.CurrentRoom(account,proof.Dungeon)
            ??throw new InvalidDataException("NPC purchase dungeon is not cleared and ready");
        return catalog.ResolveDungeonNpc(account.Selected!,proof.Dungeon.Definition!,room,request.Npc,request.Shop,request.Template);
    }

    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalNpcPurchaseProof proof,ILocalCommerceCatalog catalog)
    {
        var expected=Plan(account,before,proof,catalog);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=character})
            ||!LocalItemRules.SameProfile(expected.Character.Gameplay,character.Gameplay)||!LocalItemRules.SameAssets(expected.Assets,next))
            throw new InvalidDataException("NPC purchase must save its exact payments, complete product and quota together");
    }

    public static void RequireUnchanged(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,
        LocalAssetsSnapshot next,LocalNpcPurchaseProof? proof,LocalSeriaExchangeProof? seria)
    {
        if(account.Selected!.Gameplay.NpcPurchases is null||character.Gameplay.NpcPurchases is null
            ||character.Gameplay.NpcPurchases.Any(p=>p.Key is 0 or >int.MaxValue||p.Value is null||p.Value.Count==0||p.Value.PeriodStart<0))
            throw new InvalidDataException("NPC character purchase history is invalid");
        if(proof is not null)return; // The exact entire plan is checked by Validate.
        if(!account.Selected.Gameplay.NpcPurchases.OrderBy(p=>p.Key).SequenceEqual(character.Gameplay.NpcPurchases.OrderBy(p=>p.Key))
            ||!before.CashPurchases.Where(p=>IsCounter(p.Key)&&(seria is null||p.Key!=LocalSeriaExchangeRules.Counter)).OrderBy(p=>p.Key)
                .SequenceEqual(next.CashPurchases.Where(p=>IsCounter(p.Key)&&(seria is null||p.Key!=LocalSeriaExchangeRules.Counter)).OrderBy(p=>p.Key)))
            throw new InvalidDataException("NPC quota changes require their exact purchase proof");
    }

    public static ImmutableArray<LocalFateExchangeCount> Counts(LocalCharacter buyer,LocalAssetsSnapshot assets,
        IEnumerable<LocalNpcOffer> offers,DateTimeOffset now)
        =>offers.Where(o=>o.Purchase is not null).DistinctBy(o=>o.TemplateId).OrderBy(o=>o.TemplateId).SelectMany(o=>Limits(o.Purchase!).Select(limit=>
        {
            var window=Window(buyer,assets,o.TemplateId,limit,now);
            return new LocalFateExchangeCount(o.TemplateId,checked((int)Math.Min(limit.Count,window.Future?limit.Count:window.Used)))
                {Group=limit.Account?(byte)2:(byte)0};
        })).ToImmutableArray();
}
