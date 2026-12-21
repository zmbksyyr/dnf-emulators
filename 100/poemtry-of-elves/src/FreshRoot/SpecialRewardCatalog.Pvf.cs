using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

public static partial class SpecialRewardCatalog
{
    // 已有独立实现/独立计数器的玩法不进入通用特殊奖励，避免与 Oculus/Exile/BlackCrow 重复发奖或双计次。
    private static readonly HashSet<uint> HandledElsewhere = new()
    {
        100000007u, 100000213u, 100002669u, 400000389u,
        100000381u, 100000386u, 100002668u,
        100000521u, 100000522u, 100000523u, 100000524u, 100000525u, 100000526u, 100000527u, 100002663u,
        100000417u, 100000423u,
    };

    private static readonly uint[] FatigueCandidates =
    {
        5349u, 291100320u, 291100322u,
        100000003u,
        100000214u, 100000215u, 100000212u, 100000199u, 100000209u, 100000210u, 100000211u,
    };

    private static readonly Regex BlockRegex = new(@"(?ms)^\[(dungeon(?: account)?)\]\s*\r?\n(.*?)^\[/\1\]", RegexOptions.Compiled);
    private static readonly Regex BoosterInfoRegex = new(@"(?ms)^\[booster info\]\s*(.*?)^\[/booster info\]", RegexOptions.Compiled);
    private static readonly Regex InnerBlockRegex = new(@"(?ms)^\[([^/\]\r\n]+)\]\s*(.*?)^\[/\1\]", RegexOptions.Compiled);

    private static Payload? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryRead("etc/dungeonspecialreward.etc", out string raw))
        {
            _lastBuildReport = "etc/dungeonspecialreward.etc missing";
            return null;
        }

        var aliases = new Dictionary<uint, uint>();
        foreach (Match section in Regex.Matches(raw, @"(?ms)^\[dungeon special reward count share\]\s*(.*?)^\[/dungeon special reward count share\]"))
        {
            var t = section.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < t.Length; i += 2)
                if (uint.TryParse(t[i], NumberStyles.None, CultureInfo.InvariantCulture, out uint alias) &&
                    uint.TryParse(t[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out uint primary))
                    aliases[alias] = primary;
        }

        string addSection = PvfParse.Section(raw, "dungeon special reward add");
        var parsedBlocks = new List<(Block Block, Dictionary<int, RewardRow[]> Rows)>();
        var boosterIds = new HashSet<uint>();
        int skippedBlocks = 0, malformedRows = 0;
        foreach (Match match in BlockRegex.Matches(addSection))
        {
            bool accountShared = match.Groups[1].Value == "dungeon account";
            var tokens = match.Groups[2].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4 || !uint.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
            {
                skippedBlocks++;
                continue;
            }
            if (HandledElsewhere.Contains(id)) continue;
            if (!int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int linkCount) ||
                linkCount < 0 || tokens.Length < 4 + linkCount ||
                !int.TryParse(tokens[2 + linkCount], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cap) ||
                !int.TryParse(tokens[3 + linkCount], NumberStyles.Integer, CultureInfo.InvariantCulture, out int reset))
            {
                skippedBlocks++;
                continue;
            }
            cap = Math.Max(0, cap);
            bool weekly = reset == 1;
            var links = new uint[linkCount];
            bool headerOk = true;
            for (int i = 0; i < linkCount; i++)
                if (!uint.TryParse(tokens[2 + i], NumberStyles.None, CultureInfo.InvariantCulture, out links[i])) { headerOk = false; break; }
            if (!headerOk) { skippedBlocks++; continue; }

            var rows = new Dictionary<int, List<RewardRow>>();
            int at = 4 + linkCount;
            bool rowOk = true;
            while (at < tokens.Length)
            {
                if (at + 2 > tokens.Length) { rowOk = false; break; }
                if (!long.TryParse(tokens[at], NumberStyles.Integer, CultureInfo.InvariantCulture, out long item) || item <= 0 ||
                    !int.TryParse(tokens[at + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kind))
                { rowOk = false; break; }
                int width = kind == 1 ? 7 : 6;
                if (at + width > tokens.Length) { rowOk = false; break; }
                if (!int.TryParse(tokens[at + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int difficulty) ||
                    !int.TryParse(tokens[at + 3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int weight) ||
                    !int.TryParse(tokens[at + 4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int flag) ||
                    !int.TryParse(tokens[at + 5], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                { rowOk = false; break; }
                if (kind == 0 && weight > 0 && count > 0)
                {
                    if (!rows.TryGetValue(difficulty, out var list)) rows[difficulty] = list = new List<RewardRow>();
                    list.Add(new RewardRow(item, kind, difficulty, weight, flag, count));
                    boosterIds.Add((uint)item);
                }
                at += width;
            }
            if (!rowOk || rows.Count == 0) { malformedRows++; continue; }
            var block = new Block(id, aliases.TryGetValue(id, out uint countPrimary) ? countPrimary : id,
                weekly, accountShared, cap, links, new Dictionary<int, RewardRow[]>());
            parsedBlocks.Add((block, rows.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray())));
        }

        // 链接副本（如暗黑神殿 179->180/181）共享同一组奖励规则和次数。
        foreach (var pair in parsedBlocks)
            foreach (uint link in pair.Block.Links)
                aliases.TryAdd(link, pair.Block.CountId);

        var blocks = new Dictionary<uint, Block>();
        foreach (var pair in parsedBlocks)
        {
            uint countId = pair.Block.CountId;
            if (!parsedBlocks.Any(x => x.Block.Id == countId)) countId = pair.Block.Id;
            blocks[pair.Block.Id] = pair.Block with { CountId = countId, Rows = pair.Rows };
        }
        foreach (var kv in aliases.ToArray())
            if (!blocks.ContainsKey(kv.Key) && !blocks.ContainsKey(kv.Value)) aliases.Remove(kv.Key);

        // 解析 booster 脚本（[booster]/[smart drop] 的 [booster info]）。
        var boosters = new Dictionary<uint, BoosterDef>();
        if (PvfResources.TryGetList("list/stackable.lst", out _))
        {
            foreach (uint boosterId in boosterIds)
            {
                if (!PvfResources.TryReadByListId("list/stackable.lst", boosterId, out _, out string script)) continue;
                string stackType = PvfParse.Token(script, "stackable type") ?? "";
                bool smart = stackType.StartsWith("[smart drop]", StringComparison.OrdinalIgnoreCase);
                if (!smart && !stackType.StartsWith("[booster]", StringComparison.OrdinalIgnoreCase)) continue;
                string smartType = PvfParse.Token(script, "smart drop dungeon type") ?? "";
                var pools = new List<BoosterPool>();
                var info = BoosterInfoRegex.Match(script);
                if (info.Success)
                {
                    foreach (Match blockMatch in InnerBlockRegex.Matches(info.Groups[1].Value))
                    {
                        string kind = blockMatch.Groups[1].Value.Trim();
                        if (kind is not ("etc" or "equipment" or "stackable" or "emblem" or "booster"))
                            continue;
                        var n = PvfParse.Ints(blockMatch.Groups[2].Value);
                        if (n.Length < 4) continue;
                        int draws = Math.Clamp(n[0], 1, 64);
                        var picks = new List<BoosterPick>();
                        for (int i = 1; i + 2 < n.Length; i += 3)
                        {
                            if (n[i] <= 0 || n[i + 1] <= 0 || n[i + 2] <= 0) continue;
                            picks.Add(new BoosterPick(n[i], n[i + 1], n[i + 2]));
                        }
                        if (picks.Count > 0) pools.Add(new BoosterPool(draws, picks.ToArray()));
                    }
                }
                boosters[boosterId] = new BoosterDef(smart, smartType, pools.ToArray());
            }
        }

        // 智能掉落表与装备可用职业。
        var smartTables = new Dictionary<string, SmartTable>(StringComparer.OrdinalIgnoreCase);
        var smartItemIds = new HashSet<uint>();
        if (PvfResources.TryRead("etc/smartdroptable.etc", out string smartRaw))
        {
            foreach (Match m in Regex.Matches(smartRaw, @"(?ms)^\[table\]\s*(.*?)^\[/table\]"))
            {
                string body = m.Groups[1].Value;
                string[] types = PvfParse.Tokens(PvfParse.Section(body, "dungeon type"));
                int creation = PvfParse.Int(body, "creation rate", 0);
                uint[] smartItems = PvfParse.Ints(PvfParse.Section(body, "smart drop item")).Where(v => v > 0).Select(v => (uint)v).ToArray();
                uint[] dropItems = PvfParse.Ints(PvfParse.Section(body, "drop item")).Where(v => v > 0).Select(v => (uint)v).ToArray();
                foreach (uint item in smartItems.Concat(dropItems)) smartItemIds.Add(item);
                if (types.Length == 0 || smartItems.Length == 0) continue;
                foreach (string type in types)
                {
                    if (string.IsNullOrWhiteSpace(type)) continue;
                    smartTables[type.Trim()] = new SmartTable(creation, smartItems, dropItems);
                }
            }
        }
        var smartJobs = new Dictionary<uint, string[]>();
        if (smartItemIds.Count > 0 && PvfResources.TryGetList("list/equipment.lst", out _))
        {
            foreach (uint item in smartItemIds)
            {
                if (!PvfResources.TryReadByListId("list/equipment.lst", item, out _, out string equip)) continue;
                string[] jobs = PvfParse.BracketTokens(PvfParse.Section(equip, "usable job"));
                if (jobs.Length > 0) smartJobs[item] = jobs;
            }
        }

        // [use fatigue only start dungeon]：特殊副本固定入场疲劳。
        var fatigue = new Dictionary<uint, int>();
        var fatigueIds = new HashSet<uint>(FatigueCandidates);
        foreach (uint b in blocks.Keys) fatigueIds.Add(b);
        foreach (uint a in aliases.Keys) fatigueIds.Add(a);
        foreach (var block in blocks.Values)
        {
            fatigueIds.Add(block.CountId);
            foreach (uint l in block.Links) fatigueIds.Add(l);
        }
        foreach (uint id in fatigueIds)
        {
            if (!PvfResources.TryReadByListId("list/dungeon.lst", id, out _, out string dgn)) continue;
            int cost = PvfParse.Int(dgn, "use fatigue only start dungeon", 0);
            if (cost > 0) fatigue[id] = Math.Min(cost, 256);
        }

        _lastBuildReport = $"blocks={blocks.Count} boosters={boosters.Count} smart={smartTables.Count} fatigue={fatigue.Count} skipped={skippedBlocks} malformed={malformedRows}";
        return new Payload(blocks, boosters, smartTables, smartJobs, fatigue, aliases);
    }
}
