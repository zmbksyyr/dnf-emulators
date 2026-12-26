using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace FreshRoot;

// 成长支援司令部·史诗装备变换（事件 609）可变换池。
// 规则：只变换 Lv100 史诗防具/首饰/特殊装备（非武器），保留部位，材质可转换，
// 结果从同部位的普通装备池（equipment/character/common/）随机抽取。
public static class EpicChangeCatalog
{
    public const long Sand = 490025851;   // 金光细沙
    public const int SandCost = 20;

    // 可参与变换的部位（EquipmentCatalog.Kinds 的 [equipment type] 值）。
    // 值只做稳定分组键使用。
    private static readonly Dictionary<string, int> EligibleKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["[shoulder]"] = 1,
        ["[coat]"] = 2,
        ["[waist]"] = 3,
        ["[pants]"] = 4,
        ["[shoes]"] = 5,
        ["[support]"] = 6,
        ["[magic stone]"] = 7,
        ["[earring]"] = 8,
        ["[amulet]"] = 9,
        ["[wrist]"] = 10,
        ["[ring]"] = 11,
    };

    public static int KindOf(long item) =>
        EquipmentCatalog.Kinds.TryGetValue(item, out string kind) && kind != null &&
        EligibleKinds.TryGetValue(kind, out int code) ? code : 0;

    // 普通装备池（equipment/character/common/）标记；排除永恒大陆等非普通路径史诗。
    public static bool IsCommon(long item) =>
        EquipmentCatalog.Material.TryGetValue(item, out int tag) &&
        (tag & EquipmentCatalog.CommonPathTag) != 0;

    // 永恒大陆（巨龙的秘宝）功能型史诗套装：不属于普通100级深渊史诗，禁止进入变换池。
    public static bool IsEternalContinent(long item)
    {
        int set = SetOf(item);
        return set >= 16063 && set <= 16070;
    }

    // 可参与变换的输入：Lv100 普通史诗，排除改造装备（智慧的产物/堕落的遗影）、融合/无套装装备、
    // 永恒大陆装备，以及 400xxxxxx 的永恒大陆专属/活动限时装备（chn_ 脚本）。
    public static bool Eligible(long item) =>
        item > 0 && item < 400000000 &&
        EquipmentMetadata.Rarity(item) == 4 && EquipmentMetadata.Level(item) == 100 &&
        KindOf(item) > 0 && IsCommon(item) && RemodelCN.Group(item) == 0 && SetOf(item) != 0 &&
        !IsEternalContinent(item);

    private static bool HasOutputStats(string path)
    {
        for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(path); depth++)
        {
            if (!PvfResources.TryRead(path, out string text)) return false;
            string explain = TagValue(text, "basic explain");
            if (explain.Length > 2 && explain[0] == '`') return true;
            string import = Backtick(TagValue(text, "import ability script"));
            if (import.Length == 0) return false;
            path = import.StartsWith("equipment/", StringComparison.OrdinalIgnoreCase)
                ? import : "equipment/" + import.TrimStart('/');
        }
        return false;
    }

    private static string TagValue(string text, string tag)
    {
        string want = "[" + tag + "]";
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Trim().Equals(want, StringComparison.OrdinalIgnoreCase)) continue;
            for (int j = i + 1; j < lines.Length; j++)
            {
                string v = lines[j].Trim();
                if (v.Length > 0) return v;
            }
        }
        return "";
    }

    private static string Backtick(string s)
    {
        int a = s.IndexOf('`');
        if (a < 0) return "";
        int b = s.IndexOf('`', a + 1);
        return b < 0 ? "" : s.Substring(a + 1, b - a - 1);
    }

    private static readonly Lazy<HashSet<uint>> OutputPool = new(BuildOutputPool, true);

    private static HashSet<uint> BuildOutputPool()
    {
        var pool = new HashSet<uint>();
        if (!PvfResources.Available || !PvfResources.TryGetList("list/equipment.lst", out var list)) return pool;
        foreach (var pair in list)
        {
            long id = pair.Key;
            if (!Eligible(id) || !HasOutputStats(pair.Value)) continue;
            pool.Add(pair.Key);
        }
        return pool;
    }

    private static readonly Lazy<Dictionary<int, uint[]>> Pools = new(Build, true);

    private static Dictionary<int, uint[]> Build()
    {
        var pools = new Dictionary<int, List<uint>>();
        foreach (uint id in OutputPool.Value.OrderBy(x => x))
        {
            int kind = KindOf(id);
            if (kind <= 0) continue;
            if (!pools.TryGetValue(kind, out var list)) pools[kind] = list = new List<uint>();
            list.Add(id);
        }
        return pools.ToDictionary(p => p.Key, p => p.Value.OrderBy(x => x).ToArray());
    }

    public static IReadOnlyList<uint> Candidates(uint input)
    {
        int kind = KindOf(input);
        return Pools.Value.TryGetValue(kind, out var list) ? list : Array.Empty<uint>();
    }

    public static int SetOf(long item) =>
        EquipmentCatalog.PartSet.TryGetValue(item, out int set) ? set : 0;

    // 随机抽一个与输入不同的同部位史诗（材质不限，但排除同一套装/同名的其它材质件，
    // 否则会出现“变换后还是破釜沉舟护腿”的观感）；没有其它套装可选时返回 0。
    public static uint Draw(uint input)
    {
        var list = Candidates(input);
        if (list.Count == 0) return 0;
        int set = SetOf(input);
        var others = list.Where(x => x != input && SetOf(x) != set).ToArray();
        if (others.Length == 0) return 0;
        return others[RandomNumberGenerator.GetInt32(others.Length)];
    }
}
