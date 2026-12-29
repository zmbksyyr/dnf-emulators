using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Native 0x36614c0 filters authored choices by job/growth, then compacts
// the output vector. UI 0x683d320/0x682fbeb uses its zero-based index.
internal static class PvfQuestSelection
{
    private sealed record Choice(uint Item, int Count, int Job, int Growth);

    internal static string? UnsupportedReason(JsonElement sections, Func<uint, bool> deliverable)
    {
        try
        {
            return Rows(sections).Any(row => !deliverable(row.Item))
                ? "Selected reward item is not deliverable" : null;
        }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    internal static PvfQuestRewards.Item? Select(JsonElement sections, CharacterRecord character, ushort selection)
    {
        Choice[] authored = Rows(sections);
        if (authored.Length == 0)
        {
            if (selection != ushort.MaxValue) throw new InvalidDataException("Unexpected quest reward selection");
            return null;
        }
        Choice[] eligible = authored.Where(row => row.Job < 0 || row.Job == 18
            || (row.Job == character.Job && (row.Growth < 0 || row.Growth == character.Growth))).ToArray();
        if (selection == ushort.MaxValue || selection >= eligible.Length)
            throw new InvalidDataException("Missing or out-of-range quest reward selection");
        Choice choice = eligible[selection];
        return new PvfQuestRewards.Item(choice.Item, choice.Count);
    }

    private static Choice[] Rows(JsonElement sections)
    {
        if (!sections.TryGetProperty("[reward selection int data]", out JsonElement groups)) return [];
        if (groups.ValueKind == JsonValueKind.Array && groups.EnumerateArray().All(group => group.ValueKind == JsonValueKind.Array && group.GetArrayLength() == 0)) return [];
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Ambiguous selectable quest reward rows");
        JsonElement[] values = groups[0].EnumerateArray().ToArray();
        List<Choice> rows = [];
        int index = 0;
        while (index < values.Length)
        {
            if (values[index].ValueKind != JsonValueKind.Number || !values[index++].TryGetUInt32(out uint item) || item == 0)
                throw new InvalidDataException("Invalid selectable quest reward item");
            int job = -1, growth = -1;
            if (index < values.Length && values[index].ValueKind == JsonValueKind.String && values[index].GetString() == "[job]")
            {
                index++;
                if (index + 1 >= values.Length || values[index].ValueKind != JsonValueKind.Number
                    || !values[index++].TryGetInt32(out job) || values[index].ValueKind != JsonValueKind.Number
                    || !values[index++].TryGetInt32(out growth))
                    throw new InvalidDataException("Invalid conditional selectable quest reward");
            }
            if (index >= values.Length || values[index].ValueKind != JsonValueKind.Number
                || !values[index++].TryGetInt32(out int count) || count <= 0 || count > 255)
                throw new InvalidDataException("Unsupported selectable quest reward count");
            rows.Add(new Choice(item, count, job, growth));
        }
        return rows.ToArray();
    }
}


