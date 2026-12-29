using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

/// <summary>Static current-client contract for the C1844 bundle preview request.</summary>
public sealed record Cn115AuctionBundleBuyRequestCn115(uint SelectedItemId, byte Mode, uint InputA, uint InputB)
{
    public const ushort OpCode = 1844;
    public const int ExactBodyLength = 13;
    public const uint ClientSpendCap = 400_000_000;

    public ulong RequestedProduct => (ulong)InputA * InputB;

    /// <summary>
    /// [SERVER_POLICY] The UI bounds the product of both numeric controls; use that product as
    /// the server-side preview budget. A zero product means the UI left the filter unset.
    /// </summary>
    public long MaximumTotalPrice => RequestedProduct == 0 ? ClientSpendCap : checked((long)RequestedProduct);

    public static bool TryParse(ReadOnlySpan<byte> body, out Cn115AuctionBundleBuyRequestCn115? request, out string error)
    {
        request = null;
        error = "invalid C1844 geometry";
        if (!DNF115CN.Protocol.Game.RawTransfer1844Cn115.TryRead(body, out var raw) || raw is null)
            return false;
        uint itemId = raw.Raw0;
        byte mode = raw.Raw4;
        uint inputA = raw.Raw5;
        uint inputB = raw.Raw9;
        ulong product = (ulong)inputA * inputB;
        if (itemId is 0 or uint.MaxValue)
        {
            error = "invalid selected item";
            return false;
        }
        if (product > ClientSpendCap)
        {
            error = "C1844 numeric-control product exceeds the current-client cap";
            return false;
        }

        request = new Cn115AuctionBundleBuyRequestCn115(itemId, mode, inputA, inputB);
        error = string.Empty;
        return true;
    }
}

/// <summary>Current-CN C1844 response projections; unmapped row/tail semantics are explicit server policy.</summary>
public static class Cn115AuctionBundleWireCn115
{
    public const int RecordSize = 32;
    public const int MaximumRows = 60;
    public const int CategoryZeroErrorBodySize = 25;

    /// <summary>The category-zero C1844 client reader consumes a fixed 25-byte error context.</summary>
    public static byte[] BuildErrorContext() => new byte[CategoryZeroErrorBodySize];

    /// <summary>
    /// Category-one body: selected-item correlation u32, u8 row count, 32-byte rows, then two
    /// echoed u32 controls. Row +4/+8 are the two values rendered by the current client result
    /// consumer; remaining fields carry the server-owned listing identity/metadata under policy.
    /// </summary>
    public static byte[] BuildSuccess(Cn115AuctionBundleBuyRequestCn115 request,
        PvfAuctionBundleCatalog.Bundle bundle, IReadOnlyList<Cn115AuctionListing> listings)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(listings);
        if (listings.Count > MaximumRows)
            throw new InvalidDataException("C1844 bundle result exceeds the current client row window");

        byte[] body = new byte[checked(13 + listings.Count * RecordSize)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, request.SelectedItemId);
        body[4] = checked((byte)listings.Count);
        for (int i = 0; i < listings.Count; i++)
        {
            Cn115AuctionListing listing = listings[i] ?? throw new InvalidDataException("Null C1844 listing");
            if (!bundle.ItemIds.Contains(listing.ItemId) || listing.ListingId <= 0 || listing.Quantity == 0
                || listing.UnitPrice < 0 || listing.UnitPrice > uint.MaxValue
                || listing.TotalPrice < 0 || listing.TotalPrice > uint.MaxValue)
                throw new InvalidDataException("C1844 listing cannot be represented by the bounded bundle row");

            Span<byte> row = body.AsSpan(5 + i * RecordSize, RecordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(row, listing.ItemId);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..], listing.Quantity);
            BinaryPrimitives.WriteUInt32LittleEndian(row[8..], (uint)listing.UnitPrice);
            BinaryPrimitives.WriteUInt32LittleEndian(row[12..], (uint)listing.TotalPrice);
            BinaryPrimitives.WriteInt64LittleEndian(row[16..], listing.ListingId);
            BinaryPrimitives.WriteUInt32LittleEndian(row[24..], bundle.GroupId);
            row[28] = request.Mode;
            // Bytes 29..31 stay zero until the current client assigns a semantic consumer.
        }

        int tail = 5 + listings.Count * RecordSize;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tail), request.InputA);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(tail + 4), request.InputB);
        return body;
    }
}
