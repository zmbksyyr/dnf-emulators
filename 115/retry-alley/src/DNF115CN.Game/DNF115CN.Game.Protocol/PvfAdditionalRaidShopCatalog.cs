#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Joins channel shop groups to the plain, explicitly owned raid shop scripts.</summary>
public sealed class PvfAdditionalRaidShopCatalog
{
    public const string Path = "etc/additionalraidreward.ctp";
    private readonly Dictionary<uint, (uint Npc, int Channel)> bindings = new();
    private readonly Func<long, PvfContentRecord?> stackable;

    public PvfAdditionalRaidShopCatalog(Func<string, PvfCompiledTable> read, Func<long, PvfContentRecord?> stackable)
    {
        this.stackable = stackable ?? throw new ArgumentNullException(nameof(stackable));
        PvfCompiledTable table = read(Path);
        if (!string.Equals(table.Path, Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected additional raid reward source");
        var records = table.Records;
        var roots = records.Where(r => r.Parent == -1 && r.Name == "[shop list]").ToArray();
        if (roots.Length != 1 || records.Select(r => r.Index).Distinct().Count() != records.Length)
            throw new InvalidDataException("Invalid additional raid shop list");
        var children = records.ToLookup(r => r.Parent);
        var seen = new HashSet<uint>();
        foreach (var group in children[roots[0].Index].Where(r => r.Name == "[shop]"))
        {
            var fields = children[group.Index].ToLookup(r => r.Name);
            uint Scalar(string key)
            {
                var values = fields[key].ToArray();
                if (values.Length != 1 || values[0].Cells.Length != 1 || values[0].Cells[0] is not {Tag: 4, Number: double n}
                    || !double.IsFinite(n) || n < 1 || n >= uint.MaxValue || n != Math.Truncate(n))
                    throw new InvalidDataException("Invalid raid shop field " + key);
                return (uint)n;
            }
            uint shop = Scalar("[item shop]");
            if (!seen.Add(shop))
            {
                bindings.Remove(shop);
                continue;
            }
            if (fields.Contains("[custom type]") || !fields.Contains("[channel type]")) continue;
            bindings.Add(shop, (Scalar("[npc index]"), checked((int)Scalar("[channel type]"))));
        }
    }

    internal int? ChannelFor(uint shop, uint npc)
        => bindings.TryGetValue(shop, out var binding) && binding.Npc == npc
            ? binding.Channel : null;

    internal sealed record Shop(uint Npc, int Channel, Dictionary<uint, PvfNpcShopCatalog.Offer> Rows);

    // Keep the general shop tag whitelist unchanged. Only admit the simple two-level
    // tab/list grammar. Restricted rows, replacement quotas and special rows stay closed.
    internal Shop? ReadShop(uint shop, JsonElement tokens)
    {
        if (!bindings.TryGetValue(shop, out var binding)) return null;
        var data = tokens.EnumerateArray().ToArray();
        int i = 0;
        bool At(int kind) => i < data.Length && data[i].ValueKind == JsonValueKind.Array && data[i].GetArrayLength() == 2
            && data[i][0].ValueKind == JsonValueKind.Number && data[i][0].TryGetInt32(out int code) && code == kind;
        bool Text(int kind, string? expected = null)
        {
            if (!At(kind) || data[i][1].ValueKind != JsonValueKind.String ||
                (expected != null && !data[i][1].ValueEquals(expected))) return false;
            i++;
            return true;
        }
        bool Tag(string name) => Text(3, name);
        bool Number(out uint value)
        {
            value = 0;
            if (!At(0) || data[i][1].ValueKind != JsonValueKind.Number || !data[i][1].TryGetUInt32(out value) || value == uint.MaxValue) return false;
            i++;
            return true;
        }
        bool explicitNpc = Tag("[NPC]");
        if (explicitNpc && (!Number(out uint npc) || npc != binding.Npc)) return null;
        if (!Tag("[type]")) return null;
        bool ctpOwned = !explicitNpc;
        // The plain ETC scripts omit their owner. The current channel shop table
        // supplies that owner; an explicit script owner still has to agree.
        if (!Text(6, ctpOwned ? "[etc shop]" : "[weapon shop]") || !Tag("[sell info]")) return null;
        bool basicJobCategory = Tag("[use category]");
        if (basicJobCategory && (!explicitNpc || !Text(6, "basic job"))) return null;
        bool restrictedListing = ctpOwned || basicJobCategory;
        var rows = new Dictionary<uint, uint>();
        var items = new HashSet<uint>();
        while (Tag("[tab]"))
        {
            if (!Text(8) || !Tag("[sell item list]")) return null;
            while (Tag("[item]"))
            {
                if (!Number(out uint row) || !Tag("[index]") || !Number(out uint item) || item == 0 || !Tag("[/item]")
                    || !rows.TryAdd(row, item) || !items.Add(item)) return null;
            }
            if (!Tag("[/sell item list]") || !Tag("[/tab]")) return null;
        }
        if (rows.Count == 0) return null;
        // These sections use both small numbers and item IDs across the current
        // scripts. Keep either match unavailable until the namespace is proven.
        var exclusions = new HashSet<uint>();
        if (restrictedListing && Tag("[not trade items]"))
        {
            var nonTrade = new HashSet<uint>();
            while (Number(out uint code))
                if (!nonTrade.Add(code)) return null;
            if (nonTrade.Count == 0 || !Tag("[/not trade items]")) return null;
            exclusions.UnionWith(nonTrade);
        }
        if (!Tag("[not refundable items]")) return null;
        var nonRefundable = new HashSet<uint>();
        while (Number(out uint code))
            if (!nonRefundable.Add(code) || (!restrictedListing && (rows.ContainsKey(code) || items.Contains(code)))) return null;
        if (nonRefundable.Count == 0 || !Tag("[/not refundable items]")) return null;
        exclusions.UnionWith(nonRefundable);
        Tag("[do not parsing for route usage file db]");
        if (!Tag("[/sell info]")) return null;
        if (ctpOwned && (!Tag("[message]") || !Text(8))) return null;
        if (basicJobCategory && !Tag("[message]")) return null;
        if (!Tag("[ignore verification of the area]") || i != data.Length) return null;

        var offers = new Dictionary<uint, PvfNpcShopCatalog.Offer>();
        foreach (var (row, id) in rows)
        {
            // Leave overlapping restriction codes unavailable until their
            // refund namespace and transaction rules have independent proof.
            if (restrictedListing && (exclusions.Contains(row) || exclusions.Contains(id))) continue;
            PvfContentRecord? item = stackable(id);
            if (item == null || item.Id != id || item.Sections.TryGetProperty("[refund purchase item]", out _)) continue;
            // Payment and quota checks are performed by Cn115NpcPurchase.Plan.
            // This path only supports a material cost and no distinct alternative.
            if (!item.Sections.TryGetProperty("[need material]", out _)) continue;
            if (item.Sections.TryGetProperty("[alternative materials]", out _))
            {
                var alternative = PvfNpcShopCatalog.FindRootIntegers(item, "[alternative materials]");
                var price = PvfNpcShopCatalog.FindRootIntegers(item, "[need material]");
                if (alternative is not [var material] || price is not [var required, > 0] || required != material) continue;
            }
            offers.Add(row, new PvfNpcShopCatalog.Offer(id, 1, null));
        }
        return offers.Count == 0 ? null : new Shop(binding.Npc, binding.Channel, offers);
    }
}
