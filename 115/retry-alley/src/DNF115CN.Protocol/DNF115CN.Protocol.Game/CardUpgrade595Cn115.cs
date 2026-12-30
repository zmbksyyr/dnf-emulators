#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public sealed record CardUpgrade595Request(ushort TargetWord, ushort[] MaterialWords, byte[] RawLogicalBody)
{
    public int Count => MaterialWords.Length;
    public ushort TargetSlot => TargetWord;
    public ReadOnlySpan<ushort> MaterialSlots => MaterialWords;
}

/// <summary>Current-baseline C595 counted request from native senders 145F3B4E0 and 145F42680.</summary>
public static class CardUpgrade595Cn115
{
    public const ushort OpCode = 595;

    /// <summary>Success prefix and native 145F2F610 outcome/item/tier/previous-tier/result-index fields.</summary>
    public static byte[] Success(uint item, byte tier, byte previousTier, ushort slot)
    {
        byte[] body = new byte[12];
        body[0] = 1;
        body[1] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), item);
        body[6] = tier;
        body[7] = previousTier;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), slot);
        return body;
    }

    // 0x13 is explicitly consumed by both current UI failure switches.
    public static byte[] Failure() => new byte[] { 0, 0x13, 0 };

    /// <summary>Validate the pinned request transport geometry before interpreting its body.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => (frame.Length == 21 || frame.Length == 29)
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == 595
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    // Native 145F37760 stores the inventory index selected by 145F2FD30 at window+1876+4*i.
    // Both pinned senders serialize ordinary-space zero, inventory index and counted material indices.
    // Business restrictions and settlement are validated separately.
    public static bool TryRead(ReadOnlySpan<byte> body, out CardUpgrade595Request? request)
    {
        request = null;
        if (body.Length < 4 || body[0] != 0 || body[3] < 1 || body[3] > 4)
            return false;
        int count = body[3];
        int logicalLength = 4 + 3 * count;
        int paddedLength = (logicalLength + 7) / 8 * 8;
        if (body.Length != logicalLength && body.Length != paddedLength)
            return false;
        for (int i = logicalLength; i < body.Length; i++)
            if (body[i] != 0) return false;
        var words = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 4 + 3 * i;
            if (body[offset] != 0) return false;
            words[i] = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(offset + 1, 2));
        }
        request = new CardUpgrade595Request(BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1, 2)),
            words, body.Slice(0, logicalLength).ToArray());
        return true;
    }
}
