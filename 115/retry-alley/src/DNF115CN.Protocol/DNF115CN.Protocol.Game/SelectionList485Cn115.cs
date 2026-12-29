using System.Buffers.Binary;
#nullable enable
using System;

namespace DNF115CN.Protocol.Game;

public sealed record SelectionList485Request(byte Mode, byte Count, byte[] RawValues, byte[] RawLogicalBody);

/// <summary>Current-baseline C485 counted request from 1465C6C40 and 1465CA100.</summary>
public static class SelectionList485Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length >= 29 && frame.Length <= 525 && ((frame.Length - 13) & 15) == 0)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 485
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public static bool TryRead(ReadOnlySpan<byte> body, out SelectionList485Request? request)
    {
        request = null;
        if (body.Length < 4 || body[0] != 1 || body[1] == 0)
            return false;
        int count = body[1];
        int logicalLength = 2 + count * 2;
        int paddedLength = (logicalLength + 15) / 16 * 16;
        if (body.Length != logicalLength && body.Length != paddedLength)
            return false;
        if (body.Slice(logicalLength).IndexOfAnyExcept((byte)0) >= 0)
            return false;
        byte[] values = new byte[count];
        for (int i = 0; i < count; i++)
        {
            if (body[2 + i * 2] != 0)
                return false;
            values[i] = body[3 + i * 2];
        }
        request = new SelectionList485Request(body[0], body[1], values, body.Slice(0, logicalLength).ToArray());
        return true;
    }
}
