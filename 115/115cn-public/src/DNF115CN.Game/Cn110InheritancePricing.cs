using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

// Native 12f1800 / 12f2c60 / 12f2db0: C1722 uses equip carving, not equip inherit.
internal static class Cn110InheritancePricing
{
    public static JsonElement[] BatchSection(JsonElement source)
    {
        var tokens = source.GetProperty("scripts").GetProperty(PvfEquipmentInheritance.Script)
            .GetProperty("tokens").EnumerateArray().ToArray();
        int start = Array.FindIndex(tokens, t => Label(t) == "[equip carving]");
        if (start < 0) throw new InvalidDataException("Missing batch inheritance carving section");
        int end = Array.FindIndex(tokens, start + 1, t => Label(t) == "[/equip carving]");
        if (end <= start) throw new InvalidDataException("Missing batch inheritance carving section end");
        return tokens[(start + 1)..end];
    }

    // Sum each selected pair's explicit payment option before the existing atomic commit.
    public static Dictionary<uint, uint> BatchCosts(PvfEquipmentInheritance catalog, IEnumerable<uint> choices)
    {
        var costs = new Dictionary<uint, uint>();
        foreach (uint item in choices)
            costs[item] = checked(costs.GetValueOrDefault(item) + catalog.Price(item));
        return costs;
    }

    private static string? Label(JsonElement token) =>
        token.ValueKind == JsonValueKind.Array && token.GetArrayLength() >= 2 &&
        token[0].TryGetInt32(out int type) && type == 3 && token[1].ValueKind == JsonValueKind.String
            ? token[1].GetString() : null;
}
