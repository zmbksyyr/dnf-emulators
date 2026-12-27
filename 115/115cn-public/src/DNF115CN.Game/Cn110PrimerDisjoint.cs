using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// CN110 c1e840/c1f120 and 12ee500. This is a replacement reward branch,
// not an extra award on top of cubes, souls, events or registration rolls.
public static class Cn110PrimerDisjoint
{
    public static bool Applies(PvfEquipmentRules.Rule rule, bool banTradableSoul) =>
        banTradableSoul && rule.MinimumLevel == 115 && rule.Type is "[primer]" or "[oath]";

    public static IReadOnlyList<(uint Item, uint Count)> Rewards(
        PvfContentRecord source, bool registration, PvfEquipmentArmory catalog)
    {
        var rule = PvfEquipmentRules.Read(source) ?? throw new InvalidDataException("Missing primer rules");
        if (rule.MinimumLevel != 115 || rule.Type is not ("[primer]" or "[oath]"))
            throw new InvalidDataException("Invalid recycled crystal source");
        // Ordinary disassemblers and oaths produce no materials in this specific branch.
        if (!registration || rule.Type == "[oath]") return Array.Empty<(uint, uint)>();
        var sections = catalog.Rules.GetProperty("transform");
        var excluded = Section(sections, "refund primer exclude items");
        foreach (var value in excluded.EnumerateArray())
        {
            if (!value.TryGetUInt32(out uint id)) throw new InvalidDataException("Invalid primer refund exclusion");
            if (id == source.Id) return Array.Empty<(uint, uint)>();
        }

        var values = Section(sections, "refund primer materials");
        string? rarity = PvfEquipmentArmory.Rarity(source);
        int at = 0;
        while (at < values.GetArrayLength())
        {
            if (values.GetArrayLength() - at < 4) throw new InvalidDataException("Truncated primer refund row");
            int level = Integer(values[at++]);
            string? rowRarity = values[at++].GetString();
            int group = Integer(values[at++]);
            int count = Integer(values[at++]);
            if (count < 0 || count > (values.GetArrayLength() - at) / 2)
                throw new InvalidDataException("Invalid primer refund material count");
            var rewards = new Dictionary<uint, uint>();
            for (int i = 0; i < count; i++)
            {
                if (!values[at++].TryGetUInt32(out uint item) || item == 0 ||
                    !values[at++].TryGetUInt32(out uint amount))
                    throw new InvalidDataException("Invalid primer refund material");
                if (amount != 0) rewards[item] = checked(rewards.GetValueOrDefault(item) + amount);
            }
            // The reference selects the first matching level/rarity row with material group one.
            if (level == rule.MinimumLevel && rowRarity == rarity && group == 1)
                return rewards.Select(p => (p.Key, p.Value)).ToArray();
        }
        throw new InvalidDataException("Missing current-PVF recycled crystal refund");
    }

    private static int Integer(JsonElement value) => value.TryGetInt32(out int result)
        ? result : throw new InvalidDataException("Invalid primer refund integer");

    private static JsonElement Section(JsonElement sections, string name)
    {
        var matches = sections.EnumerateArray().Where(s => s.GetProperty("name").GetString() == name).ToArray();
        if (matches.Length != 1 || !matches[0].TryGetProperty("values", out var values) ||
            values.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Missing or ambiguous primer refund section: " + name);
        return values;
    }
}
