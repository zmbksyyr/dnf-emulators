#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Stage the payment and all durability writes against the same snapshot.
    internal static string? PlanManualRepair(CharRow row, long cost,
        IReadOnlyList<(int Key, int Maximum)> targets, ushort tool, string phase, uint dungeon)
    {
        if (targets.Count == 0 || cost < 0 || phase is not ("Town" or "Dungeon")) return null;
        var gold = GetGold(row);
        var state = JsonNode.Parse(row.StateJson)?.AsObject();
        if (state?["durability"] is not JsonObject durability) return null;
        var before = GetDurability(row);
        var seen = new HashSet<int>();
        foreach (var (key, maximum) in targets)
        {
            if (!seen.Add(key) || maximum <= 0 || !before.TryGetValue(key, out int current) || current >= maximum)
                return null;
            durability[key.ToString()] = maximum;
        }

        if (tool == ushort.MaxValue)
        {
            if (cost > gold) return null;
            if (cost > 0) state["gold"] = gold - (int)cost;
        }
        else
        {
            if (targets.Count != 1 || targets[0].Key == tool ||
                tool is not (>= 3 and <= 8 or >= 65 and <= 120) ||
                state["inventory"] is not JsonArray bag) return null;
            // Edit only this stack so unrelated slots and extra item fields survive.
            var matches = bag.OfType<JsonArray>()
                .Where(a => a.Count >= 3 && a[0] is JsonValue slot && slot.TryGetValue<int>(out var index) && index == tool).ToArray();
            if (matches.Length != 1) return null;
            var stack = matches[0];
            if (stack[1] is not JsonValue id || !id.TryGetValue<long>(out var item) ||
                stack[2] is not JsonValue qty || !qty.TryGetValue<long>(out var count)) return null;
            if (count <= 0 || item is not (10162253 or 10093456)) return null;
            if (item == 10093456 && (phase != "Dungeon" || dungeon != 4000)) return null;
            if (count == 1) bag.Remove(stack);
            else stack[2] = count - 1;
        }
        return state.ToJsonString();
    }
}
