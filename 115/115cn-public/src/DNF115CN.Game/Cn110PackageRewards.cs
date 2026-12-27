#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Reviewed CN110 RVAs13d1330..13d1ea0 and14f91f0. This is a reconstruction,
// not recovered source. Invoke before the existing atomic package transaction.
public static class Cn110PackageRewards
{
    static bool HasOptions(PvfSelectionTable.Candidate row) =>
        row.EquipmentGrade.HasValue || row.Reinforcement.HasValue || row.Refinement.HasValue;

    static bool StackableGrade(PvfSelectionTable.Candidate row, string? type, bool knownStackable) =>
        type == null && knownStackable && !row.Avatar && row.EquipmentGrade is 3 or 4 &&
        !row.Reinforcement.HasValue && !row.Refinement.HasValue;

    public static void Validate(PvfSelectionTable.Candidate row, string? type, bool knownStackable)
    {
        if (!HasOptions(row) || StackableGrade(row, type, knownStackable)) return;
        if (row.Avatar || type is not ("[coat]" or "[ring]" or "[pants]" or "[shoes]" or
            "[waist]" or "[wrist]" or "[amulet]" or "[primer]" or "[weapon]" or "[earring]" or
            "[support]" or "[shoulder]" or "[magic stone]"))
            throw new InvalidDataException("Package equipment options require ordinary equipment");
        if (row.EquipmentGrade is < 4 or > 6 || row.Reinforcement is > 31 ||
            row.Refinement is > 8 || row.Refinement is > 0 && type != "[weapon]")
            throw new InvalidDataException("Invalid package equipment options");
    }

    public static byte[] Apply(PvfSelectionTable.Candidate row, byte[] core, string? type, bool knownStackable)
    {
        Validate(row, type, knownStackable);
        if (!HasOptions(row) || StackableGrade(row, type, knownStackable)) return core;
        if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != row.Item)
            throw new InvalidDataException("Package reward instance identity mismatch");
        var result = (byte[])core.Clone();
        if (row.EquipmentGrade is 5 or 6) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(6), 29296);
        if (row.Reinforcement is byte reinforcement) result[10] = (byte)((result[10] & 0xe0) | reinforcement);
        if (row.Refinement is byte refinement) result[87] = refinement;
        return result;
    }

    public static PvfContentRewardRecipe.EquipmentContext? ReadGrowth(PvfContentRecord script)
    {
        var values = Cn110ConsumableCompatibility.Values(script, "[action type]");
        if (values is not { Length: 4 } || values[0].ValueKind != JsonValueKind.String ||
            values[0].GetString() != "[create random option level]") return null;
        int[] numbers = values.Skip(1).Select(v => v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out int n) && n >= 0 ? n : throw new InvalidDataException("Invalid package growth context")).ToArray();
        if (numbers[1] is < 2 or > 6) throw new InvalidDataException("Invalid package growth rarity");
        return new(numbers[0], numbers[1], numbers[2], Array.Empty<int>(), 0, 0);
    }

    public static bool Handles(string tag, bool selection, bool growth) =>
        selection && tag is "[booster equipment upgrade]" or "[booster equipment separate]" ||
        growth && tag == "[action type]";

    public static byte[] ApplyGrowth(uint item, byte[] core, PvfEquipmentRules.Rule? rule,
        PvfContentRewardRecipe.EquipmentContext context)
    {
        if (rule == null) return core;
        var content = PvfGameContent.Current ?? throw new InvalidDataException("Package growth PVF runtime is unavailable");
        var options = content.GetPvfEquipmentOptions();
        if (options.CreationSlots(item).Length == 0) return core;
        return ApplyGrowth(item, core, rule, context, options, content.GetPvfRewardOptions(), content.GetPvfOptionSystems(), Random.Shared);
    }

    public static byte[] ApplyGrowth(uint item, byte[] core, PvfEquipmentRules.Rule? rule,
        PvfContentRewardRecipe.EquipmentContext context, PvfEquipmentOptions options,
        PvfRewardOptionCatalog rewards, PvfOptionSystemsCatalog levels, Random random)
    {
        if (rule == null || options.CreationSlots(item).Length == 0) return core;
        if (rule.MinimumLevel is not (105 or 110)) throw new InvalidDataException("Unsupported package growth equipment level");
        return rewards.Create(item, core, rule.MinimumLevel, context, options, levels, random);
    }
}
