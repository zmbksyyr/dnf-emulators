#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record CnrdInterface1040Request(byte Byte0, byte Byte1, ushort Word2, uint Dword4,
    byte Byte8, ushort Word9, uint Dword11, byte[] RawLogicalBody);
/// <summary>Current-baseline C1040 packed 15-byte interface request with raw fields.</summary>
public static class CnrdInterface1040Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1040
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 15;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out CnrdInterface1040Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != CipherBlockSize) return false;
        if (body.Length == CipherBlockSize && body[LogicalLength] != 0) return false;
        request = new CnrdInterface1040Request(body[0], body[1],
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2, 2)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), body[8],
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(9, 2)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
