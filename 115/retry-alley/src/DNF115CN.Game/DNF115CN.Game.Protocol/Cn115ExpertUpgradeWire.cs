using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

/// <summary>C240 has an empty logical request. The native S240 callback handles errors 19 and 22.</summary>
public static class Cn115ExpertUpgradeWire
{
    public const ushort OpCode = 240;
    public const ushort InsufficientGold = 22;
    public const ushort Rejected = 19;
    public static bool IsEmptyRequest(ReadOnlySpan<byte> body)
        => body.Length is 0 or 16 && body.IndexOfAnyExcept((byte)0) < 0;
    public static byte[] Success(uint gold, byte level, int durability)
    {
        if (level < 2 || durability <= 0) throw new ArgumentOutOfRangeException(nameof(level));
        byte[] body = new byte[13]; body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), level);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9), checked((uint)durability));
        return body;
    }
    public static byte[] Failure(ushort code) => new byte[] { 0, (byte)code, (byte)(code >> 8) };
}
