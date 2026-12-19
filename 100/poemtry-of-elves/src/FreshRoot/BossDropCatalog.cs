using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

// PVF etc/independent_drop.etc [list] 形式的怪物独立掉落池（按怪物 ID 索引）。
// 对应行固定 17 个整数：类型、怪物、物品(0 表示使用 [list] 权重池)、五档难度掉率(ppm)、
// 五档数量、保留字段。之前只有直接 [item] 行进入 story-extra-drops，这里的权重池未接入，
// 导致痛苦地下室/暗黑神殿 BOSS 的 100 级传说装备等独立掉落缺失。
public static class BossDropCatalog
{
    public const int CacheSchemaVersion = 1;
    public const string CacheModule = "boss-drops";

    public sealed record DropList(int[] Rates, int[] Counts, (long Item, int Weight)[] Items, int TotalWeight);
    public sealed record Payload(Dictionary<uint, DropList[]> ByMonster);

    private sealed class RowBuf
    {
        public uint Monster;
        public int[] Rates = Array.Empty<int>();
        public int[] Counts = Array.Empty<int>();
        public List<(long Item, int Weight)>? Items;
    }

    private static readonly object Gate = new();
    private static Lazy<Payload> _data = new(Load, true);
    private static Payload? _current;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static Payload Data => _data.Value;

    public static int Warmup() => Data.ByMonster.Count;

    public static void ResetForTests()
    {
        lock (Gate) _current = null;
        _lastBuildReport = "";
        _data = new Lazy<Payload>(Load, true);
    }

    private static Payload Load()
    {
        lock (Gate)
        {
            if (_current != null) return _current;
            Payload? cached = PvfModuleCache.LoadOrBuild<Payload>(CacheModule, CacheSchemaVersion, BuildFromPvf);
            _current = cached ?? new Payload(new Dictionary<uint, DropList[]>());
            if (cached == null && string.IsNullOrEmpty(_lastBuildReport)) _lastBuildReport = "pvf unavailable";
            return _current;
        }
    }

    // 掷一次指定怪物的独立掉落。同一怪物可能存在多组独立掉落行，逐组判定。
    public static IEnumerable<(long Item, long Count)> RollIndependent(uint monster, int difficulty, Random rng)
    {
        if (monster == 0 || !Data.ByMonster.TryGetValue(monster, out var lists)) yield break;
        int tier = Math.Clamp(difficulty, 0, 4);
        foreach (var list in lists)
        {
            int rate = list.Rates[tier];
            int count = list.Counts[tier];
            if (rate <= 0 || count <= 0 || list.TotalWeight <= 0 || rng.Next(1_000_000) >= rate) continue;
            int draw = rng.Next(list.TotalWeight);
            foreach (var (item, weight) in list.Items)
            {
                if ((draw -= weight) >= 0) continue;
                yield return (item, count);
                break;
            }
        }
    }

    private static Payload? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryRead("etc/independent_drop.etc", out string raw))
        {
            _lastBuildReport = "etc/independent_drop.etc missing";
            return null;
        }

        var rows = new List<RowBuf>();
        var inList = false;
        List<(long Item, int Weight)>? list = null;
        int malformed = 0, skipped = 0, listRows = 0;
        foreach (string rawLine in raw.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (!inList && line == "[list]")
            {
                inList = true;
                list = new List<(long, int)>();
                continue;
            }
            if (inList)
            {
                if (line == "[/list]")
                {
                    inList = false;
                    if (rows.Count > 0 && rows[^1].Items == null && list != null)
                    {
                        rows[^1].Items = list.Where(x => x.Item > 0 && x.Weight > 0).ToList();
                        if (rows[^1].Items.Count > 0) listRows++;
                        else rows[^1].Items = null;
                    }
                    list = null;
                    continue;
                }
                var pairTokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (pairTokens.Length % 2 != 0) { malformed++; continue; }
                for (int i = 0; i < pairTokens.Length; i += 2)
                {
                    if (long.TryParse(pairTokens[i], out long item) && item > 0 &&
                        int.TryParse(pairTokens[i + 1], out int weight) && weight > 0)
                        list?.Add((item, weight));
                    else
                        malformed++;
                }
                continue;
            }
            if (line[0] == '[') continue;
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length % 17 != 0) { skipped++; continue; }
            for (int at = 0; at < tokens.Length; at += 17)
            {
                var g = new int[17];
                bool ok = true;
                for (int i = 0; i < 17 && ok; i++) ok = int.TryParse(tokens[at + i], out g[i]);
                if (!ok) { malformed++; continue; }
                // 只处理按怪物索引且走 [list] 的独立掉落行。
                if (g[0] != 0 || g[1] <= 0 || g[2] != 0 || g[16] != 1) { skipped++; continue; }
                rows.Add(new RowBuf
                {
                    Monster = (uint)g[1],
                    Rates = new[] { g[3], g[4], g[5], g[6], g[7] },
                    Counts = new[] { g[8], g[9], g[10], g[11], g[12] }
                });
            }
        }

        var byMonster = new Dictionary<uint, List<DropList>>();
        foreach (var row in rows)
        {
            if (row.Items == null || row.Items.Count == 0) continue;
            int total = 0;
            foreach (var (_, weight) in row.Items) total = checked(total + weight);
            if (total <= 0) continue;
            var dl = new DropList(row.Rates, row.Counts, row.Items.ToArray(), total);
            if (!byMonster.TryGetValue(row.Monster, out var listForMonster))
                byMonster[row.Monster] = listForMonster = new List<DropList>();
            listForMonster.Add(dl);
        }

        var payload = new Payload(byMonster.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));
        _lastBuildReport = $"monsters={payload.ByMonster.Count} lists={payload.ByMonster.Values.Sum(v => v.Length)} skipped={skipped} malformed={malformed}";
        return payload;
    }
}
