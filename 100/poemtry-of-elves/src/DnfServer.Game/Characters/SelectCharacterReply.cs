using System.Buffers.Binary;
namespace DnfServer.Game.Characters;

// Measured ACK4 layout. Unknown/reserved wire fields remain zero;
// no captured character payload or timestamp is embedded here.
public static class SelectCharacterReply
{
    public const int BodyLength = 229;
    public static byte[] Build(Character character, uint unixTime, uint gold = 0,
        uint fatigue = 156, bool tutorialComplete = false)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id <= 0 || character.TownId < 0 || character.AreaId is < 0 or > 255)
            throw new ArgumentException("Invalid selected character identity/placement.", nameof(character));
        byte[] body = new byte[BodyLength];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), unixTime);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9), checked((uint)character.Id));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13), fatigue);
        // Thirty empty wire records: u16 sentinel followed by a zero u32.
        for (int i = 0; i < 30; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(22 + i * 6), ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(222), checked((uint)character.TownId));
        body[226] = (byte)character.AreaId;
        body[227] = tutorialComplete ? (byte)1 : (byte)0;
        body[228] = tutorialComplete ? (byte)31 : (byte)0;
        return body;
    }
}
