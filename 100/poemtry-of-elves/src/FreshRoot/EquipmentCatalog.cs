using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// 装备相关五张表（meta/wear/kinds/price/repair）统一从 Script.pvf 的 list/equipment.lst + .equ 解析，
// 一次扫描同时产出五张表，经 PvfModuleCache 按 PVF 指纹缓存。
// PVF 不可用且库无缓存时回退旧的嵌入 JSON 快照。
public static class EquipmentCatalog
{
    public const int CacheSchemaVersion = 5;

    // Materials: 0 non-armor, 1 cloth, 2 leather, 3 light (larmor), 4 heavy (harmor), 5 plate.
    // Tag bit 0x100 marks paths under equipment/character/common/ (normal gear pool).
    public const int CommonPathTag = 0x100;

    public sealed record Payload(
        Dictionary<int, int[]> Meta,
        Dictionary<long, int[]> Wear,
        Dictionary<long, string> Kinds,
        Dictionary<int, int> Price,
        Dictionary<int, int[]> Repair,
        Dictionary<long, string>? Categories = null,
        Dictionary<long, int>? Material = null,
        Dictionary<long, int>? Set = null);


    private static readonly Dictionary<string, int> SlotByKind = new(StringComparer.OrdinalIgnoreCase)
    {
        ["[weapon]"] = 11,
        ["[shoulder]"] = 12,
        ["[coat]"] = 13,
        ["[waist]"] = 14,
        ["[pants]"] = 15,
        ["[shoes]"] = 16,
        ["[title name]"] = 17,
        ["[support]"] = 18,
        ["[magic stone]"] = 19,
        ["[earring]"] = 20,
        ["[amulet]"] = 21,
        ["[wrist]"] = 22,
        ["[ring]"] = 23
    };

    // 服务端自定义时装（狂风套，仅存在于 unique-avatars.json / 展示变体，不在 PVF 装备列表中），
    // 保留其部位类别，避免自定义装扮丢失槽位识别。
    private static readonly Dictionary<long, string> CustomAvatarKinds = new()
    {
        [412550318] = "[hat avatar]",
        [412560226] = "[hair avatar]",
        [412570182] = "[face avatar]",
        [412500277] = "[coat avatar]",
        [412510243] = "[pants avatar]",
        [412540248] = "[shoes avatar]",
        [412520229] = "[breast avatar]",
        [412530208] = "[waist avatar]"
    };

    private static Lazy<Payload> Data = new(Load, true);
    private static string _lastBuildReport = "";

    public static Dictionary<int, int[]> Meta => Data.Value.Meta;
    public static Dictionary<long, int[]> Wear => Data.Value.Wear;
    public static Dictionary<long, string> Kinds => Data.Value.Kinds;
    public static Dictionary<int, int> Price => Data.Value.Price;
    public static Dictionary<int, int[]> Repair => Data.Value.Repair;
    public static Dictionary<long, int> Material => Data.Value.Material ?? EmptyMaterial;
    public static Dictionary<long, int> PartSet => Data.Value.Set ?? EmptySet;
    private static readonly Dictionary<long, int> EmptyMaterial = new();
    private static readonly Dictionary<long, int> EmptySet = new();

    // PVF 的 [item category] 含 `clear avatar` 即为克隆装扮（普通/稀有/神器同一规则）。
    // 只按资源标签判断，不按名称或固定编号；PVF 不可用（嵌入兜底快照无该列）时返回 false，
    // 克隆外观功能随之关闭，其它装备数据不受影响。
    public static bool IsCloneAvatar(long id) =>
        Data.Value.Categories is { } map && map.TryGetValue(id, out var category) &&
        category.Contains("clear avatar", StringComparison.OrdinalIgnoreCase);

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static string Warmup()
    {
        var d = Data.Value;
        return $"items={d.Meta.Count} wear={d.Wear.Count} kinds={d.Kinds.Count} price={d.Price.Count} repair={d.Repair.Count}";
    }

    public static void ResetForTests() => Data = new Lazy<Payload>(Load, true);

    private static Payload Load()
    {
        Payload? cached = PvfModuleCache.LoadOrBuild<Payload>("equipment-catalog", CacheSchemaVersion, BuildFromPvf);
        if (cached != null) return cached;
        return LoadLegacy();
    }

    private sealed class ParsedRow
    {
        public int Id;
        public int Rarity, MinLv, WearCorrection, Dur, Price = -1, Value = -1, RepairPrice, Grade, SetIndex;
        public bool HasDur, HasValue, HasPrice;
        public string Kind = "";
        public string ImportPath = "";
        public string Category = "";
    }

    private static Payload? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryGetList("list/equipment.lst", out var list) || list.Count == 0)
        {
            _lastBuildReport = "list/equipment.lst missing";
            return null;
        }
        var entries = list.OrderBy(x => x.Key).Select(x => (Id: (int)x.Key, Path: x.Value)).ToArray();
        var rows = new ParsedRow?[entries.Length];
        Parallel.For(0, entries.Length, i =>
        {
            var entry = entries[i];
            if (PvfResources.TryRead(entry.Path, out string text))
                rows[i] = ParseRow(entry.Id, text);
            else
                rows[i] = new ParsedRow { Id = entry.Id };
        });

        var meta = new Dictionary<int, int[]>(entries.Length);
        var kinds = new Dictionary<long, string>(entries.Length);
        var wear = new Dictionary<long, int[]>(82000);
        var price = new Dictionary<int, int>(70000);
        var repair = new Dictionary<int, int[]>(60000);
        var clones = new Dictionary<long, string>(256);
        var material = new Dictionary<long, int>(entries.Length);
        var setIndex = new Dictionary<long, int>(entries.Length);

        var importSlotCache = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row == null) continue;
            material[row.Id] = PathMaterial(entries[index].Path)
                | (entries[index].Path.StartsWith("equipment/character/common/", StringComparison.OrdinalIgnoreCase) ? CommonPathTag : 0);
            if (row.SetIndex > 0) setIndex[row.Id] = row.SetIndex;
            meta[row.Id] = new[] { row.Rarity, row.MinLv, row.Dur, row.WearCorrection };
            if (row.Kind.Length > 0) kinds[row.Id] = row.Kind;
            // 只保留克隆装扮的类别，避免把全部道具类别都塞进缓存。
            if (row.Category.Contains("clear avatar", StringComparison.OrdinalIgnoreCase)) clones[row.Id] = row.Category;
            int slot = -1;
            if (row.Kind.Length > 0)
            {
                if (!SlotByKind.TryGetValue(row.Kind, out slot)) slot = -1;
            }
            else if (row.ImportPath.Length > 0)
            {
                slot = ResolveImportedSlot(row.ImportPath, importSlotCache, 0);
            }
            if (slot >= 0)
            {
                int sell = row.HasValue ? Math.Max(1, row.Value / 5)
                    : row.HasPrice ? Math.Max(1, row.Price / 5) : -1;
                wear[row.Id] = new[] { slot, sell };
            }
            if (row.Price > 0) price[row.Id] = row.Price;
            if (row.HasDur && row.Dur > 0)
                repair[row.Id] = new[] { row.RepairPrice, row.Grade, row.Dur };
        }

        foreach (var kv in CustomAvatarKinds) kinds.TryAdd(kv.Key, kv.Value);
        _lastBuildReport = $"items={meta.Count} wear={wear.Count} kinds={kinds.Count} price={price.Count} repair={repair.Count} clones={clones.Count} material={material.Count} set={setIndex.Count}";
        return new Payload(meta, wear, kinds, price, repair, clones, material, setIndex);
    }

    private static int PathMaterial(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        foreach (var segment in path.Split('/'))
        {
            switch (segment.ToLowerInvariant())
            {
                case "cloth": return 1;
                case "leather": return 2;
                case "larmor": return 3;
                case "harmor": return 4;
                case "plate": return 5;
            }
        }
        return 0;

    }

    private static int ResolveImportedSlot(string importPath, ConcurrentDictionary<string, int> cache, int depth)
    {
        if (depth > 4 || string.IsNullOrEmpty(importPath)) return -1;
        if (cache.TryGetValue(importPath, out int cached)) return cached;
        int slot = -1;
        if (PvfResources.TryRead(importPath, out string text))
        {
            ParseImportHeader(text, out string kind, out string nested);
            if (kind.Length > 0)
            {
                if (!SlotByKind.TryGetValue(kind, out slot)) slot = -1;
            }
            else if (nested.Length > 0)
            {
                slot = ResolveImportedSlot(nested, cache, depth + 1);
            }
        }
        cache[importPath] = slot;
        return slot;
    }

    private static void ParseImportHeader(string text, out string kind, out string nested)
    {
        kind = "";
        nested = "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length < 3 || line[0] != '[') continue;
            int close = line.IndexOf(']');
            if (close < 2 || (close + 1 < line.Length && line[close + 1] == '/')) continue;
            string tag = line.Substring(1, close - 1).Trim();
            if (!seen.Add(tag)) continue;
            if (!tag.Equals("equipment type", StringComparison.OrdinalIgnoreCase)
                && !tag.Equals("import script", StringComparison.OrdinalIgnoreCase)) continue;
            string value = NextValue(lines, i);
            if (tag.Equals("equipment type", StringComparison.OrdinalIgnoreCase))
            {
                kind = Backtick(value);
                if (kind.Length > 0) return;
            }
            else
            {
                string p = Backtick(value);
                if (p.Length > 0) nested = p.StartsWith("equipment/", StringComparison.OrdinalIgnoreCase) ? p : "equipment/" + p.TrimStart('/');
            }
        }
    }

    private static ParsedRow ParseRow(int id, string text)
    {
        var row = new ParsedRow { Id = id };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length < 3 || line[0] != '[') continue;
            int close = line.IndexOf(']');
            if (close < 2 || (close + 1 < line.Length && line[close + 1] == '/')) continue;
            string tag = line.Substring(1, close - 1).Trim().ToLowerInvariant();
            if (tag != "rarity" && tag != "minimum level" && tag != "correction equipped level" && tag != "durability" && tag != "price"
                && tag != "value" && tag != "repair price" && tag != "grade"
                && tag != "equipment type" && tag != "item category" && tag != "import script" && tag != "part set index") continue;
            if (!seen.Add(tag)) continue;
            string value = NextValue(lines, i);
            switch (tag)
            {
                case "rarity": row.Rarity = FirstInt(value, 0); break;
                case "correction equipped level": row.WearCorrection = FirstInt(value, 0); break;
                case "minimum level": row.MinLv = FirstInt(value, 0); break;
                case "durability": row.HasDur = true; row.Dur = FirstInt(value, 0); break;
                case "price": row.HasPrice = true; row.Price = FirstInt(value, -1); break;
                case "value": row.HasValue = true; row.Value = FirstInt(value, -1); break;
                case "repair price": row.RepairPrice = FirstInt(value, 0); break;
                case "grade": row.Grade = FirstInt(value, 0); break;
                case "part set index": row.SetIndex = FirstInt(value, 0); break;
                case "equipment type": row.Kind = Backtick(value); break;
                case "item category": row.Category = Backtick(value); break;
                case "import script":
                    string p = Backtick(value);
                    if (p.Length > 0)
                        row.ImportPath = p.StartsWith("equipment/", StringComparison.OrdinalIgnoreCase) ? p : "equipment/" + p.TrimStart('/');
                    break;
            }
        }
        return row;
    }

    private static string NextValue(string[] lines, int index)
    {
        for (int j = index + 1; j < lines.Length; j++)
        {
            string v = lines[j].Trim();
            if (v.Length > 0) return v;
        }
        return "";
    }

    private static int FirstInt(string s, int fallback)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                int start = i;
                if (c == '-') i++;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                if (int.TryParse(s.AsSpan(start, i - start), out int value)) return value;
                return fallback;
            }
        }
        return fallback;
    }

    private static string Backtick(string s)
    {
        int a = s.IndexOf('`');
        if (a < 0) return "";
        int b = s.IndexOf('`', a + 1);
        return b < 0 ? "" : s.Substring(a + 1, b - a - 1).Trim();
    }

    private static Payload LoadLegacy()
    {
        var asm = typeof(EquipmentCatalog).Assembly;
        static T ReadGz<T>(System.Reflection.Assembly asm, string resource, JsonSerializerOptions? opts = null)
        {
            using var f = asm.GetManifestResourceStream("FreshRoot." + resource)!;
            using var z = new GZipStream(f, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<T>(z, opts)!;
        }
        var wear = ReadGz<Dictionary<long, int[]>>(asm, "wear-sale.json.gz");
        var meta = ReadGz<Dictionary<int, int[]>>(asm, "equipment-meta.json.gz");
        var kinds = ReadGz<Dictionary<long, string>>(asm, "equipment-kinds.json.gz");
        // V34 equipment.lst entries missing from the embedded catalog.
        foreach (long id in new long[] { 63502, 63505, 63508, 63511, 63514 })
            kinds.TryAdd(id, "[artifact red]");
        kinds.TryAdd(400990074, "[creature]");
        kinds.TryAdd(400990109, "[creature]");
        var price = ReadGz<Dictionary<int, int>>(asm, "equipment-price.json.gz");
        using var repRaw = asm.GetManifestResourceStream("FreshRoot.equipment-repair.json")!;
        var repair = JsonSerializer.Deserialize<Dictionary<int, int[]>>(repRaw)!;
        return new Payload(meta, wear, kinds, price, repair, new Dictionary<long, string>());

    }
}
