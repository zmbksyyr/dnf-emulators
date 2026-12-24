using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static class EpicQuests
{
    public sealed record HuntTarget(int Dungeon, int Monster, int Count);
    public sealed record HuntDef(uint Quest, HuntTarget[] Targets);
    public sealed record QuestClearDef(uint Quest, int SubType, uint[] Required);
    public sealed record SubMapClearDef(uint Parent, uint SubQuest, uint MapId);
    private sealed record Meta(
        Dictionary<string, int[]> Ranges,
        uint[] NpcRanges,
        HuntDef[] Hunts,
        QuestClearDef[] QuestClears,
        uint[] SimpleTriggers,
        SubMapClearDef[]? SubMapClears = null);

    private static readonly Lazy<Meta> Data = new(() =>
    {
        var asm = typeof(EpicQuests).Assembly;
        using var input = PvfAssetCache.Open("FreshRoot.epic-quests-meta.json");
        return JsonSerializer.Deserialize<Meta>(input)!;
    });

    private static readonly Lazy<Dictionary<uint, int[]>> RangeMap = new(() =>
        Data.Value.Ranges.ToDictionary(kv => uint.Parse(kv.Key), kv => kv.Value));
    private static readonly Lazy<HashSet<uint>> NpcRangeSet = new(() => Data.Value.NpcRanges.ToHashSet());
    private static readonly Lazy<Dictionary<uint, HuntDef>> HuntMap = new(() => {
        var hunts = Data.Value.Hunts.ToDictionary(h => h.Quest);
        foreach (var (id,r) in QuestSeries.Catalog)
            if (r.Targets.Length > 0 && !SirocoQuestChain.Handles(id))
                hunts.TryAdd(id,new HuntDef(id,r.Targets.Select(t => new HuntTarget(t[0],t[1],t[2])).ToArray()));
        return hunts;
    });
    private static readonly Lazy<Dictionary<uint, QuestClearDef>> QuestClearMap = new(() => Data.Value.QuestClears.ToDictionary(q => q.Quest));
    private static readonly Lazy<HashSet<uint>> SimpleSet = new(() => Data.Value.SimpleTriggers.ToHashSet());
    private static readonly Lazy<SubMapClearDef[]> SubMapClearList = new(() => Data.Value.SubMapClears ?? Array.Empty<SubMapClearDef>());

    public static uint[] RequiredSubs(uint parentQuest) =>
        QuestClearMap.Value.TryGetValue(parentQuest, out var def) ? def.Required : Array.Empty<uint>();

    private static readonly Lazy<Dictionary<uint, uint>> SubToParentMap = new(() =>
    {
        var map = new Dictionary<uint, uint>();
        foreach (var qc in Data.Value.QuestClears)
            foreach (uint sub in qc.Required)
                map[sub] = qc.Quest;
        return map;
    });

    public static uint ParentOf(uint id) => SubToParentMap.Value.GetValueOrDefault(id);

    public static bool IsSubOfCompletedParent(uint questId, HashSet<uint> completed) =>
        SubToParentMap.Value.TryGetValue(questId, out uint parent) && completed.Contains(parent);

    public static List<(uint Parent, uint SubQuest, uint[] Siblings)> FindSubMapClears(uint mapId, uint chainQuest, uint chainBoss, IEnumerable<uint> accepted, uint dungeonId = 0)
    {
        var result = new List<(uint, uint, uint[])>();
        var acceptedSet = accepted as HashSet<uint> ?? accepted.ToHashSet();
        var seenParents = new HashSet<uint>();
        foreach (var d in SubMapClearList.Value)
        {
            if (!acceptedSet.Contains(d.Parent) || !seenParents.Add(d.Parent)) continue;
            // Compatibility for runs started on the old normal boss
            // room 95047 instead of story room 70347. Only credit its active child.
            bool chessClear = dungeonId == 160 && mapId == 95047 && (chainQuest == 0 || chainQuest == 3469)
                && d.Parent == 3469 && d.SubQuest == 3476 && d.MapId == 70347 && acceptedSet.Contains(3476);
            if (chessClear || d.MapId == mapId || ((chainQuest == d.Parent || chainQuest == d.SubQuest && acceptedSet.Contains(d.SubQuest)) && chainBoss != 0 && chainBoss == mapId))
                result.Add((d.Parent, d.SubQuest, RequiredSubs(d.Parent)));
            else
                seenParents.Remove(d.Parent);
        }
        return result;
    }

    public static bool IsMapChild(uint id) => SubMapClearList.Value.Any(d=>d.SubQuest==id);

    public static int[]? Range(uint quest) => RangeMap.Value.GetValueOrDefault(quest);
    public static bool IsNpcRange(uint quest) => NpcRangeSet.Value.Contains(quest);
    // Meia dialogue must set the same NPC flag that FinishQuestNpc checks.
    public static bool IsSimpleTrigger(uint quest) => SimpleSet.Value.Contains(quest) && !NpcQuests.Handles(quest);
    public static bool IsHunt(uint quest) => HuntMap.Value.ContainsKey(quest);
    public static HuntDef? GetHunt(uint quest) => HuntMap.Value.GetValueOrDefault(quest);
    public static bool IsQuestClear(uint quest) => QuestClearMap.Value.ContainsKey(quest);

    public static bool QuestClearReady(CharRow? row, uint quest)
    {
        if (row == null || !QuestClearMap.Value.TryGetValue(quest, out var def) || def.Required.Length == 0) return false;
        var completed = QuestCatalog.EffectiveCompleted(row).ToHashSet();
        // Midnight Operation is sequential: speak with NPC 57 (3564),
        // then clear Night Raid (3565). The dialogue alone must not
        // expose the final turn-in or remove the dungeon route.
        if (quest == 8736) return def.Required.All(q => completed.Contains(q) || HuntRemaining(row,q)==0);
        if (quest == 3540) return def.Required.All(completed.Contains);
        return def.SubType == 2
            ? def.Required.Any(completed.Contains)
            : def.Required.All(completed.Contains);
    }

    public static int[] GetHuntCounts(CharRow? row, uint quest)
    {
        if (row == null || !HuntMap.Value.TryGetValue(quest, out var def)) return Array.Empty<int>();
        var counts = new int[def.Targets.Length];
        if(quest==5154 && CharStore.GhostHuntReady(row)){counts[0]=1;return counts;}
        try
        {
            var arr = JsonNode.Parse(row.StateJson)?["epic_hunt_counts"]?[quest.ToString()] as JsonArray;
            if (arr != null)
            {
                for (int i = 0; i < counts.Length && i < arr.Count; i++)
                    counts[i] = arr[i]?.GetValue<int>() ?? 0;
            }
        }
        catch { }
        return counts;
    }

    // C31/C33 and N561 carry up to three independent 9-bit remaining counts.
    // Keep HuntRemaining as the scalar used by server-side completion checks.
    public static uint HuntProgressBits(CharRow? row, uint quest)
    {
        if (!HuntMap.Value.TryGetValue(quest, out var def)) return 1u;
        if (def.Targets.Length is < 1 or > 3)
            throw new System.IO.InvalidDataException($"Invalid hunt target count for {quest}");
        var counts = GetHuntCounts(row, quest);
        uint bits = 0;
        for (int i = 0; i < def.Targets.Length; i++)
        {
            int required = def.Targets[i].Count;
            if (required is < 0 or > 511)
                throw new System.IO.InvalidDataException($"Invalid hunt requirement for {quest}");
            int killed = i < counts.Length ? Math.Clamp(counts[i], 0, required) : 0;
            bits |= (uint)(required - killed) << (9 * i);
        }
        return bits;
    }

    public static uint HuntRemaining(CharRow? row, uint quest)
    {
        if (row == null || !HuntMap.Value.TryGetValue(quest, out var def)) return 1u;
        var counts = GetHuntCounts(row, quest);
        long rem = 0;
        for (int i = 0; i < def.Targets.Length; i++)
            rem += Math.Max(0, def.Targets[i].Count - counts[i]);
        return (uint)Math.Min(uint.MaxValue, rem);
    }
}

public sealed partial class CharStore
{
    public (CharRow? Row, bool Changed) RecordEpicHuntKill(CharRow? expected, uint dungeonId, uint monsterCode, uint objectQuest = 0, int difficulty = 0, int kind = 0, string fact = "kill", bool solo = false)
    {
        if (expected == null) return (null, false);
        var accepted = GetAcceptedQuests(expected);
        if (accepted.Contains(8736u) && fact is "raid" or "trial")
            accepted = accepted.Union(EpicQuests.RequiredSubs(8736)).ToList();
        var completed = GetCompletedQuests(expected).ToHashSet();
        JsonObject? root = null;
        JsonObject? huntsObj = null;
        bool changed = false;

        foreach (uint qid in accepted)
        {
            if (completed.Contains(qid)) continue;
            // PVF hunt type 3 uses the object code, not the combat actor namespace.
            if (objectQuest != 0 ? qid != objectQuest : StoryQuestObjects.Handles(qid)) continue;
            var def = EpicQuests.GetHunt(qid);
            if (def == null || !QuestCatalog.CharacterEligible(expected, qid)) continue;

            var rule = QuestSeries.Catalog.GetValueOrDefault(qid);
            bool series = rule?.Targets.Length > 0;
            if (series ? rule.Mode != fact && !(rule.Mode=="repeat" && fact=="clear") : fact!="kill") continue;
            if (fact=="raid" && qid is 8743 or 8744 && !solo) continue;
            int[] counts = EpicQuests.GetHuntCounts(expected, qid);
            bool questChanged = false;
            for (int i = 0; i < def.Targets.Length; i++)
            {
                var t = def.Targets[i];
                if (counts[i] >= t.Count) continue;
                bool dgnMatch = t.Dungeon < 0 || (uint)t.Dungeon == dungeonId;
                // Q3472 uses story Jamal (70176), while normal Decay Area room 95015 spawns 59054.
                bool monMatch = t.Monster < 0 || (uint)t.Monster == monsterCode ||
                    (qid == 3472 && dungeonId == 158 && t.Monster == 70176 && monsterCode == 59054);
                if (series ? QuestSeries.Match(rule,i,dungeonId,monsterCode,difficulty,kind) : dgnMatch && monMatch)
                {
                    counts[i]++;
                    questChanged = true;
                }
            }
            if (questChanged)
            {
                root ??= JsonNode.Parse(expected.StateJson)!.AsObject();
                huntsObj ??= root["epic_hunt_counts"] as JsonObject ?? new JsonObject();
                huntsObj[qid.ToString()] = new JsonArray(counts.Select(c => (JsonNode)c).ToArray());
                root["epic_hunt_counts"] = huntsObj;
                changed = true;
            }
        }

        if (!changed || root == null) return (expected, false);
        return (CommitCharacterState(expected, root.ToJsonString()), true);
    }

    public CharRow? ResetEpicHunt(CharRow? expected, uint quest)
    {
        if (expected == null) return null;
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        if ((root["epic_hunt_counts"] as JsonObject)?.Remove(quest.ToString()) != true) return expected;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    public CharRow? FinishEpicHunt(CharRow? expected, uint quest)
    {
        if (expected == null || !EpicQuests.IsHunt(quest) || EpicQuests.HuntRemaining(expected, quest) != 0) return null;
        if (!GetAcceptedQuests(expected).Contains(quest) || GetCompletedQuests(expected).Contains(quest)) return null;
        var state = WithCompletedQuests(
            WithAcceptedQuests(expected.StateJson, GetAcceptedQuests(expected).Where(q => q != quest).ToList()),
            GetCompletedQuests(expected).Append(quest).Distinct().ToList());
        var root = JsonNode.Parse(state)!.AsObject();
        (root["epic_hunt_counts"] as JsonObject)?.Remove(quest.ToString());
        return CommitCharacterState(expected, root.ToJsonString());
    }
}
