using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>CN115 56.2.17.0 C1476 vote request layout. Event availability and valid ranges are service concerns.</summary>
public static class BgmEventCn115
{
    public const int LogicalRequestLength = 4;
    // Majority senders 0x145CA1DF0/0x145CA93F0 send slot + 1. Minority 0x145EE2C60 sends 1 or 2.
    public sealed record Request(uint VoteValue);

    /// <summary>Validate the full C1/1476 frame carrying one encrypted 8-byte request block.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame)
    {
        return frame.Length == 21 && frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1476
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;
    }

    public static bool TryRead(ReadOnlySpan<byte> body, out Request? request)
    {
        request = null;
        if (body.Length != LogicalRequestLength && body.Length != 8)
            return false;
        if (body[LogicalRequestLength..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new Request(BinaryPrimitives.ReadUInt32LittleEndian(body));
        return true;
    }
}