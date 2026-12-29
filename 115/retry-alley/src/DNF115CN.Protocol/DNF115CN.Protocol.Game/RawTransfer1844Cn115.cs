#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1844Request(uint Raw0, byte Raw4, uint Raw5, uint Raw9, byte[] RawLogicalBody);
/// <summary>Current-baseline C1844 packed 13-byte request with raw fields.</summary>
public static class RawTransfer1844Cn115
{
    /// <summary>Validate the pinned XOR-32 transport geometry before reading the packed body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length == 29
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1844
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 13;
    public const int CipherBlockSize = 4;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1844Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1844Request(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4)), body[4], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
