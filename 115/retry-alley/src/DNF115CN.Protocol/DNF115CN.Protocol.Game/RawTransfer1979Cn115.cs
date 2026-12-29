#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1979Request(byte Raw0, uint Raw1, byte Raw5, ushort Raw6, uint Raw8, byte Raw12, uint Raw13, byte Raw17, ushort Raw18, uint Raw20, byte[] RawLogicalBody);
/// <summary>Current-baseline C1979 packed 24-byte request with raw fields.</summary>
public static class RawTransfer1979Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 37)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1979
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 24;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1979Request? request)

    {

        request = null;

        if (body.Length != LogicalLength && body.Length != 24) return false;

        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;

        request = new RawTransfer1979Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)), body[5], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4)), body[12], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(13, 4)), body[17], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(18, 2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20, 4)), body.Slice(0, LogicalLength).ToArray());

        return true;

    }

}

