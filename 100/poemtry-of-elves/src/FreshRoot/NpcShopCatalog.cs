using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 统一 NPC 商店目录：由 PVF 的 list/itemshop.lst、itemshop/*.shp
// 以及每个商品的 [price] / [need material] / [purchase limit] 实时生成并经指纹缓存；
// PVF 不可用且无缓存时回退旧嵌入快照。购买规则不再按商店或材料逐个写死。
public sealed partial class NpcShopCatalog
{
    public sealed record Limit(bool Account, string Period, int Count);
    public sealed record Offer(long Price, long[] Materials, int MinLevel, Limit[] Limits, bool Stackable);

    private readonly Dictionary<(uint Npc, uint Shop, long Item), Offer> _offers = new();
    private readonly HashSet<long> _commonItems;
    private readonly HashSet<long> _shopGoods = new();
    // Only the same item and entire nonempty price qualify. Keys for other gifts remain payable.
    private readonly Dictionary<long,List<long[]>> _materialPrices=new();
    internal bool MatchesMaterialPrice(long item,long[] price) =>
        price.Length>0 && _materialPrices.TryGetValue(item,out var prices) && prices.Any(p=>p.SequenceEqual(price));

    public static Lazy<NpcShopCatalog> Instance = new(() => new NpcShopCatalog());
    public static NpcShopCatalog Current => Instance.Value;

    private NpcShopCatalog()
    {
        CachePayload raw = EnsurePayload();
        _commonItems = new HashSet<long>(raw.CommonItems ?? Array.Empty<long>());
        foreach (var (key, value) in raw.Offers)
        {
            var parts = key.Split(':');
            if (parts.Length != 3
                || !uint.TryParse(parts[0], out uint npc)
                || !uint.TryParse(parts[1], out uint shop)
                || !long.TryParse(parts[2], out long item)) continue;
            _offers[(npc, shop, item)] = value with
            {
                Materials = value.Materials ?? Array.Empty<long>(),
                Limits = value.Limits ?? Array.Empty<Limit>()
            };
            _shopGoods.Add(item);
            if(value.Stackable && value.Materials is {Length:>0} price){
                if(!_materialPrices.TryGetValue(item,out var prices))_materialPrices[item]=prices=new();
                prices.Add(price);
            }
        }
    }

    public int Count => _offers.Count;
    public Offer? Find(uint npc, uint shop, long item)
        => _offers.TryGetValue((npc, shop, item), out var offer) ? offer : null;
    // 某个 NPC 名下全部商店商品（C707 限购次数查询按 NPC 投影已购次数）。
    public IEnumerable<(uint Shop, long Item, Offer Offer)> OffersForNpc(uint npc)
        => _offers.Where(kv => kv.Key.Npc == npc).Select(kv => (kv.Key.Shop, kv.Key.Item, kv.Value));
    // 商店 [show account common inventory item on itemshop] 声明的大区共享材料。
    public bool IsAccountCommon(long item) => _commonItems.Contains(item);
    // 商品是否在售。校验开盒材料时使用 MatchesMaterialPrice 核实已支付的完整价格。
    public bool IsShopGood(long item) => _shopGoods.Contains(item);
}
