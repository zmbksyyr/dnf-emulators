#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record AvatarOptionChange451Request(ushort Word0, uint Dword2, ushort Word6,
    ushort Word8, uint Dword10, byte Byte14, byte[] RawLogicalBody);

/// <summary>Current-baseline C451 request field order from native sender 143303DD0.</summary>
public static class AvatarOptionChange451Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 451
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 15;

    // 143303E61 serializes u16, u32, u16, u16, u32, u8.
    // Caller 0x140894140 passes ticket slot/id, location, avatar slot/id, option.
    // S451 0x14088FAE0 reads location/slot/option after the success discriminator.
    public static bool TryRead(ReadOnlySpan<byte> body, out AvatarOptionChange451Request? request)
    {
        request = null;
        if (body.Length != LogicalLength && body.Length != 16)
            return false;
        if (body.Slice(LogicalLength).IndexOfAnyExcept((byte)0) >= 0)
            return false;
        request = new AvatarOptionChange451Request(
            BinaryPrimitives.ReadUInt16LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10, 4)), body[14],
            body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
