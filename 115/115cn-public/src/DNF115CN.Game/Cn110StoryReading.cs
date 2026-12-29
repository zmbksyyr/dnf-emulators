#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110StoryReading
{
    public sealed record Reading : PvfQuestObjectives.Objective;

    // Native ab2320: the story-specific play-only branch, never generic play-only.
    public static bool Matches(PvfContentRecord record)
    {
        var s = record.Sections;
        return record.Path.Replace('\\', '/').StartsWith("n_quest/storybook/", StringComparison.OrdinalIgnoreCase) &&
            s.TryGetProperty("[synchronization server group account quest]", out _) &&
            Single(s, "[type]") is { Length: 1 } type && type[0].ValueKind == JsonValueKind.String && type[0].GetString() == "[play only]" &&
            Single(s, "[sub type]") is { Length: 1 } sub && sub[0].ValueKind == JsonValueKind.Number && sub[0].TryGetInt32(out int value) && value == -1 &&
            Single(s, "[int data]") is { Length: 0 } && !s.TryGetProperty("[dungeon info]", out _);
    }

    static JsonElement[]? Single(JsonElement sections, string tag)
    {
        if (!sections.TryGetProperty(tag, out var groups)) return [];
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array) return null;
        return groups[0].EnumerateArray().ToArray();
    }

    // Native 17733c0 + 10d5a20: completion flag, quest, server number, current character name.
    public static byte[] ReadingPacket(IEnumerable<StoryBookState> states, byte server, ReadOnlySpan<byte> name)
    {
        if (name.Length is < 1 or > 31 || name.IndexOf((byte)0) >= 0) throw new InvalidDataException("Invalid story reading name");
        var rows = states.OrderBy(s => s.Quest).ToArray();
        if (rows.Any(s => s.Quest is 0 or ushort.MaxValue) || rows.Select(s => s.Quest).Distinct().Count() != rows.Length)
            throw new InvalidDataException("Duplicate or invalid story reading quest");
        byte[] body = new byte[checked((4 + 48 * rows.Length + 7) / 8 * 8)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)rows.Length));
        for (int i = 0; i < rows.Length; i++)
        {
            var row = body.AsSpan(4 + 48 * i, 48);
            row[0] = rows[i].Completed ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(4), rows[i].Quest);
            row[8] = server; name.CopyTo(row.Slice(16, 32));
        }
        return body;
    }
}
