using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record NpcProductGap(uint Npc,uint Shop,uint Item,string Path,string Reason);

public sealed partial class LocalCommerceCatalog
{
    private readonly List<NpcProductGap> _npcProductGaps=[];
    public ImmutableArray<NpcProductGap> ProductGaps=>_npcProductGaps.ToImmutableArray();
    public ImmutableArray<LocalItemTemplate> NpcPurchaseTemplates=>_npc.Values.Concat(_dungeonNpc.Values).Concat(_trades.Values)
        .Where(offer=>offer.Purchase is not null)
        .SelectMany(offer=>offer.Purchase!.Payments.Select(payment=>payment.Template).Append(offer.Purchase.Product))
        .DistinctBy(template=>template.TemplateId).ToImmutableArray();

    public ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
    {
        Ready();
        var shops=_townShops.Where(row=>row.Value.Contains(npc)).Select(row=>row.Key.Shop).ToHashSet();
        bool trader=TradingAvailable(character,npc);
        return _npc.Where(row=>row.Key.Job==character.Job&&(row.Key.Npc==npc||row.Key.Npc==0||shops.Contains(row.Key.Shop)))
            .Select(row=>row.Value).Concat(trader?_trades.Where(t=>t.Key.Npc==npc).Select(t=>t.Value):[])
            .DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
    }

    public ImmutableArray<LocalNpcOffer> DungeonPurchaseOffers(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc)
    {
        Ready();
        return _dungeonNpc.Where(row=>row.Key.Npc==npc&&row.Key.Job==character.Job).Select(row=>row.Value)
            .Concat(NpcPurchaseOffers(character,npc))
            .DistinctBy(offer=>offer.TemplateId).OrderBy(offer=>offer.TemplateId).ToImmutableArray();
    }

    private LocalNpcOffer UpgradeNpcPurchase(LocalNpcOffer ordinary,ConcurrentDictionary<(uint Item,bool Product),LocalItemTemplate> templates)
    {
        // Keep the exact existing DPL contract and its dedicated grant path.
        if(ordinary.TemplateId is 490016725 or 490016727)return ordinary;
        string resource=_resources.Resolve(ordinary.Equipment?"equipment":"stackable",ordinary.TemplateId);
        var source=new GiftResourceScript(_resources.Text(resource));
        bool required=source.Fields.Any(field=>field.Name is "stack in account common item inventory" or "fatiguetime monthly delete"
            or "daily delete item" or "weekly delete item" or "expiration date" or "usable period" or "purchase usable condition"
            or "restrict buy level cashshop" or "variable need material" or "refund purchase item" or "purchase minimum level" or "purchase limit");
        LocalNpcOffer full;
        try{full=ReadNpcPurchase(ordinary.TemplateId,templates);}
        catch(InvalidDataException) when(!required){return ordinary;}
        var product=full.Purchase!.Product;
        return required||product.PvfGiftItem||product.AccountCommonInventory||product.InitialSealed||product.AccountAfterFirstTrade
            ||product.ResourceExpiration is not null||product.RelativeLifetimeSeconds!=0||product.DailyDeletion
            ||product.WeeklyDeletionDay is not null||product.FatigueTimeMonthlyDeletion?full:ordinary;
    }

    private const string NoCost="NPC product has no gold or material cost";
    private static GiftResourceScript NpcAcquisitionScript(string definition)
    {
        var source=new GiftResourceScript(definition);
        int start=source.Fields.FirstOrDefault(field=>field.Name=="booster info")?.Start??-1;
        int end=source.Fields.LastOrDefault(field=>field.Name=="/booster info")?.End??-1;
        // 礼盒内容里的 [cera] 等字段是开出的奖励，不是购买价格。
        return start<0||end<=start?source:new GiftResourceScript(definition.Replace("\r","").Remove(start,end-start));
    }

    // 只读取价格、兑换材料、限购次数和购买等级，其他字段不影响能否购买。
    internal LocalNpcOffer ReadNpcPurchase(uint item,ConcurrentDictionary<(uint Item,bool Product),LocalItemTemplate> templates)
    {
        string? path=_resources.TryResolve("equipment",item);bool equipment=path is not null;
        path??=_resources.Resolve("stackable",item);
        var script=NpcAcquisitionScript(_resources.Text(path));
        long[] costs=GiftResourceScript.Numbers(script.Last("need material"));
        // 多种材料任选其一时，客户端把候选写在 [variable need material] 的 [materials] 里。
        bool alternative=costs.Length<2&&script.Fields.Any(field=>field.Name=="variable need material");
        if(alternative)costs=GiftResourceScript.Numbers(script.Last("materials"));
        var payments=ImmutableArray.CreateBuilder<LocalNpcPayment>();
        foreach(var cost in costs.Chunk(2).Where(row=>row is [>0 and <=uint.MaxValue,>0 and <=uint.MaxValue]).GroupBy(row=>(uint)row[0]))
        {
            if(cost.Key==item)throw new InvalidDataException("NPC product is its own material cost");
            var template=ReadTemplate(cost.Key);
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("NPC payment is equipment: "+cost.Key);
            payments.Add(new(template,checked((uint)cost.Sum(row=>row[1]))));
        }
        long gold=GiftResourceScript.Numbers(script.Last("price")).FirstOrDefault();
        if(gold is <0 or >uint.MaxValue)throw new InvalidDataException("NPC gold price is outside native range");
        // 活动发放品可以不写价格，直接列在商店里领取。
        bool eventGrant=gold==0&&payments.Count==0&&!equipment&&script.Last("item category")=="`event`"
            &&script.Last("stack limit")=="1"&&script.Last("value").Length==0&&script.Last("price").Length==0;
        if(gold==0&&payments.Count==0&&!eventGrant)throw new InvalidDataException(NoCost);
        var limits=ReadNpcPurchaseLimits(script);
        long minimumLevel=new[]{"purchase minimum level","restrict buy level cashshop"}
            .Max(name=>GiftResourceScript.Numbers(script.Last(name)).FirstOrDefault());
        var product=ReadTemplate(item,shopProduct:true);
        return new(item,(uint)gold,equipment)
        {
            Materials=payments.Select(payment=>new LocalNpcMaterialCost(payment.Template.TemplateId,payment.Count)).ToImmutableArray(),
            Purchase=new(product,payments.ToImmutable(),limits.FirstOrDefault(),(byte)Math.Clamp(minimumLevel,0,byte.MaxValue))
            {
                AdditionalLimits=limits.Skip(1).ToImmutableArray(),ChooseOneMaterial=alternative&&payments.Count!=0,
                FreeEventGrant=eventGrant,
                Refunds=GiftResourceScript.Numbers(script.Last("refund purchase item")).Distinct()
                    .Where(id=>id is >0 and <=int.MaxValue&&_resources.TryResolve("stackable",id) is not null)
                    .Select(id=>new LocalNpcPurchaseRefund((uint)id,
                        ReadNpcPurchaseLimits(NpcAcquisitionScript(_resources.Text(_resources.Resolve("stackable",id))))))
                    .Where(row=>!row.Limits.IsEmpty).ToImmutableArray()
            }
        };

        LocalItemTemplate ReadTemplate(uint id,bool shopProduct=false)
        {
            if(templates.TryGetValue((id,shopProduct),out var ready))return ready;
            string? resource=_resources.TryResolve("equipment",id);bool isEquipment=resource is not null;
            resource??=_resources.Resolve("stackable",id);
            string text=_resources.Text(resource);
            // The target equipment level range on a scroll does not change the
            // scroll's own minimum level. Preserve the hash of the full script.
            if(!isEquipment&&text.Contains("[equipment condition]",StringComparison.Ordinal))
            {
                var fields=new GiftResourceScript(text).Fields;
                var blocks=fields.Where(f=>f.Name is "equipment condition" or "/equipment condition").ToArray();
                for(int i=blocks.Length-2;i>=0;i-=2)
                    if(blocks[i].Name=="equipment condition"&&blocks[i+1].Name=="/equipment condition")
                        text=text.Remove(blocks[i].Start,blocks[i+1].End-blocks[i].Start);
            }
            if(id==490011648)
            {
                // 公会币写了两行 [stackable type]，客户端以后一行为准。
                var types=new GiftResourceScript(text).Fields.Where(field=>field.Name=="stackable type").ToArray();
                if(types.Length>1)text=text.Replace("\r","").Remove(types[0].Start,types[0].End-types[0].Start);
            }
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(resource):null;
            LocalItemTemplate template;
            try{template=LocalPvfGiftItemTemplates.Parse(id,isEquipment,text,_resources.Hash(resource),tokens,shopProductSource:shopProduct,shopPaymentSource:!shopProduct);}
            catch(InvalidDataException ex)
            {throw new InvalidDataException($"NPC {(id==item?"product":"payment")} {id} has an incomplete acquisition template: {ex.Message}",ex);}
            return templates.GetOrAdd((id,shopProduct),template);
        }
    }

    private static ImmutableArray<LocalNpcPurchaseLimit> ReadNpcPurchaseLimits(GiftResourceScript script)
    {
        const string grammar=@"`(account|character|charac|integration)`\s+(?:`(daily|weekly|monthly|accumulate)`\s+)?([1-9]\d*)(?=\s|$)";
        // 旧字段名里的 daily 不代表按天，只有重置标记才决定周期。
        var legacy=script.Fields.Any(field=>field.Name=="reset daily purchase item")?LocalCashPurchasePeriod.Daily
            :script.Fields.Any(field=>field.Name=="reset monthly purchase item")?LocalCashPurchasePeriod.Monthly:LocalCashPurchasePeriod.Lifetime;
        string text=script.Last("purchase limit");
        if(text.Length==0)text=script.Last("daily purchase limit");
        return Regex.Matches(text,grammar,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
            .Select(row=>new LocalNpcPurchaseLimit(!row.Groups[1].Value.StartsWith("charac",StringComparison.OrdinalIgnoreCase),
                row.Groups[2].Value.ToLowerInvariant() switch
                {
                    "daily"=>LocalCashPurchasePeriod.Daily,"weekly"=>LocalCashPurchasePeriod.Weekly,
                    "monthly"=>LocalCashPurchasePeriod.Monthly,"accumulate"=>LocalCashPurchasePeriod.Lifetime,_=>legacy
                },(uint)Math.Min(int.MaxValue,ulong.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture))))
            .DistinctBy(limit=>limit.Account).ToImmutableArray();
    }

    private static uint Number(string value,string field)
        =>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)?number
            :throw new InvalidDataException("NPC field must contain exactly one nonnegative integer: "+field);
}
