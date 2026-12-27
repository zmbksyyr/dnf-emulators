using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfQuestChain
{
    public QuestSkipMaterialPlan? PastStoryMaterials(CharacterRecord owner, IReadOnlyList<uint> completed,
        IReadOnlyList<QuestRecord> active, IReadOnlyList<ushort> skipped, IReadOnlyList<InventoryItemRecord> bag)
    {
        var supply = new Dictionary<uint, List<(ushort Quest, int Count)>>();
        foreach (ushort id in skipped)
        {
            if (!Supports(id) || !quests.TryGetValue(id, out var source) || RewardType(source.Sections) != "[item]" ||
                !source.Sections.TryGetProperty("[reward int data]", out var rows) ||
                rows.ValueKind != System.Text.Json.JsonValueKind.Array || rows.GetArrayLength() == 0 ||
                rows[0].ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            foreach (var item in PvfQuestRewards.FixedItemRows(rows[0], owner))
            {
                if (item.Id == 0 || item.Count == 0) continue;
                var definition = delivery?.Stackable(item.Id);
                if (definition == null || PvfStackableInventoryRules.Read(definition) is not
                    { Type: "[quest]", AccountInventory: false, AccountCommon: false }) continue;
                if (!supply.TryGetValue(item.Id, out var grants)) supply.Add(item.Id, grants = []);
                grants.Add((id, item.Count));
            }
        }
        if (supply.Count == 0) return new([], []);

        var skippedSet = skipped.ToHashSet();
        var finished = completed.ToHashSet();
        var after = completed.Concat(skipped.Select(id => (uint)id)).ToArray();
        var future = new Dictionary<uint, long>();
        var spent = new Dictionary<uint, long>();
        foreach (ushort id in SupportedQuestIds)
        {
            if (finished.Contains(id) || Objective(id) is not PvfQuestObjectives.Collect collect ||
                !collect.Items.Any(need => supply.ContainsKey(need.Item)) ||
                !MatchesCharacter(owner, quests[id].Sections) || Collides(id, after, active)) continue;
            var ancestors = new HashSet<ushort>();
            var pending = new Stack<ushort>(Parents(id));
            while (pending.TryPop(out ushort parent))
            {
                if (!ancestors.Add(parent) || !quests.ContainsKey(parent)) continue;
                foreach (ushort previous in Parents(parent)) pending.Push(previous);
            }
            var costs = skippedSet.Contains(id) ? spent : future;
            foreach (var need in collect.Items)
                if (supply.TryGetValue(need.Item, out var grants) && grants.Any(g => ancestors.Contains(g.Quest)))
                    costs[need.Item] = checked(costs.GetValueOrDefault(need.Item) + need.Count);
        }

        var carried = bag.Where(row => row.Address.Space == 0 && row.Address.Slot >= 9 && row.State.Length == 212)
            .GroupBy(row => row.Item).ToDictionary(group => group.Key,
                group => group.Sum(row => (long)BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6))));
        var missing = new List<(uint Item, uint Count)>();
        foreach (var (item, grants) in supply.OrderBy(entry => entry.Key))
        {
            long available = Math.Max(0, grants.Sum(g => (long)g.Count) - spent.GetValueOrDefault(item));
            long count = Math.Min(future.GetValueOrDefault(item), available) - carried.GetValueOrDefault(item);
            if (count > 0) missing.Add((item, checked((uint)count)));
        }
        if (missing.Count == 0) return new([], []);
        var plan = delivery!.Plan(bag, missing, allowQuestItems: true);
        return plan == null ? null : new(plan.NewItems, plan.Updates);

        IEnumerable<ushort> Parents(ushort id)
        {
            var fields = quests[id].Sections;
            foreach (int parent in Integers(fields, "[pre required quest]"))
                if (parent is > 0 and < ushort.MaxValue) yield return (ushort)parent;
            if (fields.TryGetProperty("[pre required quest answer]", out var answers))
                foreach (var row in answers.EnumerateArray())
                    if (row.GetArrayLength() == 2 && row[0].TryGetUInt16(out ushort parent)) yield return parent;
        }
    }
}
