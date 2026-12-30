#nullable enable
using System;
using System.Buffers.Binary;
namespace DNF115CN.Protocol.Game;
public sealed record WithFriendEvent1318Request(byte Byte0, byte[] RawLogicalBody);
/// <summary>Current-baseline C1318 packed 1-byte request with raw fields.</summary>
public static class WithFriendEvent1318Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 1318
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 1;
    public const int CipherBlockSize = 16;
    public static bool TryRead(ReadOnlySpan<byte> body, out WithFriendEvent1318Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16) return false;
        for (int i = LogicalLength; i < body.Length; i++) if (body[i] != 0) return false;
        request = new WithFriendEvent1318Request(body[0], body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
