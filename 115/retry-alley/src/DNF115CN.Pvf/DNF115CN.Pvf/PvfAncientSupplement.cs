using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DNF115CN.Pvf;

// [SERVER_POLICY] The six normal Ancient Event targets are present in the
// scheduler and world map but absent from the raw lists. Every referenced room
// supplies the owner independently; neither filename order nor display name is an ID.
internal static class PvfAncientSupplement
{
    private const string Root = "kcontents2/ancient_event/";
    private static readonly (int Id, string Family, int Length)[] Normal =
    [
        (100000417, "kingsruins", 7), (100000418, "vilmark", 7),
        (100000419, "screamingcave", 7), (100000420, "noirpera", 7),
        (100000421, "ghosttrain", 5), (100000422, "leshphon", 7)
    ];

    internal static void Add(PvfContentSource source, Dictionary<int,string> dungeons, Dictionary<int,string> maps)
    {
        if (source.Fingerprint != PvfCirculationSupplement.Fingerprint) return;
        foreach (var (id, family, length) in Normal)
        {
            string dungeon = "dungeon/" + Root + family + ".dgn";
            if (dungeons.ContainsKey(id) || !source.Contains(dungeon)) continue;
            var data = source.Read(dungeon);
            if (!data.Any(t => t.Kind == 3 && t.Text == "[ancient event dungeon]")) continue;
            var rooms = new Dictionary<int,string>();
            int bosses = 0;
            for (int i = 0; i < data.Count; i++)
            {
                if (data[i].Kind != 3 || data[i].Text != "[map specification]") continue;
                while (i + 4 < data.Count && data[i + 1].Text is "map" or "boss")
                {
                    if (data[++i].Text == "boss") bosses++;
                    var x = data[++i]; var y = data[++i]; var map = data[++i];
                    if (!x.IsInteger || !y.IsInteger || !map.IsInteger || map.Bits <= 0 || maps.ContainsKey(map.Bits)) break;
                    var path = "map/" + Root + family + "/" + map.Bits.ToString(CultureInfo.InvariantCulture) + ".map";
                    if (!source.Contains(path) || !OwnedBy(source.Read(path), id) || !rooms.TryAdd(map.Bits, path)) break;
                }
                if (++i >= data.Count || data[i].Kind != 3 || data[i].Text != "[/map specification]") rooms.Clear();
                break;
            }
            // Publish a complete family or none. Do not alter the original indexes.
            if (rooms.Count != length || bosses != 1) continue;
            dungeons.Add(id, dungeon);
            foreach (var room in rooms) maps.Add(room.Key, room.Value);
        }
    }

    private static bool OwnedBy(IReadOnlyList<PvfToken> tokens, int id)
    {
        int matches = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 3 || tokens[i].Text != "[dungeon]") continue;
            if (i + 2 >= tokens.Count || !tokens[i + 1].IsInteger || tokens[i + 1].Bits != id
                || tokens[i + 2].Kind != 3 || tokens[i + 2].Text != "[/dungeon]") return false;
            matches++;
        }
        return matches == 1;
    }
}
