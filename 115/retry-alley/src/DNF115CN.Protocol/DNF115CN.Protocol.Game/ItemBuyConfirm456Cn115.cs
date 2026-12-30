#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record ItemBuyConfirm456Request(uint Dword0, uint Dword4, byte[] RawLogicalBody);

/// <summary>Current-baseline C456 request field order from native sender 14573E790.</summary>
public static class ItemBuyConfirm456Cn115
{
    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 456
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public const int LogicalLength = 8;

    // 14573E908 serializes u32 then u32. Opcode 456 selects an 8B cipher block.
    // Business meanings and the reply contract remain unassigned.
    public static bool TryRead(ReadOnlySpan<byte> body, out ItemBuyConfirm456Request? request)
    {
        request = null;
        if (body.Length != LogicalLength)
            return false;
        request = new ItemBuyConfirm456Request(BinaryPrimitives.ReadUInt32LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4)), body.Slice(0, LogicalLength).ToArray());
        return true;
    }
}
