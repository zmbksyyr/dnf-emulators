using System.Buffers.Binary;
#nullable enable
using System;

namespace DNF115CN.Protocol.Game;

public sealed record ClassChange777Request(byte RawByte0, byte RawByte1, byte Variant, byte[] RawLogicalBody);

/// <summary>Current-baseline C777 serializes a three-byte buffer.</summary>
public static class ClassChange777Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 777
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 3;

    // The native senders assign byte1 and variant0/1. Byte0 has no proven constraint.
    // Business meaning, prerequisites and response remain unassigned.
    public static bool TryRead(ReadOnlySpan<byte> body, out ClassChange777Request? request)
    {
        request = null;
        if ((body.Length != LogicalLength && body.Length != 8) || body[2] > 1)
            return false;
        for (int i = LogicalLength; i < body.Length; i++)
            if (body[i] != 0) return false;
        request = new ClassChange777Request(body[0], body[1], body[2], body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
