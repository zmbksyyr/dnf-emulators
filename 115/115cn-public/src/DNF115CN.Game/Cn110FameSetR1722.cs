using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110FameSetR1722
{
    public readonly record struct Breakdown(uint EquipmentPoints, uint EquipmentFame, uint OathPoints, uint OathFame)
    {
        public ulong Total => checked((ulong)EquipmentFame + OathFame);
    }

    public static ulong Calculate(PvfEquipmentPointCatalog? catalog, IReadOnlyList<InventoryItemRecord> items)
    {
        if (catalog is null) return 0;
        return Analyze(catalog, items).Total;
    }

    public static Breakdown Analyze(PvfEquipmentPointCatalog catalog, IReadOnlyList<InventoryItemRecord> items)
    {
        PvfEquipmentPointCatalog.Total points = catalog.Calculate(items);
        PvfEquipment115 equipment = catalog.Equipment;
        return new Breakdown(points.Equipment, StageFame(equipment, points.Equipment),
            points.Oath, OathFame(equipment, points.Oath));
    }

    public static uint OathFame(PvfEquipment115 equipment, uint points)
    {
        // The recovered CN110 branch makes the final oath interval continuous:
        // 2,590 points => 18,000 + 4,910 = 22,910.  Clamp at the PVF stage ceiling.
        if (points >= 2100)
            return Math.Min(23000u, checked(18000u + (points - 2099u) * 10u));
        return StageFame(equipment, points);
    }

    public static uint StageFame(PvfEquipment115 equipment, uint points)
    {
        if (points == 0) return 0;
        JsonElement root = equipment.Root;
        int stage = -1;
        int index = 0;
        foreach (JsonElement row in root.GetProperty("stages").EnumerateArray())
        {
            uint threshold = row.GetProperty("points").GetUInt32();
            if (points < threshold) break;
            stage = index++;
        }
        if (stage < 0) return 0;

        uint? value = null;
        string suffix = "/" + stage + ".etc";
        foreach (JsonProperty table in root.GetProperty("setTables").EnumerateObject())
        {
            if (!table.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryReadFame(table.Value.GetProperty("tokens"), out uint current)) continue;
            if (value.HasValue && value.Value != current)
                throw new InvalidDataException($"Conflicting set fame for stage {stage}: {value.Value} and {current}");
            value = current;
        }
        return value ?? throw new InvalidDataException($"Missing set fame table for stage {stage}");
    }

    private static bool TryReadFame(JsonElement tokens, out uint fame)
    {
        for (int i = 0; i + 1 < tokens.GetArrayLength(); i++)
        {
            if (tokens[i][0].GetInt32() == 3 && tokens[i][1].GetString() == "[fame value]" &&
                tokens[i + 1][0].GetInt32() == 0 && tokens[i + 1][1].TryGetUInt32(out uint value))
            {
                fame = value;
                return true;
            }
        }
        fame = 0;
        return false;
    }
}

public sealed partial class PvfEquipment115
{
    internal JsonElement Root => root;
}
