using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Logical current CN115 SELECT_DUNGEON request, not an Endkeeper handler.
/// Current input SHA256: 36ba391eb239b31bb6c1083a9d06d162727d82a751b0fd503fa7cf08a10fa3c8.
/// Evidence: sender 0x143b374f0, serialization 0x143b38228..0x143b385ab,
/// scalar writers 0x1401dacd0/0x1401dacf0/0x1401dad30 and current command enum table.
/// Raw field suffixes are byte offsets, not inferred gameplay semantics.
/// Cipher padding must be removed by the caller; this codec handles exactly 26 bytes.
/// No production registration, send, eligibility, state transition or reward is added.
/// </summary>
public static class SelectDungeonRequestCn115
{
    public const byte Category = 1;
    public const ushort OpCode = 16;
    public const int LogicalLength = 26;

    public readonly record struct Body(
        uint DungeonId,
        byte Raw4,
        ushort Raw5,
        byte Raw7,
        byte Raw8,
        ushort Raw9,
        byte Raw15,
        uint Raw16,
        byte Raw20,
        byte Raw21,
        uint Raw22);

    public static Body Parse(byte category, ushort opcode, ReadOnlySpan<byte> body)
    {
        if (category != Category || opcode != OpCode)
            throw new InvalidDataException("Not a current SELECT_DUNGEON request");
        if (body.Length != LogicalLength)
            throw new InvalidDataException($"Expected logical payload {LogicalLength}, got {body.Length}");
        if (BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11)) != 0)
            throw new InvalidDataException("Current sender writes a literal zero at byte offset 11");
        return new Body(
            BinaryPrimitives.ReadUInt32LittleEndian(body),
            body[4], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(5)),
            body[7], body[8], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(9)),
            body[15], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(16)),
            body[20], body[21], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(22)));
    }

    public static byte[] Build(Body body)
    {
        byte[] result = new byte[LogicalLength];
        BinaryPrimitives.WriteUInt32LittleEndian(result, body.DungeonId);
        result[4] = body.Raw4;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(5), body.Raw5);
        result[7] = body.Raw7;
        result[8] = body.Raw8;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), body.Raw9);
        // Byte offsets 11..14 are a literal zero in the actual current sender.
        result[15] = body.Raw15;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), body.Raw16);
        result[20] = body.Raw20;
        result[21] = body.Raw21;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(22), body.Raw22);
        return result;
    }
}
