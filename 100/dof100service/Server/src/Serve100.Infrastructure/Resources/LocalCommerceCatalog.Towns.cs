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
    private void PrepareTownMerchants(HashSet<uint> supported)
    {
        _townScenes=TownRouteCatalog.CommerceScenes.Read(_resources);
        var shops=new LocalPvfNpcShopCatalog(_resources);
        var scripts=new Dictionary<uint,string>();
        // Preparation-only cache, bounded by distinct IDs in the bounded shop
        // resources. No per-job reparse of the same item or entire product list.
        var products=new Dictionary<uint,LocalNpcOffer?>();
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
            if(roles.Count==0&&!disassembly && !_craftNpcs.Values.Any(npcs=>npcs.Contains(npc)))continue;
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
                    // Other regional products keep their existing closed acquisition policy.
                    shopScript=Regex.Replace(shopScript,@"(?ims)^\[show account common inventory item on itemshop\].*?^\[/show account common inventory item on itemshop\]\s*","");
                }
                string? failure=null;
                for(byte job=0;job<16;job++)
                {
                    HashSet<long> ids;
                    try{ids=LocalPvfNpcShopCatalog.ParseProducts(shopScript,job);}
                    catch(InvalidDataException ex){failure=ex.Message;break;}
                    foreach(long id in ids)
                    {
                        uint item=(uint)id;
                        if(!products.TryGetValue(item,out var product))
                        {
                            try
                            {
                                var offer=shops.ReadProduct(id);
                                product=new(item,checked((uint)offer.UnitPrice),offer.Equipment);
                            }
                            catch(InvalidDataException){/* Unsupported item price rules stay closed. */}
                            catch(FileNotFoundException){failure="An offered item resource is unavailable";}
                            products.Add(item,product);
                        }
                        if(product is null)continue;
                        _npc[(owner,shop,job,item)]=product;supported.Add(item);
                    }
                }
                if(failure is not null)_townGaps.Add(new(npc,shop,shopPath!,failure));
            }
        }
        _visibility=TownCommerceVisibility.Read(_resources,scripts,_townGaps);
    }
}
