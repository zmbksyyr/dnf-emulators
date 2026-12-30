using System;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Reads the authored creature-evolution quest intent and checks an explicit
/// source equipment's PVF output edge. This does not select a pet, mutate it,
/// unlock a quest, infer the growth migration, or register a wire handler.
/// </summary>
public sealed record PvfCreatureEvolutionRule(int SourceSpecies, int MinimumLevel, int TargetSpecies)
{
    public static PvfCreatureEvolutionRule Read(PvfContentRecord quest)
    {
        JsonElement s = quest.Sections;
        if (SingleString(s, "[reward type]") != "[creature evolution]")
            throw new InvalidDataException("Not a creature-evolution quest reward");
        int source = SingleInt(s, "[creature kind]");
        int minimum = SingleInt(s, "[creature level]");
        int target = SingleInt(s, "[reward int data]");
        if (source < 0 || minimum < 1 || target < 0 || source == target)
            throw new InvalidDataException("Invalid creature-evolution species or level");
        return new PvfCreatureEvolutionRule(source, minimum, target);
    }

    /// <summary>Verify the source EQU's output item exists and is a hatched EQU of the quest's target species.</summary>
    public uint ResolveOutput(PvfContentStore items, uint sourceItem)
    {
        PvfContentRecord source = items.FindEquipment(sourceItem) ?? throw new InvalidDataException("Missing source creature EQU");
        if (EquipmentType(source.Sections) != "[creature]" || SingleInt(source.Sections, "[sub type]") != 0
            || SingleInt(source.Sections, "[creature species]") != SourceSpecies)
            throw new InvalidDataException("Source EQU is not the authored hatched species");
        int output = SingleInt(source.Sections, "[output index]");
        if (output <= 0 || (uint)output == sourceItem)
            throw new InvalidDataException("Invalid creature evolution output item");
        PvfContentRecord result = items.FindEquipment(output) ?? throw new InvalidDataException("Missing output creature EQU");
        if (EquipmentType(result.Sections) != "[creature]" || SingleInt(result.Sections, "[sub type]") != 0
            || SingleInt(result.Sections, "[creature species]") != TargetSpecies)
            throw new InvalidDataException("Output EQU does not match authored target species");
        return checked((uint)output);
    }

    private static int SingleInt(JsonElement sections, string key)
    {
        if (!sections.TryGetProperty(key, out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != 1 || !groups[0][0].TryGetInt32(out int value))
            throw new InvalidDataException("Missing or ambiguous " + key);
        return value;
    }

    private static string SingleString(JsonElement sections, string key)
    {
        if (!sections.TryGetProperty(key, out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() != 1 || groups[0][0].ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Missing or ambiguous " + key);
        return groups[0][0].GetString() ?? throw new InvalidDataException("Missing " + key);
    }

    private static string EquipmentType(JsonElement sections)
    {
        if (!sections.TryGetProperty("[equipment type]", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array || groups[0].GetArrayLength() < 1 || groups[0][0].ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Missing or ambiguous equipment type");
        return groups[0][0].GetString() ?? throw new InvalidDataException("Missing equipment type");
    }
}
