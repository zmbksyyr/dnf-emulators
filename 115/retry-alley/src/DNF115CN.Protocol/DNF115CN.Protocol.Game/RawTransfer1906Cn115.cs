#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1906Request(byte Raw0, uint Raw1, uint Raw5, byte[] RawLogicalBody);
/// <summary>Current-baseline C1906 packed 9-byte request with raw fields.</summary>
public static class RawTransfer1906Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1906
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 9;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1906Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1906Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
