using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FreshRoot;

// NPC 商店目录直接从 Script.pvf 的 list/itemshop.lst、itemshop/*.shp
// 与商品脚本的 [price]/[need material]/[purchase limit] 解析，并经 PvfModuleCache 按指纹缓存。
public sealed partial class NpcShopCatalog
{
    public const int CacheSchemaVersion = 2;

    public sealed record CachePayload(Dictionary<string, Offer> Offers, long[] CommonItems);

    private static readonly object PayloadGate = new();
    private static CachePayload? _payload;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static int Warmup()
    {
        var data = EnsurePayload();
        return data.Offers.Count;
    }

    public static void ResetForTests()
    {
        lock (PayloadGate) _payload = null;
        _lastBuildReport = "";
        Instance = new Lazy<NpcShopCatalog>(() => new NpcShopCatalog());
    }

    private static CachePayload EnsurePayload()
    {
        lock (PayloadGate)
        {
            if (_payload != null) return _payload;
            CachePayload? cached = PvfModuleCache.LoadOrBuild<CachePayload>("npc-shops", CacheSchemaVersion, BuildFromPvf);
            _payload = cached ?? LoadLegacy();
            return _payload;
        }
    }

    private static CachePayload LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var stream = typeof(NpcShopCatalog).Assembly.GetManifestResourceStream("FreshRoot.npc-shops.json.gz")
            ?? throw new InvalidOperationException("FreshRoot.npc-shops.json.gz is missing");
        using var gz = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress);
        return System.Text.Json.JsonSerializer.Deserialize<CachePayload>(gz,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new CachePayload(new(), Array.Empty<long>());
    }

    private static CachePayload? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryGetList("list/itemshop.lst", out var shopList) || shopList.Count == 0)
        {
            _lastBuildReport = "list/itemshop.lst missing";
            return null;
        }

        var itemPaths = new Dictionary<long, (string Path, bool Stackable)>();
        if (PvfResources.TryGetList("list/stackable.lst", out var stackableList))
            foreach (var kv in stackableList) itemPaths[kv.Key] = (kv.Value, true);
        if (PvfResources.TryGetList("list/equipment.lst", out var equipmentList))
            foreach (var kv in equipmentList) itemPaths[kv.Key] = (kv.Value, false);

        var offers = new Dictionary<string, Offer>();
        var commonItems = new HashSet<long>();
        var parsedCache = new Dictionary<long, (Offer? Offer, string Reason)>();
        int shopCount = 0, shopMissing = 0, shopNoNpc = 0;

        foreach (var shopEntry in shopList)
        {
            if (!TryReadScript(shopEntry.Value, out string text) && !TryReadShopFallback(shopEntry.Value, out text)) { shopMissing++; continue; }
            var sections = ParseSections(text);
            // 攻坚商店等 .shp 没有 [NPC] 段（客户端按商店号直接打开），按 npc=0 收录，查询时按商店号回退。
            uint npc = uint.TryParse(Section(sections, "NPC").Trim(), out uint shopNpc) ? shopNpc : 0;
            if (npc == 0) shopNoNpc++;
            foreach (long commonId in SectionInts(sections, "show account common inventory item on itemshop"))
                if (commonId > 0) commonItems.Add(commonId);
            shopCount++;

            var ids = new HashSet<long>();
            foreach (Match listMatch in Regex.Matches(text, @"(?is)\[item list\]\s*(.*?)\s*\[/item list\]"))
                foreach (Match num in Regex.Matches(listMatch.Groups[1].Value, @"\d+"))
                    if (long.TryParse(num.Value, out long itemId) && itemId > 0) ids.Add(itemId);

            foreach (long itemId in ids)
            {
                if (!parsedCache.TryGetValue(itemId, out var parsed))
                {
                    parsed = ParseShopOffer(itemId, itemPaths);
                    parsedCache[itemId] = parsed;
                }
                if (parsed.Offer == null) continue;
                string key = $"{npc}:{shopEntry.Key}:{itemId}";
                offers.TryAdd(key, parsed.Offer);
            }
        }

        _lastBuildReport = $"shops={shopCount} offers={offers.Count} commonItems={commonItems.Count} shopMissing={shopMissing} shopNoNpc={shopNoNpc}";
        if (offers.Count == 0) return null;
        return new CachePayload(offers, commonItems.OrderBy(x => x).ToArray());
    }

    private static (Offer? Offer, string Reason) ParseShopOffer(long itemId, Dictionary<long, (string Path, bool Stackable)> itemPaths)
    {
        if (!itemPaths.TryGetValue(itemId, out var info)) return (null, "no-script-index");
        if (!TryReadScript(info.Path, out string text)) return (null, "script-missing");
        var sections = ParseSections(text);

        string priceRaw = Section(sections, "price").Trim();
        long price = 0;
        if (priceRaw.Length > 0 && (!long.TryParse(priceRaw, out price) || price < 0)) return (null, "bad-price");

        string materialRaw = Section(sections, "need material").Trim();
        var materials = new List<long>();
        if (materialRaw.Length > 0)
        {
            var tokens = Regex.Split(materialRaw, @"\s+").Where(t => t.Length > 0).ToArray();
            if (tokens.Length != 2 && tokens.Length != 4) return (null, "bad-materials");
            foreach (string tok in tokens)
            {
                if (!long.TryParse(tok, out long v) || v <= 0) return (null, "bad-materials");
                materials.Add(v);
            }
            if (materials.Where((v, i) => i % 2 == 0).Contains(itemId)) return (null, "self-material");
        }
        if (price == 0 && materials.Count == 0) return (null, "no-cost");

        int minLevel = 0;
        string minRaw = Section(sections, "purchase minimum level").Trim();
        if (minRaw.Length > 0 && (!int.TryParse(minRaw, out minLevel) || minLevel < 0)) return (null, "bad-min-level");

        var limits = new List<Limit>();
        bool hasModernLimit = sections.ContainsKey("purchase limit");
        string limitRaw = Section(sections, "purchase limit").Trim();
        bool hasLegacyLimit = sections.ContainsKey("daily purchase limit");
        string legacyRaw = Section(sections, "daily purchase limit").Trim();
        bool dailyReset = sections.ContainsKey("reset daily purchase item");
        bool monthlyReset = sections.ContainsKey("reset monthly purchase item");
        if (hasModernLimit)
        {
            if (limitRaw.Length == 0 || hasLegacyLimit || dailyReset || monthlyReset) return (null, "bad-limit");
            const string grammar = @"`(account|character)`\s+`(daily|weekly|monthly|accumulate)`\s+(\d+)";
            var rows = Regex.Matches(limitRaw, grammar, RegexOptions.IgnoreCase);
            if (rows.Count == 0 || rows.Count > 2 || Regex.Replace(limitRaw, grammar, "", RegexOptions.IgnoreCase).Trim().Length != 0)
                return (null, "bad-limit");
            foreach (Match row in rows)
            {
                if (!int.TryParse(row.Groups[3].Value, out int count) || count <= 0) return (null, "bad-limit");
                limits.Add(new Limit(row.Groups[1].Value.Equals("account", StringComparison.OrdinalIgnoreCase),
                    row.Groups[2].Value.ToLowerInvariant(), count));
            }
        }
        else if (hasLegacyLimit)
        {
            if (legacyRaw.Length == 0 || (dailyReset && monthlyReset)) return (null, "bad-limit");
            var old = Regex.Match(legacyRaw, @"^`(account|character|charac)`\s+([1-9]\d*)$", RegexOptions.IgnoreCase);
            if (!old.Success || !int.TryParse(old.Groups[2].Value, out int count)) return (null, "bad-limit");
            // 旧式 [daily purchase limit] 字段名不代表按天：只有 reset daily/monthly 标记才重置，否则累计。
            string period = dailyReset ? "daily" : monthlyReset ? "monthly" : "accumulate";
            limits.Add(new Limit(old.Groups[1].Value.Equals("account", StringComparison.OrdinalIgnoreCase), period, count));
        }
        else if (dailyReset || monthlyReset) return (null, "bad-limit");

        return (new Offer(price, materials.ToArray(), minLevel, limits.ToArray(), info.Stackable), "");
    }

    private static bool TryReadShopFallback(string relativePath, out string text)
    {
        text = "";
        string rel = relativePath.Replace('\\', '/').Trim().TrimStart('/');
        int slash = rel.LastIndexOf('/');
        string file = slash >= 0 ? rel.Substring(slash + 1) : rel;
        return file.Length > 0 && TryReadScript("itemshop/" + file, out text);
    }

    private static bool TryReadScript(string relativePath, out string text)
    {
        text = "";
        string rel = relativePath.Replace('\\', '/').Trim().TrimStart('/');
        if (rel.Length == 0) return false;
        if (PvfResources.TryRead(rel, out text)) return true;
        int slash = rel.LastIndexOf('/');
        string dir = slash >= 0 ? rel.Substring(0, slash + 1) : "";
        string file = slash >= 0 ? rel.Substring(slash + 1) : rel;
        foreach (string prefix in new[] { "(r)", "chn_", "(r)chn_" })
            if (PvfResources.TryRead(dir + prefix + file, out text)) return true;
        text = "";
        return false;
    }

    private static Dictionary<string, string> ParseSections(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? tag = null;
        var sb = new StringBuilder();
        void Flush()
        {
            if (tag == null) return;
            string value = sb.ToString();
            if (!result.ContainsKey(tag)) result[tag] = value;
            else result[tag] = result[tag] + "\n" + value;
            sb.Clear();
        }
        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length >= 2 && line[0] == '[' && line[^1] == ']')
            {
                Flush();
                tag = line[1] == '/' ? null : line.Substring(1, line.Length - 2);
                continue;
            }
            if (tag != null) sb.AppendLine(raw);
        }
        Flush();
        return result;
    }

    private static string Section(Dictionary<string, string> sections, string tag) =>
        sections.TryGetValue(tag, out var v) ? v : "";

    private static long[] SectionInts(Dictionary<string, string> sections, string tag)
    {
        string raw = Section(sections, tag);
        var list = new List<long>();
        foreach (Match m in Regex.Matches(raw, @"-?\d+"))
            if (long.TryParse(m.Value, out long v)) list.Add(v);
        return list.ToArray();
    }
}
