using System.Buffers.Binary;
using System;

namespace DNF115CN.Protocol.Game;

/// <summary>Current-baseline C332 request has no serialized body fields.</summary>
public static class ClassChangeInfo332Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 13)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 332
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    // 14377743D and 146D944C1 immediately finalize after setting opcode 0x14C.
    // The current cipher returns an empty array for empty plaintext.
    public static bool IsValidRequest(ReadOnlySpan<byte> body) => body.IsEmpty;
}
