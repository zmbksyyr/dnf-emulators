using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Resolves the actual authored Inae battlefield room used for first entry and
/// reconnect.  The old fallback treated room zero as every battlefield's
/// entrance; that can load a valid dungeon with the wrong clearing, gate and
/// actor coordinates.
/// </summary>
internal static class Cn110InaeSceneRoutingR57
{
    internal sealed record Route(int Room, PvfModernRaidCatalog.Location Location, bool Restored);

    internal static Route Select(ModernRaidRun run, QuestAdventureProfile profile, long character)
    {
        if (!run.IsInae || profile.Id <= 0)
            throw new InvalidDataException("Inae scene route requires an owned Inae battlefield");

        int dungeon = checked((int)profile.Id);
        if (run.InaeVisits.TryGetValue(character, out ModernRaidRun.InaeVisit? visit) &&
            run.InaeLocation(visit.Location) is { } saved && saved.DungeonIndex == dungeon)
        {
            int restored = FindRoom(profile, saved, visit.Map);
            if (restored < 0)
                throw new InvalidDataException("Inae saved location is absent from its authored battlefield");
            return new Route(restored, saved, Restored: true);
        }

        // First entry is selected from the phase location table, not from the
        // incidental order of the DGN rooms.  A blocked location is never used
        // as a fresh spawn.  The map itself still comes from the matched DGN
        // room, so no unobserved map id or placement is invented here.
        foreach (PvfModernRaidCatalog.Location location in run.Phase.Locations
                     .Where(location => location.DungeonIndex == dungeon &&
                         location.Coordinates.Length == 2 &&
                         run.RuntimePhase.LocationStates.GetValueOrDefault(location.Index) != "blocked")
                     .OrderBy(location => location.Index))
        {
            int room = FindRoom(profile, location, map: null);
            if (room >= 0)
                return new Route(room, location, Restored: false);
        }

        throw new InvalidDataException("Inae battlefield has no authored entry location in its DGN scene");
    }

    private static int FindRoom(QuestAdventureProfile profile, PvfModernRaidCatalog.Location location, int? map)
    {
        if (location.Coordinates.Length != 2)
            return -1;
        return Array.FindIndex(profile.Rooms, room =>
            room.Map.Prefix[0] == location.Coordinates[0] &&
            room.Map.Prefix[1] == location.Coordinates[1] &&
            (!map.HasValue || checked((int)room.Map.MapId) == map.Value));
    }
}
