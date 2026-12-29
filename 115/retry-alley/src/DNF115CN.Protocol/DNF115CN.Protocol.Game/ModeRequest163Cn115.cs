using System.Buffers.Binary;
#nullable enable
using System;

namespace DNF115CN.Protocol.Game;

/// <summary>Current-baseline C163 has no logical request fields.</summary>
public static class ModeRequest163Cn115
{
    /// <summary>Validate the empty request transport sizes already supported by this parser.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 13 || frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 163
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    // Native 14040CD70, 14046B2D0, 140BFA8D0 and 40 other callers
    // set 0xA3 and immediately finalize without a serializer write.
    // The transport can present an all-zero eight-byte cipher body.
    public static bool IsValidEmptyRequest(ReadOnlySpan<byte> body) =>
        body.IsEmpty || (body.Length == 8 && body.IndexOfAnyExcept((byte)0) < 0);
}
