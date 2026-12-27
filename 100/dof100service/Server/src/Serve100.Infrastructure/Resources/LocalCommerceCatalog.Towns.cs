using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record TownCommerceGap(uint Npc,uint Shop,string Path,string Reason);

public sealed partial class LocalCommerceCatalog
{
    private TownRouteCatalog.CommerceScenes? _townScenes;
    private TownCommerceVisibility? _visibility;
    private readonly Dictionary<(uint Npc,uint Shop),HashSet<uint>> _townShops=[];
    private readonly HashSet<uint> _merchantNpcs=[];
    private readonly HashSet<uint> _disassemblers=[];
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
        var scripts=new Dictionary<uint,string>();
        // Preparation-only cache, bounded by distinct IDs in the bounded shop
        // resources. No per-job reparse of the same item or entire product list.
        var products=new Dictionary<uint,LocalNpcOffer?>();
        var productFailures=new Dictionary<uint,string>();
        var purchaseTemplates=new Dictionary<(uint Item,bool Product),LocalItemTemplate>();
        var reportedProducts=new HashSet<(uint Npc,uint Shop,uint Item)>();
        var trading=_resources.OptionalText("etc/tradingsystem.etc");
        foreach(uint npc in _townScenes.Npcs.Order())
        {
            string? path=_resources.TryResolve("npc",npc);
            string? script=path is null?null:_resources.OptionalText(path);
            if(script is null){_townGaps.Add(new(npc,0,path??"","NPC resource is unavailable"));continue;}
            string role;
            try{role=CommerceResourceTexts.Block(script,"role");}
            catch(InvalidDataException ex){_townGaps.Add(new(npc,0,path!,ex.Message));continue;}
            PrepareCraftNpc(npc,script);
            var roles=Regex.Matches(role,@"`\[item shop\]`\s+(\d+)(?=\s|$)",RegexOptions.IgnoreCase);
            bool disassembly=Regex.IsMatch(role,@"`\[disjoint item\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase);
            bool trader=trading is not null&&Regex.IsMatch(role,@"`\[trading system\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase);
            if(trader)PrepareTradingNpc(npc,trading!,purchaseTemplates,supported);
            if(roles.Count==0&&!disassembly&&!trader && !_craftNpcs.Values.Any(npcs=>npcs.Contains(npc)))continue;
            scripts.Add(npc,script);
            if(disassembly){_disassemblers.Add(npc);_merchantNpcs.Add(npc);}
            foreach(Match match in roles)
            {
                if(!uint.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint shop)||shop==0)continue;
                string? shopPath=_resources.TryResolve("itemshop",shop);
                if(shopPath is not null)shopPath=SeriaShop(npc,shop,shopPath);
                string? shopScript=shopPath is null?null:_resources.OptionalText(shopPath);
                if(shopScript is null){_townGaps.Add(new(npc,shop,shopPath??"","Shop resource is unavailable"));continue;}
                if(!uint.TryParse(CommerceResourceTexts.Section(shopScript,"NPC").Trim(),out uint owner)||owner==0
                    || _resources.TryResolve("npc",owner) is not {} ownerPath || _resources.OptionalText(ownerPath) is null)
                {_townGaps.Add(new(npc,shop,shopPath!,"Shop wire NPC binding has no valid NPC resource"));continue;}
                // 02FCA4B9..4D2 sets A2114B0 from shop.NPC, not the placed
                // actor. BUY21 and SELL22 send that same canonical identity.
                if(!_townShops.TryGetValue((owner,shop),out var placements))_townShops.Add((owner,shop),placements=[]);
                placements.Add(npc);_merchantNpcs.Add(npc);
                _repairNpcs.Add(npc);
                if(npc==2&&shop==15&&shopPath!.Equals("itemshop/(r)equipmentshop7.shp",StringComparison.OrdinalIgnoreCase))
                {
                    try{PrepareSeriaExchange(shopScript,supported);}
                    catch(InvalidDataException ex){_townGaps.Add(new(npc,shop,shopPath,ex.Message));}
                }
                PrepareProducts(npc,owner,shop,shopPath!,shopScript);
            }
        }
        foreach(var (owner,shop) in LocalRaidShopRules.Shops)
        {
            if(_resources.TryResolve("itemshop",shop) is not {} shopPath||_resources.OptionalText(shopPath) is not {} shopScript)
            {_townGaps.Add(new(owner,shop,"","Shop resource is unavailable"));continue;}
            PrepareProducts(owner,owner,shop,shopPath,shopScript);
        }
        _visibility=TownCommerceVisibility.Read(_resources,scripts,_townGaps);

        void PrepareProducts(uint npc,uint owner,uint shop,string shopPath,string shopScript)
        {
            string? failure=null;
            for(byte job=0;job<16;job++)
            {
                long[] ids;
                try{ids=_resources.Cached("shop-products","amounts-v2|"+shopPath+"|"+job.ToString(CultureInfo.InvariantCulture),
                    ()=>new PreparedShopProducts(shops.ReadShopProducts(shopScript,job).ToArray())).Values;}
                catch(InvalidDataException ex){failure=ex.Message;break;}
                foreach(long id in ids)
                {
                    uint item=(uint)id;
                    if(SeriaExchange?.Product.TemplateId==item&&owner==2&&shop==15)continue;
                    if(!products.TryGetValue(item,out var product))
                    {
                        try
                        {
                            try
                            {
                                var offer=shops.ReadProduct(id);
                                product=UpgradeNpcPurchase(new(item,checked((uint)offer.UnitPrice),offer.Equipment),purchaseTemplates);
                            }
                            catch(InvalidDataException)
                            {
                                product=ReadNpcPurchase(item,purchaseTemplates);
                            }
                        }
                        catch(InvalidDataException ex){productFailures[item]=ex.Message;}
                        catch(FileNotFoundException){productFailures[item]="An offered item resource is unavailable";}
                        products.Add(item,product);
                    }
                    if(product is null)
                    {
                        if(reportedProducts.Add((owner,shop,item)))
                            _npcProductGaps.Add(new(owner,shop,item,shopPath,productFailures.GetValueOrDefault(item,"Unsupported product")));
                        continue;
                    }
                    _npc[(owner,shop,job,item)]=product;supported.Add(item);
                    if(product.Purchase is {} purchase)
                        foreach(var payment in purchase.Payments)supported.Add(payment.Template.TemplateId);
                }
            }
            if(failure is not null)_townGaps.Add(new(npc,shop,shopPath,failure));
        }
    }
}
