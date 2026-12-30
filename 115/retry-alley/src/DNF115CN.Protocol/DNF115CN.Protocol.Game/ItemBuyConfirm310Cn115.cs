#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record ItemBuyConfirm310Request(byte RawSelector, uint RawValue, byte[] RawLogicalBody);

/// <summary>Current-baseline C310 serializes one byte followed by one little-endian uint32.</summary>
public static class ItemBuyConfirm310Cn115
{
    public const int LogicalLength = 5;

    /// <summary>Validate native encrypted C1/310 envelopes for the supported padded body extents.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21 || frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 310
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;


    // 14573DB99 and 14573E8C1 write byte_150449E24 then dword_14FB1D030.
    // Field business meanings and the S310 success contract remain unproven.
    public static bool TryRead(ReadOnlySpan<byte> body, out ItemBuyConfirm310Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 8 && body.Length != 16)
            return false;
        if (body.Slice(LogicalLength).IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new ItemBuyConfirm310Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
