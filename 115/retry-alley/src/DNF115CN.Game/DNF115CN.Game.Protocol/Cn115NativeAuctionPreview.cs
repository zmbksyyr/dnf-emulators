using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only C182 preview backed by authoritative owned inventory and PVF.</summary>
public static class Cn115NativeAuctionPreview
{
    public static bool TryCreate(Cn115Inventory inventory, Cn115AuctionStore store,
        long account, long character, AuctionPrepareRequestCn115 request, long now,
        out AuctionPrepareResponseCn115? response, out InventoryItemRecord? sourceSnapshot,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(request);
        response = null;
        sourceSnapshot = null;
        if (!request.SupportsOrdinaryPreview(out reason)) return false;
        if (account <= 0 || character <= 0) { reason = "missing auction owner"; return false; }
        // This existing persistence read enforces character/account ownership.
        InventoryItemRecord[] candidates = inventory.PersistenceStore.List(account, character)
            .Where(item => item.Address.Space == request.InventorySpace
                && item.Address.Slot == request.InventorySlot).ToArray();
        if (candidates.Length != 1 || candidates[0].Item != request.ItemId)
        { reason = "owned auction item missing or changed"; return false; }
        InventoryItemRecord source = candidates[0];
        if (!TryValidateSource(inventory, source, out reason)) return false;
        // ConditionalValue and SubtypeScalar are advisory client hints. Their
        // complete subtype semantics are not proved; neither provides quantity,
        // binding state, ownership, market identity or permission to mutate.
        // Even the three property hints are not trusted instead of real state:
        // the real sender emits zeros when its subtype cast does not succeed.
        Cn115AuctionMarketPreview market;
        try { market = store.PreviewNative(source, now, equipment: inventory.Equipment(source.Item) is not null); }
        catch (InvalidDataException ex) { reason = ex.Message; return false; }
        catch (OverflowException) { reason = "auction market exceeds the client numeric range"; return false; }
        response = new AuctionPrepareResponseCn115(0, market.AveragePrice, market.UnitPrices, market.Quantities);
        // Arrays are isolated from this read's mutable persistence objects.
        sourceSnapshot = source with
        {
            State = source.State.ToArray(), Sockets = source.Sockets.ToArray(),
            Auxiliary = source.Auxiliary.ToArray(), Fusion = source.Fusion?.ToArray()
        };
        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// Shared preview/publish admission for the supported subset. Only an
    /// explicit PVF [free] attachment or the pinned single-sale coupon contract
    /// is admitted. Sealing, existing account binding, other limits, expiration,
    /// sockets and other unmapped projections require their own real contract.
    /// The caller must obtain source from owned persistence and use a CAS when
    /// publishing; this pure validator does not grant or reserve inventory.
    /// </summary>
    public static bool TryValidateSource(Cn115Inventory inventory, InventoryItemRecord source, out string reason)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(source);
        reason = "unsupported auction source geometry or attributes";
        if (source.Instance <= 0 || source.Item is 0 or uint.MaxValue
            || source.Address.Space != 0 || source.Address.Slot < 0
            || source.State.Length != 212 || source.Sockets.Length != 0
            || source.Auxiliary.Length != 0 || source.Fusion is { Length: > 0 }
            || source.AvatarSuffix != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item)
            return false;
        PvfContentRecord? equipment = inventory.Equipment(source.Item);
        PvfContentRecord? stackable = inventory.Stackable(source.Item);
        if ((equipment is null) == (stackable is null))
        { reason = "missing or ambiguous real PVF auction item"; return false; }
        PvfContentRecord content = equipment ?? stackable!;
        try
        {
            JsonElement[] attach = Values(content.Sections, "[attach type]");
            bool coupon = source.Item == OneSaleCoupon;
            if (coupon)
            {
                // The pinned CN 490720336 has NO attach type, a one-sale account transition,
                // and an independent intrinsically account-bound equivalent. Fail closed if either drifts.
                if (stackable is null || content.Sections.TryGetProperty("[attach type]", out _)
                    || !CouponPair(inventory, stackable) || source.State.AsSpan(10).IndexOfAnyExcept((byte)0) >= 0)
                { reason = "unverified single-sale voucher or non-plain instance"; return false; }
            }
            else if (attach.Length != 1 || attach[0].ValueKind != JsonValueKind.String
                || attach[0].GetString() != "[free]")
            { reason = "PVF auction attachment is not in the supported free-trade subset"; return false; }
            if ((!coupon && content.Sections.TryGetProperty("[trade limit]", out _))
                || content.Sections.TryGetProperty("[trade only auction]", out _)
                || content.Sections.TryGetProperty("[expiration date]", out _)
                || content.Sections.TryGetProperty("[fatiguetime monthly delete]", out _)
                || (source.State[10] & 31) != 0)
            { reason = "unresolved auction trade restriction or runtime attachment"; return false; }
            uint count = 1;
            if (stackable is not null)
            {
                PvfStackableInventoryRules.Rule rules = PvfStackableInventoryRules.Read(stackable);
                if (rules.AccountCommon || rules.AccountInventory || rules.ExpirationLocal is not null
                    || rules.MonthlyDeletion || rules.Type == "[quest]")
                { reason = "unsupported restricted stackable auction item"; return false; }
                count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (count == 0 || count > int.MaxValue || rules.StackLimit is uint limit && count > limit)
                { reason = "invalid real auction stack count"; return false; }
            }
            // The same exact-client search projection must preserve the source.
            // Equipment's bytes6..9 are not assumed to be a stack count.
            var metadata = new AuctionSearchRowCn115.Metadata(0, 0, new byte[30], 0, new byte[16]);
            if (equipment is not null)
                AuctionSearchRowCn115.BuildEquipmentRow(1, source.Item, 1, -1, 1, source.State, metadata);
            else
                AuctionSearchRowCn115.BuildRow(1, source.Item, count, -1, 1, source.State, metadata);
        }
        catch (InvalidDataException ex) { reason = ex.Message; return false; }
        reason = string.Empty;
        return true;
    }

    internal const uint OneSaleCoupon = 490720336;
    internal const uint BoundCoupon = 490720321;

    private static bool CouponPair(Cn115Inventory inventory, PvfContentRecord original)
    {
        static bool Single(JsonElement[] a, string token) => a.Length == 1 &&
            a[0].ValueKind == JsonValueKind.String && a[0].GetString() == token;
        static bool PlainVoucher(PvfContentRecord definition)
        {
            var rule = PvfStackableInventoryRules.Read(definition);
            return rule.Type == "[material]" && !rule.AccountInventory && !rule.AccountCommon
                && !rule.MonthlyDeletion && rule.ExpirationLocal is null
                && !definition.Sections.TryGetProperty("[trade only auction]", out _)
                && !definition.Sections.TryGetProperty("[expiration date]", out _)
                && Single(Values(definition.Sections, "[action type]"), "[amplify protect equipment]");
        }
        var limit = Values(original.Sections, "[trade limit]");
        return original.Id == OneSaleCoupon && limit.Length == 2 && limit[0].ValueKind == JsonValueKind.Number
            && limit[0].TryGetInt32(out int sales) && sales == 1
            && limit[1].ValueKind == JsonValueKind.String && limit[1].GetString() == "[account]"
            && inventory.Stackable(BoundCoupon) is { } bound && bound.Id == BoundCoupon
            && !bound.Sections.TryGetProperty("[trade limit]", out _)
            && Single(Values(bound.Sections, "[attach type]"), "[account]")
            && PlainVoucher(original) && PlainVoucher(bound);
    }

    // [SERVER_POLICY] Materialize the non-expiring account version only in a buyer's mail.
    // Never mutate the listing, escrow, seller remainder or cancellation/expiry returns.
    internal static MailAttachment ForBuyer(Cn115AuctionListing listing)
    {
        var attachment = listing.ToAttachment();
        if (listing.ItemId != OneSaleCoupon) return attachment;
        byte[] delivered = attachment.State.ToArray();
        if (delivered.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(delivered.AsSpan(2)) != OneSaleCoupon
            || BinaryPrimitives.ReadUInt32LittleEndian(delivered.AsSpan(6)) != listing.Quantity
            || delivered.AsSpan(10).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("Invalid single-sale voucher escrow");
        BinaryPrimitives.WriteUInt32LittleEndian(delivered.AsSpan(2), BoundCoupon);
        return attachment with { Item = BoundCoupon, State = delivered };
    }

    private static JsonElement[] Values(JsonElement sections, string name)
    {
        if (!sections.TryGetProperty(name, out JsonElement groups)) return Array.Empty<JsonElement>();
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0
            || groups[0].ValueKind != JsonValueKind.Array
            || groups.EnumerateArray().Any(group => !JsonElement.DeepEquals(group, groups[0])))
            throw new InvalidDataException("Ambiguous auction PVF section: " + name);
        return groups[0].EnumerateArray().ToArray();
    }
}
