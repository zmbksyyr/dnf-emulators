#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using DNF115CN.Persistence;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ItemBulk
{
    // Native dictionary initialization at 11f8941/11f8961.
    internal static string? CalendarWindow(int id) => id switch
    {
        662 => "boost up mode calendar/0/0",
        2833 => "wondering band town event cal window/0/0",
        _ => null
    };

    // CN110 c57755 tests the decoded C507 action against 0x3a.
    internal const uint FatigueAction = 58;

    // CN110 12ad5c0. Preserve authored names, including untranslated ordinary text.
    private static bool InternalCreatureName(string name)
    {
        if (name.StartsWith('<') && name.EndsWith('>') && name.Contains("::", StringComparison.Ordinal))
            return true;
        return name.StartsWith("name_", StringComparison.Ordinal) && name.Length > 5 &&
            name.AsSpan(5).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    internal static string CreatureName(string species, JsonElement equipment, Func<string, string> expand)
    {
        if (!InternalCreatureName(species) || !equipment.TryGetProperty("[name]", out var names) ||
            names.ValueKind != JsonValueKind.Array || names.GetArrayLength() == 0 ||
            names[0].ValueKind != JsonValueKind.Array || names[0].GetArrayLength() == 0 ||
            names[0][0].ValueKind != JsonValueKind.String) return species;
        string fallback = expand(names[0][0].GetString()!);
        return string.IsNullOrWhiteSpace(fallback) || InternalCreatureName(fallback) ? species : fallback;
    }

    // Only this PVF shelf accepts the three material-only rows marked nontradable.
    // Unlisted rows in a not-refundable section occur in the shipped shelf.
    internal static JsonElement PreyWaitTokens(JsonElement tokens, out HashSet<uint> boundRows)
    {
        boundRows = new();
        var filtered = new List<JsonElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < tokens.GetArrayLength(); i++)
        {
            var t = tokens[i];
            string? tag = t[0].GetInt32() == 3 ? t[1].GetString() : null;
            if (tag is not ("[not trade items]" or "[not refundable items]"))
            {
                filtered.Add(t);
                continue;
            }
            if (!seen.Add(tag)) return tokens;
            var values = new HashSet<uint>();
            string end = "[/" + tag.Substring(1);
            while (++i < tokens.GetArrayLength() && tokens[i][0].GetInt32() == 0)
            {
                if (!tokens[i][1].TryGetUInt32(out uint row) || !values.Add(row)) return tokens;
            }
            if (i >= tokens.GetArrayLength() || tokens[i][0].GetInt32() != 3 ||
                tokens[i][1].GetString() != end) return tokens;
            if (tag == "[not trade items]") boundRows = values;
        }
        return JsonSerializer.SerializeToElement(filtered);
    }

    internal static void ValidateBoundShelf(PvfNpcShopCatalog.Offer offer, PvfContentRecord item)
    {
        if (!offer.RequiresBoundMaterialItem) return;
        var attach = PvfUpgradeTicket.Values(item, "[attach type]");
        var kind = PvfUpgradeTicket.Values(item, "[stackable type]");
        if (offer.Item != item.Id || offer.Amount != 1 || offer.Materials != null ||
            attach.Length != 1 || attach[0].ValueKind != JsonValueKind.String || attach[0].GetString() != "[trade]" ||
            kind.Length != 2 || kind[0].ValueKind != JsonValueKind.String ||
            kind[0].GetString() is not ("[material]" or "[booster]" or "[booster selection]") ||
            item.Sections.TryGetProperty("[trade limit]", out _) ||
            Cn115NpcPurchase.MaterialCosts(item, 1, purchaseLimitHandled: true) == null)
            throw new InvalidDataException("Invalid Prey waiting-room item or material price");
    }

    // Raid purchases must match the exact shop, NPC, row and item from the PVF.
    internal static Dictionary<uint, uint>? ShopRows(JsonElement tokens, HashSet<uint> items)
    {
        // 13b2d20 selects remote shops by this kind-3 marker; ordinary shops
        // must not acquire a remote purchase entry just because they have rows.
        if (!tokens.EnumerateArray().Any(t => t[0].GetInt32() == 3 &&
            t[1].GetString() == "[ignore verification of the area]")) return null;
        var rows = new Dictionary<uint, uint>();
        for (int i = 0; i < tokens.GetArrayLength(); i++)
        {
            if (tokens[i][0].GetInt32() != 3 || tokens[i][1].GetString() != "[item]") continue;
            if (i + 3 >= tokens.GetArrayLength() || tokens[i + 1][0].GetInt32() != 0 ||
                !tokens[i + 1][1].TryGetUInt32(out uint row) ||
                tokens[i + 2][0].GetInt32() != 3 || tokens[i + 2][1].GetString() != "[index]" ||
                tokens[i + 3][0].GetInt32() != 0 || !tokens[i + 3][1].TryGetUInt32(out uint item) ||
                !items.Contains(item) || !rows.TryAdd(row, item)) return null;
        }
        return rows.Count > 0 && items.SetEquals(rows.Values) ? rows : null;
    }
}
