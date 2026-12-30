using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// [rune random box] 礼盒统一目录：礼盒 itemId → (family, mode) 来自 stackable 脚本
// [action type] `[rune random box]` family mode；概率来自 etc/runesystem.etc [random choose info]
// （family mode 本职业权重 稀有度 权重 ...）；符文职业/阶位来自 stackable/rune 脚本。
// 三者一起经 PvfModuleCache 按 PVF 指纹缓存，供护石/符文礼盒通用开盒使用。
public static class RuneBoxCatalog
{
    public sealed record RarityWeight(int Rarity, int Weight);
    public sealed record Choice(int JobWeight, RarityWeight[] Pools);
    public sealed record Box(int Family, int Mode);
    public sealed record RuneInfo(uint Id, string Job, int Grow);
    public sealed record Data(Dictionary<long, Box> Boxes, Dictionary<string, Choice> Choices, RuneInfo[] Runes);

    private const int CacheSchema = 1;
    private static readonly object Gate = new();
    private static readonly Regex ChooseBlock = new(@"(?ms)^\[random choose info\]\s*(.*?)^\[/random choose info\]", RegexOptions.Compiled);
    private static readonly Regex ActionBox = new(@"\[action type\]\s*\r?\n\s*`\[rune random box\]`\s*(\d+)\s+(\d+)", RegexOptions.Compiled);
    private static Data? _data;
    private static string _buildReport = "";

    public static string BuildReport => _buildReport;
    public static Data? Value
    {
        get
        {
            lock (Gate)
            {
                if (_data != null) return _data;
                _data = PvfModuleCache.LoadOrBuild<Data>("rune-boxes", CacheSchema, BuildFromPvf) ?? LoadLegacy();
                if (string.IsNullOrEmpty(_buildReport) && _data != null)
                    _buildReport = $"boxes={_data.Boxes.Count} choices={_data.Choices.Count} runes={_data.Runes.Length}";
                return _data;
            }
        }
    }

    public static void ResetForTests()
    {
        lock (Gate)
        {
            _data = null;
            _buildReport = "";
        }
    }

    public static string Warmup()
    {
        var data = Value;
        if (data == null) return "boxes=0 choices=0 runes=0";
        return $"boxes={data.Boxes.Count} choices={data.Choices.Count} runes={data.Runes.Length}";
    }

    public static bool TryGetBox(long itemId, out Box box)
    {
        box = null!;
        var data = Value;
        if (data == null || !data.Boxes.TryGetValue(itemId, out var found)) return false;
        box = found;
        return true;
    }

    public static Choice? GetChoice(int family, int mode)
    {
        var data = Value;
        return data != null && data.Choices.TryGetValue(family + ":" + mode, out var choice) ? choice : null;
    }

    public static RuneInfo? RuneMeta(uint itemId)
    {
        var data = Value;
        if (data == null || data.Runes.Length == 0) return null;
        int lo = 0, hi = data.Runes.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            uint id = data.Runes[mid].Id;
            if (id == itemId) return data.Runes[mid];
            if (id < itemId) lo = mid + 1; else hi = mid - 1;
        }
        return null;
    }

    private static Data? BuildFromPvf()
    {
        if (!PvfResources.CareerAvailable) { _buildReport = "pvf unavailable"; return null; }

        var choices = new Dictionary<string, Choice>(StringComparer.Ordinal);
        if (PvfResources.CareerTryRead("etc/runesystem.etc", out string etc))
        {
            foreach (Match block in ChooseBlock.Matches(etc))
            {
                var nums = PvfParse.Ints(block.Groups[1].Value);
                if (nums.Length < 5 || (nums.Length - 3) % 2 != 0) continue;
                var pools = new List<RarityWeight>();
                for (int i = 3; i + 1 < nums.Length; i += 2)
                    pools.Add(new RarityWeight(nums[i], nums[i + 1]));
                if (pools.Count == 0) continue;
                choices[$"{nums[0]}:{nums[1]}"] = new Choice(nums[2], pools.ToArray());
            }
        }
        if (choices.Count == 0) { _buildReport = "runesystem.etc choices missing"; return null; }

        if (!PvfResources.CareerTryGetList("list/stackable.lst", out var stackables) || stackables.Count == 0)
        {
            _buildReport = "list/stackable.lst missing";
            return null;
        }
        var boxIdMap = new ConcurrentDictionary<long, Box>();
        int scanFailed = 0;
        var entries = stackables.ToArray();
        Parallel.For(0, entries.Length, i =>
        {
            var kv = entries[i];
            if (!PvfResources.CareerTryRead(kv.Value, out string text))
            {
                Interlocked.Increment(ref scanFailed);
                return;
            }
            if (text.IndexOf("[rune random box]", StringComparison.Ordinal) < 0) return;
            var m = ActionBox.Match(text);
            if (!m.Success) return;
            if (!int.TryParse(m.Groups[1].Value, out int family) || !int.TryParse(m.Groups[2].Value, out int mode)) return;
            boxIdMap[kv.Key] = new Box(family, mode);
        });

        string[] runePaths = PvfResources.CareerFindPaths("stackable/rune/", ".stk");
        var runes = new ConcurrentDictionary<uint, RuneInfo>();
        int runeFailed = 0;
        Parallel.For(0, runePaths.Length, i =>
        {
            string path = runePaths[i];
            int slash = path.LastIndexOf('/');
            string file = slash >= 0 ? path[(slash + 1)..] : path;
            if (file.StartsWith("chn_", StringComparison.OrdinalIgnoreCase)) file = file[4..];
            if (!file.EndsWith(".stk", StringComparison.OrdinalIgnoreCase)) return;
            if (!uint.TryParse(file[..^4], out uint id)) return;
            if (!PvfResources.CareerTryRead(path, out string text)) { Interlocked.Increment(ref runeFailed); return; }
            if (text.IndexOf("`[rune]`", StringComparison.Ordinal) < 0) return;
            string job = PvfParse.BracketTokens(PvfParse.Section(text, "usable job")).FirstOrDefault() ?? "";
            int grow = PvfParse.Int(text, "usable first growtype", 0);
            runes.AddOrUpdate(id, new RuneInfo(id, job, grow),
                (_, old) => string.IsNullOrEmpty(old.Job) && !string.IsNullOrEmpty(job) ? new RuneInfo(id, job, grow) : old);
        });

        var runeArray = runes.Values.OrderBy(r => r.Id).ToArray();
        var boxMap = new Dictionary<long, Box>(boxIdMap);
        _buildReport = $"boxes={boxMap.Count} choices={choices.Count} runes={runeArray.Length} scanFailed={scanFailed} runeFailed={runeFailed}";
        if (boxMap.Count == 0) return null;
        return new Data(boxMap, choices, runeArray);
    }

    private static Data? LoadLegacy()
    {
        try
        {
            using var raw = typeof(RuneBoxCatalog).Assembly.GetManifestResourceStream("FreshRoot.rune-boxes.json.gz");
            if (raw != null)
            {
                using var gz = new GZipStream(raw, CompressionMode.Decompress);
                var data = JsonSerializer.Deserialize<Data>(gz);
                if (data != null && data.Boxes.Count > 0)
                {
                    _buildReport = $"legacy-embedded boxes={data.Boxes.Count} choices={data.Choices.Count} runes={data.Runes.Length}";
                    return data;
                }
            }
        }
        catch { }
        _buildReport = "legacy-fallback";
        var boxes = new Dictionary<long, Box>
        {
            [490014161] = new(1, 3),
            [10317420] = new(2, 0),
            [10310783] = new(1, 0),
            [10310785] = new(1, 1),
            [10311013] = new(1, 0),
            [10317422] = new(0, 8),
            [10329039] = new(0, 8),
            [490026412] = new(0, 8),
            [10321127] = new(0, 8),
            [10310787] = new(0, 1),
            [10310786] = new(0, 0),
            [10311014] = new(0, 0),
            [10310784] = new(0, 0)
        };
        var choices = new Dictionary<string, Choice>(StringComparer.Ordinal)
        {
            ["1:3"] = new(10000, new[] { new RarityWeight(2, 10000) }),
            ["1:0"] = new(500, new[] { new RarityWeight(2, 9700), new RarityWeight(3, 300) }),
            ["1:1"] = new(500, new[] { new RarityWeight(2, 9700), new RarityWeight(3, 300) }),
            ["2:0"] = new(300, new[] { new RarityWeight(2, 9500), new RarityWeight(3, 500) }),
            ["0:8"] = new(3500, new[] { new RarityWeight(1, 5500), new RarityWeight(2, 3500), new RarityWeight(3, 1000) }),
            ["0:1"] = new(3500, new[] { new RarityWeight(0, 7000), new RarityWeight(1, 2500), new RarityWeight(2, 500) }),
            ["0:0"] = new(3500, new[] { new RarityWeight(0, 7000), new RarityWeight(1, 2500), new RarityWeight(2, 500) })
        };
        return new Data(boxes, choices, Array.Empty<RuneInfo>());
    }
}
