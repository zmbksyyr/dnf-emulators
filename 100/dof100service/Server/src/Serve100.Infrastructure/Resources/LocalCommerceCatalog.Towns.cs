using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record TownCommerceGap(uint Npc,uint Shop,string Path,string Reason);

public sealed partial class LocalCommerceCatalog
{
    private TownRouteCatalog.CommerceScenes? _townScenes;
    private readonly Dictionary<(uint Npc,uint Shop),HashSet<uint>> _townShops=[];
    private readonly HashSet<uint> _merchantNpcs=[];
    // 同一商店的商品不分 NPC、职业和剧情：客户端能打开商店就按商店号和商品号成交。
    private readonly Dictionary<(uint Shop,uint Item),LocalNpcOffer> _shopGoods=[];
    private readonly Dictionary<(uint Shop,uint Item),string> _shopGoodsGaps=[];
    private readonly HashSet<uint> _shops=[];
    private readonly List<TownCommerceGap> _townGaps=[];
    public int TownCount=>_townScenes?.TownCount??0;
    public int AreaCount=>_townScenes?.AreaCount??0;
    public int MerchantCount=>_merchantNpcs.Count;
    public int ShopCount=>_townShops.Count;
    public int SharedShopPlacementCount=>_townShops.Sum(row=>row.Value.Count(npc=>npc!=row.Key.Npc));
    public ImmutableArray<TownRoutingGap> SceneGaps=>_townScenes?.Gaps??[];
    public ImmutableArray<TownCommerceGap> MerchantGaps=>_townGaps.ToImmutableArray();
    private sealed record PreparedShopProducts(long[] Values);
    private void PrepareTownMerchants(HashSet<uint> supported)
    {
        _townScenes=TownRouteCatalog.CommerceScenes.Read(_resources);
        var shops=new LocalPvfNpcShopCatalog(_resources);
        // Preparation-only cache, bounded by distinct IDs in the bounded shop
        // resources. No per-job reparse of the same item or entire product list.
        var products=new Dictionary<uint,LocalNpcOffer?>();
        var productFailures=new Dictionary<uint,string>();
        var purchaseTemplates=new ConcurrentDictionary<(uint Item,bool Product),LocalItemTemplate>();
        var reportedProducts=new HashSet<(uint Npc,uint Shop,uint Item)>();
        var trading=_resources.OptionalText("etc/tradingsystem.etc");
        // 商店之间大量共用商品，先把全部货架的商品一次读齐。
        ReadProducts(_resources.OptionalIndex("itemshop").Where(row=>row.Key is >0 and <=uint.MaxValue)
            .Select(row=>_resources.OptionalText(row.Value)).OfType<string>()
            .SelectMany(text=>LocalPvfNpcShopCatalog.AllProducts(text,_resources)));
        foreach(uint npc in _townScenes.Npcs.Order())
        {
            string? path=_resources.TryResolve("npc",npc);
            string? script=path is null?null:_resources.OptionalText(path);
            if(script is null){_townGaps.Add(new(npc,0,path??"","NPC resource is unavailable"));continue;}
            string role;
            try{role=CommerceResourceTexts.Block(script,"role");}
            catch(InvalidDataException ex){_townGaps.Add(new(npc,0,path!,ex.Message));continue;}
            var roles=Regex.Matches(role,@"`\[item shop\]`\s+(\d+)(?=\s|$)",RegexOptions.IgnoreCase);
            bool disassembly=Regex.IsMatch(role,@"`\[disjoint item\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase);
            bool trader=trading is not null&&Regex.IsMatch(role,@"`\[trading system\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase);
            if(trader)PrepareTradingNpc(npc,trading!,purchaseTemplates,supported);
            if(roles.Count==0&&!disassembly&&!trader)continue;
            if(disassembly)_merchantNpcs.Add(npc);
            foreach(Match match in roles)
            {
                if(!uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint shop)||shop==0)continue;
                string? shopPath=_resources.TryResolve("itemshop",shop);
                if(shopPath is not null)shopPath=SeriaShop(npc,shop,shopPath);
                string? shopScript=shopPath is null?null:_resources.OptionalText(shopPath);
                if(shopScript is null){_townGaps.Add(new(npc,shop,shopPath??"","Shop resource is unavailable"));continue;}
                uint owner=Owner(shopScript);
                // 02FCA4B9..4D2 sets A2114B0 from shop.NPC, not the placed
                // actor. BUY21 and SELL22 send that same canonical identity.
                if(!_townShops.TryGetValue((owner,shop),out var placements))_townShops.Add((owner,shop),placements=[]);
                placements.Add(npc);_merchantNpcs.Add(npc);
                if(npc==2&&shop==15&&shopPath!.Equals("itemshop/(r)equipmentshop7.shp",StringComparison.OrdinalIgnoreCase))
                {
                    try{PrepareSeriaExchange(shopScript,supported);}
                    catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,shopPath,ex.Message));}
                }
                PrepareProducts(npc,owner,shop,shopPath!,shopScript);
            }
        }
        // 攻坚、地下城和剧情阶段的商店没有城镇摆放点，仍按客户端商店表全部读入。
        foreach(var (id,path) in _resources.OptionalIndex("itemshop").OrderBy(row=>row.Key))
        {
            if(id is <=0 or >uint.MaxValue||_shops.Contains((uint)id)||_resources.OptionalText(path) is not {} text)continue;
            uint owner=Owner(text);
            PrepareProducts(owner,owner,(uint)id,path,text);
        }

        static uint Owner(string script)
            =>LocalPvfNpcShopCatalog.Values(CommerceResourceTexts.Section(script,"NPC")).FirstOrDefault(id=>id is >0 and <=uint.MaxValue) is var id?(uint)id:0;
        void ReadProducts(IEnumerable<uint> items)
        {
            foreach(var (item,row) in items.Distinct().Where(id=>!products.ContainsKey(id)).Ahead(ReadProduct))
            {
                products.Add(item,row.Offer);
                if(row.Failure is not null)productFailures.Add(item,row.Failure);
            }
        }
        (LocalNpcOffer? Offer,string? Failure) ReadProduct(uint item)
        {
            try
            {
                try
                {
                    var offer=shops.ReadProduct(item);
                    return(UpgradeNpcPurchase(new(item,checked((uint)offer.UnitPrice),offer.Equipment),purchaseTemplates),null);
                }
                catch(InvalidDataException)
                {
                    return(ReadNpcPurchase(item,purchaseTemplates),null);
                }
            }
            catch(InvalidDataException ex){return(null,ex.Message);}
            catch(FileNotFoundException){return(null,"An offered item resource is unavailable");}
        }
        void PrepareProducts(uint npc,uint owner,uint shop,string shopPath,string shopScript)
        {
            if(!_shops.Add(shop))return;
            var stock=LocalPvfNpcShopCatalog.AllProducts(shopScript,_resources).ToArray();
            ReadProducts(stock);
            foreach(uint item in stock)
            {
                if(SeriaExchange?.Product.TemplateId==item&&owner==2&&shop==15)continue;
                var product=products[item];
                if(product is null)
                {
                    string reason=productFailures.GetValueOrDefault(item,"Unsupported product");
                    _shopGoodsGaps[(shop,item)]=reason;
                    _npcProductGaps.Add(new(owner,shop,item,shopPath,reason));
                    continue;
                }
                _shopGoods[(shop,item)]=product;supported.Add(item);
                if(product.Purchase is {} purchase)
                    foreach(var payment in purchase.Payments)supported.Add(payment.Template.TemplateId);
            }
            for(byte job=0;job<16;job++)
            {
                long[] ids;
                try{ids=_resources.Cached("shop-products","amounts-v3|"+shopPath+"|"+job.ToString(CultureInfo.InvariantCulture),
                    ()=>new PreparedShopProducts(shops.ReadShopProducts(shopScript,job).ToArray())).Values;}
                catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,shopPath,ex.Message));return;}
                foreach(long id in ids)
                    if(_shopGoods.TryGetValue((shop,(uint)id),out var product))_npc[(owner,shop,job,(uint)id)]=product;
            }
        }
    }
}
