using System.Buffers.Binary;
namespace DnfServer.Game.Dungeon;

// Client38 noti28 handler RVA303af40. Empty optional lists take 44 bytes.
// This establishes the dungeon object used by noti29 (RVA3044e50).
public static class DungeonInfoPacket
{
    public static byte[] Build(uint dungeonId, byte difficulty)
    {
        var body = new byte[44];
        BinaryPrimitives.WriteUInt32LittleEndian(body, dungeonId);
        body[4] = difficulty;
        // [5..7] u16 option; [7..14] flags and empty nested-list count.
        // [14..18] two u16 options; native default UI option is 11.
        body[18] = 11;
        // No optional linked dungeon: native parser skips its branch for -1.
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20), -1);
        return body;
    }
}
