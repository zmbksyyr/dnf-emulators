using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 统一 NPC 商店目录：由 pvf-s100 gen-shops 从 list/itemshop.lst、itemshop/*.shp
// 以及每个商品的 [price] / [need material] / [purchase limit] 生成。
// 购买规则不再按商店或材料逐个写死，新增/修改 PVF 商店后重新生成即可。
public sealed class NpcShopCatalog
{
    public sealed record Limit(bool Account, string Period, int Count);
    public sealed record Offer(long Price, long[] Materials, int MinLevel, Limit[] Limits, bool Stackable);

    private sealed class RawCatalog
    {
        public Dictionary<string, RawOffer> Offers { get; set; } = new();
        public long[] CommonItems { get; set; } = Array.Empty<long>();
    }
    private sealed class RawOffer
    {
        public long Price { get; set; }
        public long[] Materials { get; set; } = Array.Empty<long>();
        public int MinLevel { get; set; }
        public Limit[] Limits { get; set; } = Array.Empty<Limit>();
        public bool Stackable { get; set; }
    }

    private readonly Dictionary<(uint Npc, uint Shop, long Item), Offer> _offers = new();
    private readonly HashSet<long> _commonItems;
    private readonly HashSet<long> _shopGoods = new();

    public static readonly Lazy<NpcShopCatalog> Instance = new(() => new NpcShopCatalog());
    public static NpcShopCatalog Current => Instance.Value;

    private NpcShopCatalog()
    {
        using var stream = typeof(NpcShopCatalog).Assembly.GetManifestResourceStream("FreshRoot.npc-shops.json.gz")
            ?? throw new InvalidOperationException("FreshRoot.npc-shops.json.gz is missing");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        var raw = JsonSerializer.Deserialize<RawCatalog>(gz, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new RawCatalog();
        _commonItems = new HashSet<long>(raw.CommonItems ?? Array.Empty<long>());
        foreach (var (key, value) in raw.Offers)
        {
            var parts = key.Split(':');
            if (parts.Length != 3
                || !uint.TryParse(parts[0], out uint npc)
                || !uint.TryParse(parts[1], out uint shop)
                || !long.TryParse(parts[2], out long item)) continue;
            _offers[(npc, shop, item)] = new Offer(value.Price, value.Materials ?? Array.Empty<long>(),
                value.MinLevel, value.Limits ?? Array.Empty<Limit>(), value.Stackable);
            _shopGoods.Add(item);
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
    // 是否为 NPC 商店在售商品：这些商品脚本的 [need material] 是购买价格，开盒时不能再扣一次。
    public bool IsShopGood(long item) => _shopGoods.Contains(item);
}
