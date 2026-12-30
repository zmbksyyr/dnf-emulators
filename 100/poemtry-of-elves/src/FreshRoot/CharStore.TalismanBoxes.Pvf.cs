using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const int TalismanPoolCacheSchema = 2;
    private static BoxReward[]? _talismanPoolCache;
    private static BoxReward[]? _saintTalismanPoolCache;
    private static string _talismanPoolReport = "";

    public static string TalismanPoolBuildReport => _talismanPoolReport;

    public static void ResetTalismanPoolsForTests()
    {
        _talismanPoolCache = null;
        _saintTalismanPoolCache = null;
        _talismanPoolReport = "";
        TalismanBoxPool = new Lazy<BoxReward[]>(LoadTalismanPool, true);
        SaintTalismanBoxPool = new Lazy<BoxReward[]>(LoadSaintTalismanPool, true);
    }

    public static bool TalismanPoolsDecoded
    {
        get
        {
            var normal = LoadTalismanPool();
            var saint = LoadSaintTalismanPool();
            return normal.Count(v=>v.Id is <400400800 or >400400839)==630 && saint.Count(v=>v.Id is <400400800 or >400400839)==882
                && normal.Any(v => v.Id == 100400307 && v.Rarity == 2 && v.Jobs.Contains("swordman") && v.Grows.Contains(1) && v.Level == 95)
                && normal.Any(v => v.Rarity == 3 && v.Level == 95)
                && !normal.Any(v => v.Id == 100400000)
                && saint.Any(v => v.Id == 100400617 && v.Rarity == 2 && v.Jobs.Contains("swordman") && v.Level == 100)
                && saint.Any(v => v.Id == 100400617 && v.Level == 100) && saint.Any(v => v.Rarity == 3 && v.Level == 100);
        }
    }

    public static string WarmupTalismanPools()
    {
        var normal = LoadTalismanPool();
        var saint = LoadSaintTalismanPool();
        return $"talisman={normal.Length} saint={saint.Length}";
    }

    private static BoxReward[] LoadTalismanPool() => LoadTalismanPool(95, "talisman-box-pool", ref _talismanPoolCache);
    private static BoxReward[] LoadSaintTalismanPool() => LoadTalismanPool(100, "saint-talisman-box-pool", ref _saintTalismanPoolCache);

    private static BoxReward[] LoadTalismanPool(int level, string module, ref BoxReward[]? cache)
    {
        lock (TalismanPoolGate)
        {
            if (cache != null) return cache;
            BoxReward[]? cached = PvfModuleCache.LoadOrBuild<BoxReward[]>(module, TalismanPoolCacheSchema,
                () => BuildTalismanPool(level, module));
            cache = cached ?? LoadTalismanPoolLegacy(module);
            return cache;
        }
    }

    private static BoxReward[] LoadTalismanPoolLegacy(string module)
    {
        _talismanPoolReport = "legacy-embedded";
        using var input = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot." + module + ".json")
            ?? throw new InvalidDataException(module + ".json missing");
        return (JsonSerializer.Deserialize<BoxReward[]>(input) ?? Array.Empty<BoxReward>())
            .Where(v => v.Id != 100400000).ToArray();
    }

    // 测试/诊断：查询护石池条目的等级、品质（2=稀有/圣痕，3=神器/光芒圣痕）、职业与阶位限制。
    public static (int Level, int Rarity, string[] Jobs, int[] Grows)? FindTalisman(uint itemId)
    {
        foreach (var pool in new[] { LoadTalismanPool(), LoadSaintTalismanPool() })
            foreach (var item in pool)
                if (item.Id == itemId) return (item.Level, item.Rarity, item.Jobs, item.Grows);
        return null;
    }

    private static BoxReward[]? BuildTalismanPool(int level, string module)
    {
        if (!PvfResources.CareerAvailable) { _talismanPoolReport = "pvf unavailable"; return null; }
        string[] paths = PvfResources.CareerFindPaths("equipment/character/common/talisman/", ".equ");
        if (paths.Length == 0)
        {
            _talismanPoolReport = "talisman paths missing";
            return null;
        }
        var found = new ConcurrentDictionary<uint, BoxReward>();
        int failed = 0;
        Parallel.For(0, paths.Length, i =>
        {
            string path = paths[i];
            int slash = path.LastIndexOf('/');
            string file = (slash >= 0 ? path[(slash + 1)..] : path);
            if (file.StartsWith("chn_", StringComparison.OrdinalIgnoreCase)) file = file[4..];
            if (!file.EndsWith(".equ", StringComparison.OrdinalIgnoreCase)) return;
            if (!uint.TryParse(file[..^4], out uint id)) return;
            if (!PvfResources.CareerTryRead(path, out string text)) { System.Threading.Interlocked.Increment(ref failed); return; }
            int eq = text.IndexOf("[equipment type]", StringComparison.OrdinalIgnoreCase);
            if (eq < 0) return;
            int lineEnd = text.IndexOf('\n', eq);
            if (lineEnd < 0) return;
            string line = text.Substring(lineEnd + 1);
            int nl = line.IndexOf('\n');
            if (nl >= 0) line = line.Substring(0, nl);
            if (!line.Contains("`[talisman]`", StringComparison.Ordinal)) return;
            if (PvfParse.Int(text, "minimum level", 0) != level) return;
            int rarity = PvfParse.Int(text, "rarity", 0);
            if (rarity is not (2 or 3)) return;
            string[] jobs = PvfParse.BracketTokens(PvfParse.Section(text, "usable job"));
            if (jobs.Length == 0) return;
            int[] grows = PvfParse.Ints(PvfParse.Section(text, "useable growtype"));
            found[id] = new BoxReward(id, jobs, grows, level) { Rarity = rarity };
        });
        var result = found.Values.OrderBy(v => v.Id).ToArray();
        _talismanPoolReport = $"{module}: level={level} items={result.Length} failed={failed}";
        return result.Length > 0 ? result : null;
    }

    public sealed record CompoundRecipe(int Group, int Mode, int Rarity, int Count, int Gold, int UpgradeChance, int OwnClassChance);
    private static readonly Regex CompoundInfoBlock = new(@"(?ms)^\[compound info\]\s*(.*?)^\[/compound info\]", RegexOptions.Compiled);
    private static readonly Lazy<Dictionary<(int Group, int Mode, int Rarity), CompoundRecipe>> CompoundRecipeTable = new(LoadCompoundRecipes, true);

    private static CompoundRecipe? GetCompoundRecipe(int group, int mode, int rarity) =>
        CompoundRecipeTable.Value.TryGetValue((group, mode, rarity), out var recipe) ? recipe : null;

    private static Dictionary<(int Group, int Mode, int Rarity), CompoundRecipe> LoadCompoundRecipes()
    {
        var result = new Dictionary<(int Group, int Mode, int Rarity), CompoundRecipe>();
        if (PvfResources.CareerAvailable && PvfResources.CareerTryRead("etc/runesystem.etc", out string etc))
        {
            foreach (Match block in CompoundInfoBlock.Matches(etc))
            {
                int[] nums = PvfParse.Ints(block.Groups[1].Value);
                if (nums.Length < 7) continue;
                int group = nums[0], mode = nums[1];
                for (int i = 2; i + 4 < nums.Length; i += 5)
                {
                    int rarity = nums[i], count = nums[i + 1], gold = nums[i + 2], upgrade = nums[i + 3], own = nums[i + 4];
                    if (count != 3 || upgrade is < 0 or > 10000 || own is < 0 or > 10000) continue;
                    result[(group, mode, rarity)] = new CompoundRecipe(group, mode, rarity, count, gold, upgrade, own);
                }
            }
        }
        if (result.Count == 0)
        {
            void Add(int g, int m, int r, int gold, int up, int own) =>
                result[(g, m, r)] = new CompoundRecipe(g, m, r, 3, gold, up, own);
            Add(0, 0, 0, 4500, 7500, 3000); Add(0, 0, 1, 9000, 5000, 3000);
            Add(0, 0, 2, 18000, 3300, 3000); Add(0, 0, 3, 24000, 0, 3000);
            Add(0, 1, 0, 9000, 6000, 10000); Add(0, 1, 1, 18000, 4000, 10000);
            Add(0, 1, 2, 24000, 2640, 10000); Add(0, 1, 3, 32000, 0, 10000);
            foreach (int g in new[] { 1, 2 })
            {
                Add(g, 0, 2, 28500, 2500, 3000); Add(g, 0, 3, 48000, 0, 3000);
                Add(g, 1, 2, 38000, 2000, 10000); Add(g, 1, 3, 64000, 0, 10000);
            }
        }
        return result;
    }

    private static readonly object TalismanPoolGate = new();
}
