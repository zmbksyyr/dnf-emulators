using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>Original player-machine sender 03319fa0, not the C26 NPC sender.</summary>
public static class Cn115ExpertShopDisjointWire
{
    public const ushort OpCode = 235;
    // 235 % 14 == 11: the existing dispatch selects Khazad-like, an eight-byte block cipher.
    public const int CipherBlockLength = 8;
    public const int MaximumEncryptedLength = 520;
    public sealed record Request(ushort Entity, byte Space, ushort[] Slots);

    public static bool TryParse(ReadOnlySpan<byte> plain, out Request request)
    {
        request = null!;
        if (plain.Length < CipherBlockLength || plain.Length > MaximumEncryptedLength || plain.Length % CipherBlockLength != 0)
            return false;
        ushort entity = BinaryPrimitives.ReadUInt16LittleEndian(plain);
        int count = plain[3], end = 4 + count * 2;
        if (entity == 0 || count == 0 || plain.Length != ((end + CipherBlockLength - 1) / CipherBlockLength) * CipherBlockLength
            || plain[end..].IndexOfAnyExcept((byte)0) >= 0)
            return false;
        var seen = new HashSet<ushort>();
        var slots = new ushort[count];
        for (int i = 0; i < count; i++)
        {
            slots[i] = BinaryPrimitives.ReadUInt16LittleEndian(plain[(4 + i * 2)..]);
            if (!seen.Add(slots[i])) return false;
        }
        request = new(entity, plain[2], slots);
        return true;
    }

    public sealed record Reward(ushort Slot, uint Item, uint Quantity);

    /// <summary>Complete native 04fa7c00 success parser, including its paged tail.
    /// Extra is an opaque native WORD. Its business meaning remains unproven.</summary>
    public static byte[] Success(Request request, ushort extra, IReadOnlyList<Reward> rewards,
        uint gold, uint shopEndurance)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(rewards);
        if (request.Entity == 0 || request.Slots is not { Length: >= 1 and <= byte.MaxValue }
            || rewards.Count > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(request));
        var seenSources = new HashSet<ushort>();
        foreach (ushort slot in request.Slots)
            if (!seenSources.Add(slot)) throw new ArgumentException("Repeated source slot", nameof(request));
        var seenRewards = new HashSet<ushort>();
        foreach (Reward reward in rewards)
            if (reward is null || reward.Item == 0 || reward.Quantity == 0 || !seenRewards.Add(reward.Slot))
                throw new ArgumentException("Invalid reward row", nameof(rewards));
        byte[] body = new byte[checked(14 + request.Slots.Length * 2 + rewards.Count * 10)];
        body[0] = 1;
        body[1] = checked((byte)request.Slots.Length);
        int offset = 2;
        foreach (ushort slot in request.Slots)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), slot);
            offset += 2;
        }
        body[offset++] = request.Space;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), extra);
        offset += 2;
        body[offset++] = checked((byte)rewards.Count);
        foreach (Reward reward in rewards)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), reward.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 2), reward.Item);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 6), reward.Quantity);
            offset += 10;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), gold);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 4), shopEndurance);
        return body;
    }

    /// <summary>Native alt/C235 consumes success:u8=0, error:u16=0x13.
    /// 04fa88d9 selects its existing failure UI and reaches the failure cleanup hooks.
    /// Failure has no settlement payload.</summary>
    public static byte[] Failure() => new byte[] { 0, 0x13, 0 };
}
