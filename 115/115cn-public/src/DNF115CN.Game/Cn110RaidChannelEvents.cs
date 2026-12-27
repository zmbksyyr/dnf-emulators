using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class Cn110RaidChannelEvents
{
    // 1.1.0 154527c..15453c2 validates both type and channel token before reading CS rules.
    public static bool UsesCsEvent(int type, string dungeon)
    {
        string? expected = type switch
        {
            112 => "[delezie_raid]", 120 => "[delezie_raid_match]",
            121 => "[michaela_raid]", 126 => "[michaela_match]", _ => null
        };
        return expected != null && string.Equals(expected, dungeon, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<int, ushort> Read(Func<string, IReadOnlyList<PvfToken>> read)
    {
        var result = new Dictionary<int, ushort>();
        foreach (var row in PvfSpecialFields.Blocks(read("etc/cs_channeldetails.cos"), "channel info"))
        {
            int type = PvfSpecialFields.Integer(row, "type");
            if (type is not (112 or 120 or 121 or 126)) continue;
            var conditions = PvfSpecialFields.Blocks(row, "enterable condition").Single();
            int open = PvfSpecialFields.Integer(conditions, "open event");
            if (open is < 1 or > 10999 || !result.TryAdd(type, (ushort)open))
                throw new InvalidDataException($"Invalid raid channel event for type {type}");
        }
        return result;
    }
}
