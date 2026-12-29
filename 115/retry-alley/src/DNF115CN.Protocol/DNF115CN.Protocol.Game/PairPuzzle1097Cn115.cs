#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record PairPuzzle1097Request(byte Byte0, ushort Word1, byte[] RawLogicalBody);
/// <summary>Current-baseline C1097 packed byte and raw word request.</summary>
public static class PairPuzzle1097Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1097
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 3;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out PairPuzzle1097Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != CipherBlockSize) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new PairPuzzle1097Request(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
