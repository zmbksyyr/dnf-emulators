using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>Request layout emitted by the pinned CN115 C271 sender at 0x140F2E4E0.</summary>
public static class EmancipateEnchantCn115
{
    public const ushort OpCode = 271;
    public readonly record struct Debit(ushort Slot, uint Amount, uint Item, byte Space = 0);

    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) =>
        frame.Length == 37 && frame[0] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(frame[1..]) == OpCode &&
        BinaryPrimitives.ReadUInt32LittleEndian(frame[3..]) == (uint)frame.Length;

    // Normal conversion: debit consumed stacks only. The source equipment keeps its instance.
    // The replacement is projected separately in the authoritative bag snapshot.
    public static byte[] BookResult(ReadOnlySpan<Debit> costs)
    {
        if (costs.Length is < 2 or > byte.MaxValue) throw new InvalidDataException("C271 cost row count");
        return WriteDebits(costs);
    }

    // Fixed single-input designs keep their equipment instance: only one book leaves the bag.
    public static byte[] FixedPlanResult(Debit book)
    {
        if (book.Space != 0 || book.Amount != 1) throw new InvalidDataException("C271 plan ticket");
        return WriteDebits([book]);
    }

    private static byte[] WriteDebits(ReadOnlySpan<Debit> costs)
    {
        var body = new byte[7 + 11 * costs.Length];
        body[0] = 1;
        body[2] = (byte)costs.Length;
        for (int i = 0; i < costs.Length; i++)
        {
            var cost = costs[i];
            bool validSlot = cost.Space switch
            {
                0 or 36 => cost.Slot >= 2,
                44 => cost.Item == 10415191 && cost.Slot <= 63 && cost.Amount <= 5,
                _ => false
            };
            if (!validSlot || cost.Amount == 0 || cost.Item == 0) throw new InvalidDataException("C271 cost row");
            var row = body.AsSpan(3 + 11 * i, 11);
            row[0] = cost.Space; // 0: character bag; 36: projected shared materials; 44: account inventory.
            BinaryPrimitives.WriteUInt16LittleEndian(row[1..], cost.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(row[3..], cost.Amount);
            BinaryPrimitives.WriteUInt32LittleEndian(row[7..], cost.Item);
        }
        // No optional selection result: use the observed default notification branch.
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(body.Length - 4), uint.MaxValue);
        return body;
    }

    public const int RequestLength = 23;

    // The last fields retain wire names until their business meaning is established.
    public sealed record Request(ushort SourceSlot, uint SourceItem, ushort TargetSlot,
        uint TargetItem, byte Mode, ushort TailWord, uint TailDword, uint TailBuffer);

    public static Request ParseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != RequestLength && body.Length != RequestLength + 1)
        {
            throw new InvalidDataException($"Unsupported C271 request length {body.Length}");
        }
        if (body.Length == RequestLength + 1 && body[RequestLength] != 0)
        {
            throw new InvalidDataException("Nonzero C271 transport padding");
        }
        return new Request(
            BinaryPrimitives.ReadUInt16LittleEndian(body),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8)),
            body[12],
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(13)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(15)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(19)));
    }
}
