#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1903Request(byte Raw0, ushort Raw1, ushort Raw3, ushort Raw5, uint Raw7, ushort Raw11, byte[] RawLogicalBody);
/// <summary>Current-baseline C1903 packed 13-byte request with raw fields.</summary>
public static class RawTransfer1903Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1903
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 13;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1903Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1903Request(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(3, 2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(5, 2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7, 4)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(11, 2)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
