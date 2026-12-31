using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

public sealed record RaidStageRewards((uint Item, uint Count)[] Party, (uint Item, uint Count)[] Squad)
{
    public (uint Item, uint Count)[] All => Party.Concat(Squad)
        .GroupBy(x => x.Item)
        .Select(g => (Item: g.Key, Count: (uint)g.Sum(x => x.Count)))
        .ToArray();
}

public enum RaidRewardMode
{
    Normal,
    Guide,
    Hard,
    Squad
}

// Reads the actual party_card / squad_item pools from the client PVF configs
// and expands the referenced reward boxes with their [booster info] [etc]
// rolls. All modern raids share this so a mode/phase never drifts from PVF.
public static class RaidRewardCatalog
{
    private sealed record RewardRow(RaidRewardMode Mode, int Phase, string Kind, int Selector, int Weight, uint Booster);
    private sealed record RollEntry(uint Item, int Weight, int Count);
    private sealed record BoosterGroup(int Draws, RollEntry[] Entries);
    private sealed class BoosterDef
    {
        public readonly List<BoosterGroup> Groups = new();
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<(RaidRewardMode Mode, int Phase), List<RewardRow>>> Tables =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<uint, BoosterDef> Boosters = new();
    private static string _source = "";

    private const string SiroccoPath = "etc/raid/siroco/siroco.etc";
    private const string OzmaPath = "Contents/2021/Ozma_Raid/etc/ozma.etc";
    private const string PreyPath = "etc/raid/prey/prey.etc";
    private const string FiendWarPath = "etc/raid/fiendwar_kr/fiendwar.etc";
    private const string StackableList = "list/stackable.lst";

    private static readonly Regex EtcBlock = new(@"\[etc\](.*?)\[/etc\]", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    public static (uint Item, uint Count)[] Roll(string raid, RaidRewardMode mode, int phase)
    {
        var channels = RollChannels(raid, mode, phase);
        if (channels.Party.Length == 0) return channels.Squad;
        if (channels.Squad.Length == 0) return channels.Party;
        var merged = new List<(uint Item, long Count)>();
        foreach (var (item, count) in channels.Party) merged.Add((item, count));
        foreach (var (item, count) in channels.Squad) merged.Add((item, count));
        return Merge(merged);
    }

    public static RaidStageRewards RollChannels(string raid, RaidRewardMode mode, int phase)
    {
        try
        {
            var rows = Rows(raid, mode, phase);
            if (rows.Count == 0) return new RaidStageRewards(Array.Empty<(uint, uint)>(), Array.Empty<(uint, uint)>());
            var party = new List<(uint Item, long Count)>();
            var squad = new List<(uint Item, long Count)>();
            foreach (string kind in new[] { "party_card", "squad_item" })
            {
                var candidates = rows.Where(r => r.Kind == kind).ToList();
                if (candidates.Count == 0) continue;
                var defaults = candidates.Where(r => r.Selector == -1).ToList();
                if (defaults.Count == 0) defaults = candidates;
                var picked = Pick(defaults);
                if (picked != null) Expand(picked.Booster, kind == "party_card" ? party : squad);
            }
            return new RaidStageRewards(Merge(party), Merge(squad));
        }
        catch
        {
            return new RaidStageRewards(Array.Empty<(uint, uint)>(), Array.Empty<(uint, uint)>());
        }
    }

    internal static bool PreyRewardsAvailable(bool guide)
    {
        var rows=Rows("prey", guide ? RaidRewardMode.Guide : RaidRewardMode.Normal, 2);
        return rows.Any(r=>r.Kind=="party_card") && rows.Any(r=>r.Kind=="squad_item");
    }

    private static List<RewardRow> Rows(string raid, RaidRewardMode mode, int phase)
    {
        lock (Gate)
        {
            string source = PvfResources.SourcePath ?? "";
            if (!string.Equals(_source, source, StringComparison.OrdinalIgnoreCase))
            {
                Tables.Clear();
                Boosters.Clear();
                _source = source;
            }
            if (!Tables.TryGetValue(raid, out var table))
            {
                string path = raid.ToLowerInvariant() switch
                {
                    "sirocco" => SiroccoPath,
                    "ozma" => OzmaPath,
                    "prey" => PreyPath,
                    "fiendwar" => FiendWarPath,
                    _ => ""
                };
                table = path.Length == 0 ? new() : ParseRaid(path);
                Tables[raid] = table;
            }
            return table.TryGetValue((mode, phase), out var rows) ? rows : new();
        }
    }

    private static Dictionary<(RaidRewardMode Mode, int Phase), List<RewardRow>> ParseRaid(string path)
    {
        var result = new Dictionary<(RaidRewardMode, int), List<RewardRow>>();
        // Fiend War and Prey need their reward tables even when general PVF access is disabled.
        string text;
        if (path is FiendWarPath or PreyPath)
        {
            if (!PvfResources.CareerTryRead(path, out text)) return result;
        }
        else if (!PvfResources.TryRead(path, out text)) return result;
        var lines = text.Replace("\r", "").Split('\n');
        var counts = new Dictionary<RaidRewardMode, int>();
        (RaidRewardMode Mode, int Phase)? current = null;
        bool inReward = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            RaidRewardMode? header = line switch
            {
                "[PHASE]" => RaidRewardMode.Normal,
                "[RAID PHASE OF HARDMODE]" => RaidRewardMode.Hard,
                "[SINGLE RAID PHASE]" => RaidRewardMode.Guide,
                "[SINGLE APC RAID PHASE]" => RaidRewardMode.Squad,
                _ => null
            };
            if (header != null)
            {
                bool phaseHeader = false;
                for (int j = i + 1; j < lines.Length; j++)
                {
                    string next = lines[j].Trim();
                    if (next.Length == 0) continue;
                    phaseHeader = next == "[PHASE NAME]";
                    break;
                }
                if (phaseHeader)
                {
                    counts.TryGetValue(header.Value, out int number);
                    counts[header.Value] = ++number;
                    current = (header.Value, number);
                }
                else
                {
                    current = null;
                }
                inReward = false;
                continue;
            }
            if (current == null) continue;
            if (line == "[CLEAR REWARD ITEM]")
            {
                inReward = true;
                continue;
            }
            if (line == "[/CLEAR REWARD ITEM]")
            {
                inReward = false;
                continue;
            }
            if (!inReward) continue;
            string clean = line.Replace("`", "").Trim();
            var t = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 4 || (t[0] != "party_card" && t[0] != "squad_item")) continue;
            if (!int.TryParse(t[1], out int selector) || !int.TryParse(t[2], out int weight) ||
                !uint.TryParse(t[3], out uint booster) || weight <= 0 || booster == 0) continue;
            var key = current.Value;
            if (!result.TryGetValue(key, out var rows)) result[key] = rows = new();
            rows.Add(new RewardRow(key.Mode, key.Phase, t[0], selector, weight, booster));
        }
        return result;
    }

    private static RewardRow? Pick(List<RewardRow> rows)
    {
        long total = rows.Sum(r => (long)r.Weight);
        if (total <= 0) return null;
        long roll = Random.Shared.NextInt64(total);
        foreach (var row in rows)
        {
            roll -= row.Weight;
            if (roll < 0) return row;
        }
        return rows[^1];
    }

    private static void Expand(uint booster, List<(uint Item, long Count)> output)
    {
        BoosterDef? def;
        lock (Gate)
        {
            if (!Boosters.TryGetValue(booster, out def))
            {
                def = ParseBooster(booster);
                Boosters[booster] = def;
            }
        }
        if (def.Groups.Count == 0)
        {
            output.Add((booster, 1));
            return;
        }
        foreach (var group in def.Groups)
        {
            for (int draw = 0; draw < group.Draws; draw++)
            {
                long total = group.Entries.Sum(e => (long)e.Weight);
                if (total <= 0) continue;
                long roll = Random.Shared.NextInt64(total);
                RollEntry picked = group.Entries[^1];
                foreach (var entry in group.Entries)
                {
                    roll -= entry.Weight;
                    if (roll < 0) { picked = entry; break; }
                }
                if (picked.Item != 0 && picked.Count > 0)
                    output.Add((picked.Item, picked.Count));
            }
        }
    }

    private static BoosterDef ParseBooster(uint booster)
    {
        var def = new BoosterDef();
        // Only expand booster IDs selected by an accessible raid table.
        if (!PvfResources.CareerTryGetList(StackableList, out var list) ||
            !list.TryGetValue(booster, out var path) || !PvfResources.CareerTryRead(path, out var text)) return def;
        foreach (Match block in EtcBlock.Matches(text))
        {
            var tokens = block.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 4 || !int.TryParse(tokens[0], out int draws) || draws <= 0) continue;
            var entries = new List<RollEntry>();
            for (int i = 1; i + 2 < tokens.Length; i += 3)
            {
                if (!uint.TryParse(tokens[i], out uint item) || !int.TryParse(tokens[i + 1], out int weight) ||
                    !int.TryParse(tokens[i + 2], out int count) || item == 0 || weight <= 0 || count <= 0) continue;
                entries.Add(new RollEntry(item, weight, count));
            }
            if (entries.Count > 0) def.Groups.Add(new BoosterGroup(Math.Clamp(draws, 1, 10), entries.ToArray()));
        }
        return def;
    }

    private static (uint Item, uint Count)[] Merge(List<(uint Item, long Count)> source)
    {
        var totals = new Dictionary<uint, long>();
        foreach (var (item, count) in source)
            totals[item] = (totals.TryGetValue(item, out long old) ? old : 0) + count;
        return totals
            .Where(kv => kv.Value > 0)
            .Select(kv => (kv.Key, (uint)Math.Clamp(kv.Value, 0, uint.MaxValue)))
            .ToArray();
    }
}