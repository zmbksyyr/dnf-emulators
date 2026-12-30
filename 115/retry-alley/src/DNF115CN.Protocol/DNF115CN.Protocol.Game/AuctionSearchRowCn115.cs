// Fixed-client row projection; unsupported nonzero attributes are rejected.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class AuctionSearchRowCn115
{
    public const int RowSize = 258;
    public const int ItemOffset = 22;
    public const int ItemSize = 186;

    // Semantic meaning of these selectors/tails is not yet established.
    // They are explicit inputs, never inferred from a server-side DTO name.
    public sealed record Metadata(byte RegionStringSelector, byte MemberFlag,
        byte[] OptionPairs30, uint ItemMetadata238, byte[] Tail16);

    // Mapped through the SAME property offsets in exact-client constructors
    // 1430f1120 (212 input) and 1430f0a60 (186 input).
    private static readonly (int Source, int Target, int Size)[] Ranges =
    {
        (13, 0, 1), (2, 2, 4), (10, 6, 1), (6, 7, 4),
        (11, 11, 2), (14, 13, 4), (19, 17, 3), (56, 33, 4),
        (87, 59, 1), (18, 65, 1), (88, 67, 1), (97, 70, 4),
        (114, 82, 5), (120, 88, 4), (128, 92, 16), (144, 112, 4),
        (154, 123, 32), (187, 155, 1), (192, 160, 4),
        (202, 164, 1), (197, 165, 1), (203, 171, 9)
    };

    // Fail closed for unmapped attributes instead of dropping owned state.
    // In particular, chronicles and some avatar/equipment extensions
    // are NOT supported by this minimal candidate projection.
    private static readonly (int Start, int Size)[] Unmapped =
    {
        (22, 34), (60, 11), (89, 8), (101, 9), (119, 1), (124, 4),
        (148, 6), (186, 1), (188, 4), (196, 1), (198, 4)
    };

    public static byte[] BuildRow(ulong listingKey, uint itemId, uint quantity,
        int currentBid, int totalBuyout, ReadOnlySpan<byte> core212, Metadata metadata)
        => BuildRow(listingKey, itemId, quantity, currentBid, totalBuyout, core212, metadata, equipment: false);

    // The caller must resolve the equipment type from authoritative PVF. Its
    // scalar at6 is quality, and must never be replaced with listing quantity.
    public static byte[] BuildEquipmentRow(ulong listingKey, uint itemId, uint quantity,
        int currentBid, int totalBuyout, ReadOnlySpan<byte> core212, Metadata metadata)
        => BuildRow(listingKey, itemId, quantity, currentBid, totalBuyout, core212, metadata, equipment: true);

    private static byte[] BuildRow(ulong listingKey, uint itemId, uint quantity,
        int currentBid, int totalBuyout, ReadOnlySpan<byte> core212, Metadata metadata, bool equipment)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (listingKey == 0 || itemId == 0 || quantity == 0 || quantity > int.MaxValue
            || currentBid < -1 || totalBuyout < -1 || totalBuyout == 0
            || core212.Length != 212 || metadata.OptionPairs30?.Length != 30
            || metadata.Tail16?.Length != 16)
            throw new InvalidDataException("Invalid auction row geometry or value");
        if (BinaryPrimitives.ReadUInt32LittleEndian(core212.Slice(2)) != itemId
            || (equipment ? quantity != 1 : BinaryPrimitives.ReadUInt32LittleEndian(core212.Slice(6)) != quantity))
            throw new InvalidDataException("Listing identity disagrees with inventory state");
        if (core212[87] > 31 || core212[88] > 127)
            throw new InvalidDataException("Auction projection cannot preserve signed attribute");
        foreach (var range in Unmapped)
            if (core212.Slice(range.Start, range.Size).IndexOfAnyExcept((byte)0) >= 0)
                throw new InvalidDataException("Auction projection has unmapped nonzero attributes");
        byte[]? seals = equipment ? ProjectEquipmentSeals(core212) : null;
        if (!equipment && core212.Slice(71, 16).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Stackable has unsupported equipment seal attributes");

        byte[] row = new byte[RowSize];
        BinaryPrimitives.WriteUInt64LittleEndian(row, listingKey);
        row[8] = metadata.RegionStringSelector;
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(9), currentBid);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(13), totalBuyout);
        // Widget 1414ed620 explicitly overlays this common property +1c.
        core212.Slice(110, 4).CopyTo(row.AsSpan(17));
        row[21] = metadata.MemberFlag;
        foreach (var range in Ranges)
            core212.Slice(range.Source, range.Size).CopyTo(row.AsSpan(ItemOffset + range.Target));
        seals?.CopyTo(row, ItemOffset + 45);
        // Widget1414ed620 forwards item+66 through1436a7ac0. The raw212
        // parser establishes manager+61=255, independent of source state.
        if (equipment) row[ItemOffset + 66] = 255;
        metadata.OptionPairs30.CopyTo(row, 208);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(238), metadata.ItemMetadata238);
        metadata.Tail16.CopyTo(row, 242);
        return row;
    }

    // Exact-client 1436a73f0(raw212) and 1436a7260(compact14), with
    // real 143704680/143705100/147d4d1f0 helpers. Only equivalent states
    // are admitted; unknown combinations are not silently dropped.
    private static byte[] ProjectEquipmentSeals(ReadOnlySpan<byte> core)
    {
        if (core[71] > 1) throw new InvalidDataException("Unsupported equipment seal selector");
        byte[] compact = new byte[14];
        for (int i = 0; i < 3; i++)
        {
            byte type = core[72 + i], first = core[75 + i], second = core[78 + i];
            if (type == 0 && (first != 0 || second != 0))
                throw new InvalidDataException("Inactive equipment seal has nonzero values");
            compact[i * 3] = type;
            compact[i * 3 + 1] = first;
            compact[i * 3 + 2] = second;
        }
        if (core[71] == 0)
        {
            if (core.Slice(81, 6).IndexOfAnyExcept((byte)0) >= 0)
                throw new InvalidDataException("Inactive equipment seal extension has nonzero attributes");
        }
        else
        {
            compact[9] = core[81];
            if (core[82] == 255)
            {
                if (core.Slice(83, 4).IndexOfAnyExcept((byte)0) >= 0)
                    throw new InvalidDataException("Inactive equipment extra seal has nonzero attributes");
            }
            else
            {
                if (core[82] >= 3 || core[84] == 0 || (core[83] & 3) != core[82])
                    throw new InvalidDataException("Equipment extra seal selectors cannot be preserved");
                core.Slice(84, 3).CopyTo(compact.AsSpan(10));
                compact[13] = core[83];
            }
        }
        return compact;
    }

    // Payload consumed AFTER the dispatcher-provided success envelope.
    // Parent owner supplies the verified C1 envelope and packet encryption.
    public static byte[] BuildPayload(byte viewKind, int total, IReadOnlyList<byte[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (total < rows.Count || rows.Count > 60)
            throw new InvalidDataException("Invalid auction result count");
        byte[] body = new byte[checked(7 + RowSize * rows.Count)];
        body[0] = viewKind;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), total);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5), (ushort)rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i]?.Length != RowSize) throw new InvalidDataException("Invalid auction row length");
            rows[i].CopyTo(body, 7 + i * RowSize);
        }
        return body;
    }
}
