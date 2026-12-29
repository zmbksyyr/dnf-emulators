using System.Buffers.Binary;
#nullable enable
using System;
namespace DNF115CN.Protocol.Game;
/// <summary>Preserves the complete 335-byte buffer copied by the current C1904 senders.</summary>
public static class RawBuffer1904Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 349)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1904
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 335;
    public const int CipherBlockSize = 8;
    public static bool TryRead(ReadOnlySpan<byte> body, out byte[]? logicalBody)
    {
        logicalBody = null;
        if (body.Length != LogicalLength && body.Length != 336) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        logicalBody = body.Slice(0, LogicalLength).ToArray();
        return true;
    }
}
