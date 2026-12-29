#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1750Request(byte Raw0, byte Raw1, uint Raw2, uint Raw6, byte[] RawLogicalBody);
/// <summary>Current-baseline C1750 packed 10-byte request with raw fields.</summary>
public static class RawTransfer1750Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1750
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 10;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1750Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1750Request(body[0], body[1], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(6, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
