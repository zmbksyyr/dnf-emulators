using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Current-PVF bundle membership for the C1844 AuctionBundleBuyWindow flow.</summary>
public sealed class PvfAuctionBundleCatalog
{
    public const string TablePath = "etc/auctionbundleinfo.etc";
    public const string PinnedFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";

    public sealed record Bundle(uint GroupId, IReadOnlyList<uint> ItemIds);

    private readonly IReadOnlyDictionary<uint, Bundle> byItem;

    public string Fingerprint { get; }
    public int GroupCount { get; }
    public int ItemCount { get; }

    public PvfAuctionBundleCatalog(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Fingerprint = source.Fingerprint;
        if (!string.Equals(Fingerprint, PinnedFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Auction bundle PVF fingerprint mismatch: expected {PinnedFingerprint}, got {Fingerprint}");

        IReadOnlyList<PvfToken> tokens = source.Read(TablePath);
        if (tokens.Count != 776
            || !string.Equals(tokens[0].Text, "[bundle index group]", StringComparison.Ordinal)
            || !string.Equals(tokens[tokens.Count - 1].Text, "[/bundle index group]", StringComparison.Ordinal))
            throw new InvalidDataException("Current auctionbundleinfo.etc section geometry changed");

        SortedDictionary<uint, List<uint>> groups = new();
        Dictionary<uint, uint> itemGroups = new();
        for (int i = 1; i < tokens.Count - 1; i += 2)
        {
            PvfToken itemToken = tokens[i];
            PvfToken groupToken = tokens[i + 1];
            if (!itemToken.IsInteger || !groupToken.IsInteger || itemToken.Bits <= 0 || groupToken.Bits <= 0)
                throw new InvalidDataException($"Current auction bundle token pair {i} is invalid");
            uint itemId = checked((uint)itemToken.Bits);
            uint groupId = checked((uint)groupToken.Bits);
            if (groupId > 136 || !itemGroups.TryAdd(itemId, groupId))
                throw new InvalidDataException($"Duplicate item or invalid group in current auction bundle map: item={itemId}, group={groupId}");
            if (!groups.TryGetValue(groupId, out List<uint>? members))
                groups[groupId] = members = new List<uint>();
            members.Add(itemId);
        }

        uint[] expectedGroups = Enumerable.Range(1, 136).Select(static id => (uint)id).ToArray();
        if (itemGroups.Count != 387 || !groups.Keys.SequenceEqual(expectedGroups)
            || groups.Values.Any(static members => members.Count is < 2 or > 7))
            throw new InvalidDataException("Current auction bundle map counts or membership bounds changed");

        Dictionary<uint, Bundle> result = new();
        foreach (var pair in groups)
        {
            Bundle bundle = new(pair.Key, pair.Value.ToArray());
            foreach (uint itemId in bundle.ItemIds)
                result.Add(itemId, bundle);
        }
        byItem = result;
        GroupCount = groups.Count;
        ItemCount = itemGroups.Count;
    }

    public bool TryGetBundle(uint itemId, out Bundle? bundle) => byItem.TryGetValue(itemId, out bundle);
}
