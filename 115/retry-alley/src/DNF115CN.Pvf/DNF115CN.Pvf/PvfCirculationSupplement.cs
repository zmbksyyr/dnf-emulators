using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Pvf;

// [SERVER_POLICY] On the pinned 56.2.17.0 archive only, the quests name three
// circulation dungeons omitted from both lists. Never edit or shadow a list row.
internal static class PvfCirculationSupplement
{
    internal const string Fingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    private const string Root = "cataclysm/ringofcirculation/";
    private static readonly (int Id, string File, int Variants)[] Targets =
    [
        (7147, "02_abnoba/c_spirit_forest_7147.dgn", 3),
        (7148, "03_meltdown/c_culvert_7148.dgn", 4),
        (7149, "04_behemoth/c_islandofsky_7149.dgn", 4)
    ];

    internal static void Add(PvfContentSource source, Dictionary<int,string> dungeons, Dictionary<int,string> maps)
    {
        if (source.Fingerprint != Fingerprint) return;
        var candidates = source.Paths("map/" + Root, ".map")
            .ToLookup(path => Path.GetFileNameWithoutExtension(path).Split('(')[0], StringComparer.Ordinal);
        foreach (var (id, file, variants) in Targets)
        {
            string dungeon = "dungeon/" + Root + file;
            if (dungeons.ContainsKey(id) || !source.Contains(dungeon)) continue;
            string folder = "map/" + Root + file[..(file.IndexOf('/') + 1)];
            var refs = RoomIds(source.Read(dungeon), variants);
            if (refs.Count != 2 + 7 * variants) continue;
            var rooms = new Dictionary<int,string>();
            foreach (int map in refs)
            {
                // Coordinates encoded in a filename are not authoritative. Bind by the
                // exact numeric ID in the dungeon, and require a unique sibling script.
                var paths = candidates[map.ToString(System.Globalization.CultureInfo.InvariantCulture)].Take(2).ToArray();
                if (maps.ContainsKey(map) || paths.Length != 1 || !paths[0].StartsWith(folder, StringComparison.Ordinal)
                    || !source.Contains(paths[0])) break;
                rooms.Add(map, paths[0]);
            }
            if (rooms.Count != refs.Count) continue;
            dungeons.Add(id, dungeon);
            foreach (var pair in rooms) maps.Add(pair.Key, pair.Value);
        }
    }

    private static HashSet<int> RoomIds(IReadOnlyList<PvfToken> tokens, int variants)
    {
        HashSet<int> result = [];
        int count = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 3 || tokens[i].Text != "[map specification]") continue;
            count++;
            for (int x = 0; x < 9; x++)
            {
                if (i + 4 >= tokens.Count || tokens[++i].Text != (x == 8 ? "boss" : "map")) return [];
                var col = tokens[++i]; var row = tokens[++i]; var map = tokens[++i];
                if (!col.IsInteger || col.Bits != x || !row.IsInteger || row.Bits != 0 || !map.IsInteger || map.Bits <= 0) return [];
                result.Add(map.Bits);
            }
            if (++i >= tokens.Count || tokens[i].Kind != 3 || tokens[i].Text != "[/map specification]") return [];
        }
        return count == variants ? result : [];
    }
}
