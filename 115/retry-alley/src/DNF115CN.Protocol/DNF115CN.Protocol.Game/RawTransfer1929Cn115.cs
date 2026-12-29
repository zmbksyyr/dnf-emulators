#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1929Request(uint Raw0, uint Raw4, uint Raw8, uint Raw12, uint Raw16, uint Raw20, byte[] RawLogicalBody);
/// <summary>Current-baseline C1929 packed 24-byte request with raw fields.</summary>
public static class RawTransfer1929Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 37)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1929
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 24;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1929Request? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 24) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new RawTransfer1929Request(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(16, 4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20, 4)), body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

