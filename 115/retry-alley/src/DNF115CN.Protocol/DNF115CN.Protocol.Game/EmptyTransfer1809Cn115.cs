using System.Buffers.Binary;
#nullable enable
using System;
namespace DNF115CN.Protocol.Game;
/// <summary>Current native C1809 sender submits an empty business body.</summary>
public static class EmptyTransfer1809Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 13)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1809
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public static bool TryRead(ReadOnlySpan<byte> body) => body.IsEmpty;
}
