using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
            return normal.Length == 630 && saint.Length == 882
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
        if (!PvfResources.Available) { _talismanPoolReport = "pvf unavailable"; return null; }
        string[] paths = PvfResources.FindPaths("equipment/character/common/talisman/", ".equ");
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
            if (!PvfResources.TryRead(path, out string text)) { System.Threading.Interlocked.Increment(ref failed); return; }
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

    private static readonly object TalismanPoolGate = new();
}
