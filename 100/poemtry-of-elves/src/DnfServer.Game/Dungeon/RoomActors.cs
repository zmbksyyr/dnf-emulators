// Dungeon room table for the first dungeon (tutorial), measured
// from game-19-10. Room 1: map 76020, grid (0,0), empty. Room 2:
// map 76021, grid (1,0), 3 monsters -- the StartMap body is 96
// bytes, byte-identical to the capture except the random
// MapRandomSeed (and EntityIds, see below). Each room has its own
// map id (76020, 76021, ...); the table is explicit, not a
// formula, so later rooms are added with their own measured data.
//
// NO COORDINATES in the actor records: every position-like byte
// in the room-2 actors is 0. Monster spawn positions come from
// the client's map file, keyed by DefinitionIndex (actor 3 has
// DefinitionIndex 1, actors 1-2 have 0). Do not invent X/Y here.
//
// EntityIds in the capture are session-dependent (9,10,11 in one
// session, 7,8,9 in another -- assigned sequentially as entities
// are created), so the table uses 1,2,3. The real-client test
// will show whether the exact base matters.

namespace DnfServer.Game.Dungeon;

public static class RoomActors
{
    // (gridX, gridY) -> (mapId, actors). Only rooms measured from
    // game-19-10 are listed; unknown grids return false.
    public static bool TryGetRoom(byte gridX, byte gridY, out uint mapId, out IReadOnlyList<StartMapActor> actors)
    {
        if (gridX == 0 && gridY == 0)
        {
            mapId = StartMapPacket.FirstRoomMapId; // 76020
            actors = Array.Empty<StartMapActor>();
            return true;
        }
        if (gridX == 1 && gridY == 0)
        {
            mapId = 76021;
            actors = new[]
            {
                // 75025: Level 1, ActorType 0, Team 100.
                new StartMapActor(0, 0, 1, 75025, 1, 0, 0, 0, 0, 100, 0),
                // 16700: Level 0, ActorType 5, Team 0.
                new StartMapActor(0, 0, 2, 16700, 0, 5, 0, 0, 0, 0, 0),
                // 16702: DefinitionIndex 1, Level 0, ActorType 5, Team 0.
                new StartMapActor(0, 1, 3, 16702, 0, 5, 0, 0, 0, 0, 0),
            };
            return true;
        }
        mapId = 0;
        actors = Array.Empty<StartMapActor>();
        return false;
    }
}
