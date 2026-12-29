#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record RawTransfer1881Request(byte Raw0, byte Raw1, byte[] RawLogicalBody);
/// <summary>Current-baseline C1881 packed 2-byte request with raw fields.</summary>
public static class RawTransfer1881Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1881
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 2;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out RawTransfer1881Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 8) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new RawTransfer1881Request(body[0], body[1], body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
