using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

/// <summary>Pinned sender 1432E9B50 and receiver 144FBC880. Business interpretation is separately validated.</summary>
public static class Cn115ExpertEnchantWire
{
    public const ushort OpCode = 593;
    public const int PlainLength = 13;
    public const int EncryptedLength = 16;
    public sealed record Request(ushort Entity, uint RecipeItem, byte Kind, byte SourceSpace,
        ushort SourceSlot, byte TargetSpace, ushort TargetSlot);

    public static bool TryParse(ReadOnlySpan<byte> plain, out Request request)
    {
        request = null!;
        if (plain.Length != EncryptedLength || plain[PlainLength..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        ushort entity = BinaryPrimitives.ReadUInt16LittleEndian(plain);
        // The current sender emits kind 2 and target-space 0 on this path.
        if (entity == 0 || plain[6] != 2 || plain[10] != 0) return false;
        request = new(entity, BinaryPrimitives.ReadUInt32LittleEndian(plain[2..]), plain[6], plain[7],
            BinaryPrimitives.ReadUInt16LittleEndian(plain[8..]), plain[10], BinaryPrimitives.ReadUInt16LittleEndian(plain[11..]));
        return true;
    }

    /// <summary>Native success prefix followed by the six exact-width fields consumed by 144FBC880.</summary>
    public static byte[] Success(byte outcome, uint firstValue, byte secondValue,
        uint thirdValue, uint fourthValue, uint fifthValue)
    {
        byte[] body = new byte[19];
        body[0] = 1;
        body[1] = outcome;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), firstValue);
        body[6] = secondValue;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(7), thirdValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(11), fourthValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15), fifthValue);
        return body;
    }

    // 0x13 is a native failure branch with no settlement payload.
    public static byte[] Failure() => new byte[] { 0, 0x13, 0 };
}
