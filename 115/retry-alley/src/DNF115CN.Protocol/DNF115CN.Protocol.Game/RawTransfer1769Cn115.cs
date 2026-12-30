#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1769Request(byte Raw0, byte Raw1, byte Raw2, uint Raw3, byte[] RawLogicalBody);
/// <summary>Current-baseline C1769 packed 7-byte request with raw fields.</summary>
public static class RawTransfer1769Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1769
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 7;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1769Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 8) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1769Request(body[0], body[1], body[2], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
