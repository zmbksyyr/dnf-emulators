#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1839Request(uint Raw0, byte[] RawLogicalBody);
/// <summary>Current-baseline C1839 packed 4-byte request with raw fields.</summary>
public static class RawTransfer1839Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1839
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 4;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1839Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 8) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1839Request(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
