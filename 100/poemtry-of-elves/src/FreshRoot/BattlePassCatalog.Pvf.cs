using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 阿拉德战令（活动 2520 阿拉德探险记）数据直接从 Script.pvf 的
// etc/chn_battlepass.etc 解析，任务名称用 string/ui.chn.str 的 chn_battle_pass_* 文案键，
// 经 PvfModuleCache 按指纹缓存；PVF 不可用且无缓存时回退旧嵌入快照。
public static partial class BattlePassCatalog
{
    public const int CacheSchemaVersion = 1;
    public const string CacheModule = "battlepass-catalog";

    private static readonly object PayloadGate = new();
    private static Lazy<Data> _data = new(Load, true);
    private static Data? _current;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static Data Value => _data.Value;

    public static int Warmup()
    {
        var data = Load();
        return data.Missions.Length;
    }

    public static void ResetForTests()
    {
        lock (PayloadGate) _current = null;
        _lastBuildReport = "";
        _data = new Lazy<Data>(Load, true);
    }

    private static Data Load()
    {
        lock (PayloadGate)
        {
            if (_current != null) return _current;
            Data? cached = PvfModuleCache.LoadOrBuild<Data>(CacheModule, CacheSchemaVersion, BuildFromPvf);
            _current = cached ?? LoadLegacy();
            return _current;
        }
    }

    private static Data LoadLegacy()
    {
        _lastBuildReport = "legacy-embedded";
        using var input = typeof(BattlePassCatalog).Assembly.GetManifestResourceStream("FreshRoot.battlepass-catalog.json")
            ?? throw new InvalidDataException("battlepass-catalog.json resource missing");
        return JsonSerializer.Deserialize<Data>(input) ?? throw new InvalidDataException("battlepass-catalog.json is empty");
    }

    private static Data? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryRead("etc/chn_battlepass.etc", out string text))
        {
            _lastBuildReport = "etc/chn_battlepass.etc missing";
            return null;
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).ToArray();

        string? TagValue(string tag)
        {
            string open = "[" + tag + "]";
            int at = Array.IndexOf(lines, open);
            if (at < 0) return null;
            for (int i = at + 1; i < lines.Length; i++)
            {
                if (lines[i].Length == 0) continue;
                if (lines[i].StartsWith('[')) return null;
                return lines[i];
            }
            return null;
        }

        string[]? TagBlock(string tag)
        {
            string open = "[" + tag + "]", close = "[/" + tag + "]";
            int at = Array.IndexOf(lines, open);
            if (at < 0) return null;
            int end = Array.IndexOf(lines, close, at + 1);
            if (end < 0) end = lines.Length;
            return lines[(at + 1)..end];
        }

        List<string[]> TagBlocks(string tag)
        {
            string open = "[" + tag + "]", close = "[/" + tag + "]";
            var list = new List<string[]>();
            int at = 0;
            while (true)
            {
                int start = Array.IndexOf(lines, open, at);
                if (start < 0) break;
                int end = Array.IndexOf(lines, close, start + 1);
                if (end < 0) break;
                list.Add(lines[(start + 1)..end]);
                at = end + 1;
            }
            return list;
        }

        static int[] Ints(IEnumerable<string> rows) => rows
            .SelectMany(r => r.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();

        static bool TryInt(string? line, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(line)) return false;
            var first = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            return int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        if (!TryInt(TagValue("certificate index"), out int certificate)
            || !TryInt(TagValue("package index"), out int package)
            || !TryInt(TagValue("weekly mission reward limit"), out int weeklyLimit)
            || !TryInt(TagValue("golden mission exp ratio"), out int goldenRatio)
            || !TryInt(TagValue("cera consumption exp percentage"), out int ceraPercent))
        {
            _lastBuildReport = "battle pass header fields missing";
            return null;
        }

        // ui.chn.str 的 chn_battle_pass_* 文案表；同名文案取后出现者（如 siroco_challenge）。
        var nameKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (PvfResources.TryRead("string/ui.chn.str", out string ui))
        {
            foreach (var raw in ui.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (!line.StartsWith("chn_battle_pass_", StringComparison.Ordinal)) continue;
                int gt = line.IndexOf('>');
                if (gt <= 0) continue;
                string key = line[..gt];
                string value = line[(gt + 1)..].Trim();
                nameKeys[value] = key;
            }
        }

        var missions = new List<Mission>();
        foreach (var block in TagBlocks("mission"))
        {
            string? row = block.FirstOrDefault(l => l.Length > 0);
            if (row == null) continue;
            int t1 = row.IndexOf('`');
            int t2 = t1 >= 0 ? row.IndexOf('`', t1 + 1) : -1;
            if (t2 < 0) continue;
            var head = row[..t1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var tail = row[(t2 + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (head.Length < 4 || tail.Length < 1) continue;
            string missionText = row[(t1 + 1)..t2];
            string name = nameKeys.TryGetValue(missionText, out string? key) ? $"<20::{key}>" : missionText;
            missions.Add(new Mission(
                int.Parse(head[0], CultureInfo.InvariantCulture),
                int.Parse(head[1], CultureInfo.InvariantCulture),
                int.Parse(head[2], CultureInfo.InvariantCulture),
                int.Parse(head[3], CultureInfo.InvariantCulture),
                int.Parse(tail[0], CultureInfo.InvariantCulture),
                name));
        }

        var dailyNums = Ints(TagBlock("daily mission") ?? Array.Empty<string>());
        var weeklyNums = Ints(TagBlock("weekly mission") ?? Array.Empty<string>());
        int[][] GroupSix(int[] nums)
        {
            var rows = new int[nums.Length / 6][];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = nums[(i * 6)..(i * 6 + 6)];
            return rows;
        }
        var daily = GroupSix(dailyNums);
        var weekly = GroupSix(weeklyNums);
        var seasonal = Ints(TagBlock("season mission") ?? Array.Empty<string>());

        var rewards = new Dictionary<string, Reward[]>(StringComparer.Ordinal);
        foreach (var block in TagBlocks("level reward"))
        {
            var nums = Ints(block);
            if (nums.Length < 4) continue;
            int level = nums[0];
            var arr = new List<Reward>();
            for (int i = 1; i + 2 < nums.Length; i += 3)
                arr.Add(new Reward(nums[i], nums[i + 1], nums[i + 2]));
            rewards[level.ToString(CultureInfo.InvariantCulture)] = arr.ToArray();
        }

        var expNums = Ints(TagBlock("exp table") ?? Array.Empty<string>());
        var exp = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < expNums.Length; i += 2)
            exp[expNums[i].ToString(CultureInfo.InvariantCulture)] = expNums[i + 1];

        _lastBuildReport = $"missions={missions.Count} levels={rewards.Count} exp={exp.Count} daily={daily.Length} weekly={weekly.Length} seasonal={seasonal.Length}";
        if (missions.Count == 0 || rewards.Count == 0 || exp.Count == 0) return null;
        return new Data(certificate, package, weeklyLimit, goldenRatio,
            missions.ToArray(), daily, weekly, seasonal, rewards, exp, ceraPercent);
    }
}
