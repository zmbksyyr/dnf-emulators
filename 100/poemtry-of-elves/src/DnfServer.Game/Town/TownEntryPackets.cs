// Town entry packets, wire-verified against the game-24 capture
// (real 37.8 client session, live7 server) and the HF capture.
//   op1367 town phase: 16B body = townId u32 LE + 12 zeros. HF and the
//     11-16 server both send townId=40 here (not the map id 38).
//   op23 town enter: 16B body. Layout from game-24 send-0019:
//     [0]=01 [1]=00 [2:4]=townId u16 LE (38) [4]=00 [5]=00
//     [6]=area u8 (1 for Seria room) [7:9]=X u16 LE [9:11]=Y u16 LE
//     [11]=01 [12:16]=zeros. Verified: (450,234) for 38/1.
//   op24 town roster: 7B header + 9B per player. Header:
//     [0:2]=townId u16 LE [2]=00 [3]=00 [4]=player count u8
//     [5]=01 [6]=00. Per player (9B): [0]=01 [1]=00
//     [2:4]=X u16 LE [4:6]=Y u16 LE [6]=01 [7]=00 [8]=00.
//   op124 scene complete: 16B body = 02 + 15 zeros (game-24 send-0023).
// Quest 3149 rule (user, 2026-11-20): before completing main quest 3149
// (Rescue Seria), select -> Elvenguard 38/0 (1677,222), NOT Seria room.
// So a fresh character spawns at 38/0 area 0.

namespace DnfServer.Game.Town;

public static class TownEntryPackets
{
    // Town phase (op1367). townId is the phase id (40), not the map id.
    public static byte[] TownPhase(uint townId = 40)
    {
        var body = new byte[16];
        BitConverter.GetBytes(townId).CopyTo(body, 0);
        return body;
    }

    // Town enter (op23): town, area, position.
    public static byte[] TownEnter(int townId, int areaId, int x, int y)
    {
        var body = new byte[16];
        body[0] = 1;
        BitConverter.GetBytes((ushort)townId).CopyTo(body, 2);
        body[6] = (byte)areaId;
        BitConverter.GetBytes((ushort)x).CopyTo(body, 7);
        BitConverter.GetBytes((ushort)y).CopyTo(body, 9);
        body[11] = 1;
        return body;
    }

    // Town roster (op24): everyone currently visible in this town/area.
    public static byte[] TownRoster(int townId, IReadOnlyList<(int X, int Y)> positions)
    {
        var body = new byte[7 + 9 * positions.Count];
        BitConverter.GetBytes((ushort)townId).CopyTo(body, 0);
        body[4] = (byte)positions.Count;
        body[5] = 1;
        for (int i = 0; i < positions.Count; i++)
        {
            int off = 7 + 9 * i;
            body[off] = 1;
            BitConverter.GetBytes((ushort)positions[i].X).CopyTo(body, off + 2);
            BitConverter.GetBytes((ushort)positions[i].Y).CopyTo(body, off + 4);
            body[off + 6] = 1;
        }
        return body;
    }

    // Scene complete (op124).
    public static byte[] SceneComplete()
    {
        var body = new byte[16];
        body[0] = 2;
        return body;
    }

    // Spawn for a character that has NOT completed quest 3149.
    public static (int TownId, int AreaId, int X, int Y) PreQuest3149Spawn()
        => (38, 0, 1677, 222);

    // Spawn for a character that HAS completed quest 3149
    // (Rescue Seria): Seria's room 38/1 (450,234), private by design.
    public static (int TownId, int AreaId, int X, int Y) PostQuest3149Spawn()
        => (38, 1, 450, 234);
}
