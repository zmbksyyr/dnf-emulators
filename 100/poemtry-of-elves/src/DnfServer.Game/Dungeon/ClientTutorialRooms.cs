namespace DnfServer.Game.Dungeon;

// Extracted from this client Script.pvf: dungeon 7115 and maps 53127-53130.
public static class ClientTutorialRooms
{
    public const uint DungeonId = 7115;
    public static bool IsMap(uint id) => id is >= 53127 and <= 53130;
    public static bool TryGetRoom(byte x, byte y, out uint mapId, out IReadOnlyList<StartMapActor> actors)
    {
        mapId = 0; actors = Array.Empty<StartMapActor>();
        if (y != 0) return false;
        switch (x)
        {
            case 0: mapId = 53127; actors = new StartMapActor[] {
                new(0, 0, 1, 62969, 1, 0, 0, 0, 0, 100, 0),
                new(0, 1, 2, 62969, 1, 0, 0, 0, 0, 100, 0),
                new(0, 2, 3, 62969, 1, 0, 0, 0, 0, 100, 0),
            }; return true;
            case 1: mapId = 53128; actors = new StartMapActor[] {
                new(0, 0, 1, 62965, 1, 0, 0, 0, 0, 100, 0),
                new(0, 1, 2, 62965, 1, 0, 0, 0, 0, 100, 0),
                new(0, 2, 3, 62970, 1, 0, 0, 0, 0, 100, 0),
            }; return true;
            case 2: mapId = 53129; actors = new StartMapActor[] {
                new(0, 0, 1, 62969, 1, 0, 0, 0, 0, 100, 0),
                new(0, 1, 2, 62969, 1, 0, 0, 0, 0, 100, 0),
                new(0, 2, 3, 62969, 1, 0, 0, 0, 0, 100, 0),
                new(0, 3, 4, 62972, 1, 0, 0, 0, 0, 100, 0),
                new(0, 4, 5, 62972, 1, 0, 0, 0, 0, 100, 0),
            }; return true;
            case 3: mapId = 53130; actors = new StartMapActor[] {
                new(0, 0, 1, 62971, 1, 0, 0, 0, 0, 100, 0),
                new(0, 1, 2, 62965, 1, 0, 0, 0, 0, 100, 0),
                new(0, 2, 3, 62966, 1, 0, 0, 0, 0, 100, 0),
                new(0, 3, 4, 62967, 1, 0, 0, 0, 0, 100, 0),
                new(0, 4, 5, 62968, 1, 0, 0, 0, 0, 100, 0),
            }; return true;
            default: return false;
        }
    }
}
