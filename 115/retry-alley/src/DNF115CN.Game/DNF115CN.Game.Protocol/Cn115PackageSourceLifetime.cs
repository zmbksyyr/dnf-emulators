using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115PackageSourceLifetime
{
    // [SERVER_POLICY] A positive numeric cera-package usable period is a number
    // of days from first inventory delivery. Persist the original deadline and
    // preserve it through storage, reconnects and rejected uses.
    public static int? Read(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty("[usable period]", out var groups)) return null;
        // [SERVER_POLICY] The level-115 milestone box has a numeric 30-day period.
        // Reuse the delivery/migration clock and the stored CN212 deadline, never login time.
        if (item.Id == 10419666)
        {
            if (item.Path != "stackable/10419001/10419666.stk" ||
                !string.Equals(item.Sha256,"f854ba74a794bb5e0985082c9c38e6e9ce11ce8a06d470b95c189ec472ea6caf",System.StringComparison.OrdinalIgnoreCase) ||
                PvfStackableInventoryRules.Read(item).Type != "[booster]" || groups.ValueKind!=JsonValueKind.Array ||
                groups.GetArrayLength()!=1 || groups[0].ValueKind!=JsonValueKind.Array || groups[0].GetArrayLength()!=1 ||
                !groups[0][0].TryGetInt32(out var term) || term!=30)
                throw new InvalidDataException("Invalid milestone box lifetime");
            return term;
        }
        if (item.Id == Cn115EventJewelry.Box)
        {
            Cn115EventJewelry.SelectionType(item);
            return Cn115EventJewelry.BoxDays;
        }
        string type = PvfConsumableRules.Read(item, false).Type;
        if (type is not ("[usable cera package]" or "[cera package]")) return null;
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != 1)
            throw new InvalidDataException("Invalid cera-package source lifetime shape");
        JsonElement value = groups[0][0];
        if (value.ValueKind == JsonValueKind.String) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int days) || days <= 0)
            throw new InvalidDataException("Invalid cera-package source lifetime days");
        return days;
    }
}

// [SERVER_POLICY] Only the 56.2.17.0 level-70 rental set has this exact double declaration.
// The final selector, not the earlier plain booster, is backed by a single three-item table.
internal static class Cn115EventJewelry
{
    internal const uint Box = 490013849;
    internal const int BoxDays = 7;
    internal const string DisjointFlag = "[set disjoint instance type]";
    internal static bool IsRental(uint item) => item is 400310137 or 400300136 or 400320141;

    private static readonly JsonElement Shape = JsonSerializer.Deserialize<JsonElement>("""
        {
          "[stackable type]": [["[booster]",0],["[booster selection]",0]],
          "[attach type]": [["[account]"]], "[stack limit]": [[1]], "[minimum level]": [[1]],
          "[usable period]": [[7]], "[set disjoint instance type]": [[]],
          "[booster category num]": [[0]], "[booster selection num]": [[1]],
          "[booster select category]": [[0,0]], "[equipment]": [[400310137,1,400300136,1,400320141,1]]
        }
        """);

    internal static JsonElement[] SelectionType(PvfContentRecord source)
    {
        if (source.Id != Box || source.Path != "stackable/490013001/chn_490013849.stk")
            throw new InvalidDataException("Changed rental jewelry selector identity");
        foreach (var field in Shape.EnumerateObject())
            if (!source.Sections.TryGetProperty(field.Name, out var actual) || !JsonElement.DeepEquals(actual, field.Value))
                throw new InvalidDataException("Changed rental jewelry field: " + field.Name);
        var table = new PvfSelectionTable(source);
        if (table.Categories.Length != 1 || table.RequiredCount(0, 0) != 1 ||
            !table.Candidates(0, 0).SequenceEqual(new PvfSelectionTable.Candidate[]
                { new(400310137, 1), new(400300136, 1), new(400320141, 1) }))
            throw new InvalidDataException("Unexpected rental jewelry candidate table");
        return source.Sections.GetProperty("[stackable type]")[1].EnumerateArray().ToArray();
    }
}
