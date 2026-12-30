#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record AutoSkill778Request(byte RawByte0, uint Dword1, uint Dword5, byte Flag9,
    uint Dword10, byte[] RawLogicalBody);

/// <summary>Current-baseline C778 packed16B request from native sender14378FB90.</summary>
public static class AutoSkill778Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 778
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 16;

    // Offsets are byte0, u32@1, u32@5, bool@9, u32@10, zero u16@14.
    // Raw fields retain their wire values pending proven business semantics.
    public static bool TryRead(ReadOnlySpan<byte> body, out AutoSkill778Request? request)
    {
        request = null;
        if (body.Length != LogicalLength || body[9] > 1 || body[14] != 0 || body[15] != 0)
            return false;
        request = new AutoSkill778Request(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)), body[9],
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10, 4)), body.ToArray());
        return true;
    }
}
