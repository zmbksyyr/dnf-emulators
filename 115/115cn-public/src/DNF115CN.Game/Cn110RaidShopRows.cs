#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public static class Cn110RaidShopRows
{
    public static bool RestrictedShelf(string path) => path is
        "itemshop/raidshop_luke.shp" or "itemshop/raidshop_fiendwar.shp" or
        "itemshop/raidshop_trophy2.shp" or "itemshop/raidshop_siroco.shp" or
        "itemshop/raidshop_ozma.shp" or "itemshop/100000692_machinerevolution_shop.shp" or
        "itemshop/100000844_asrahan_shop.shp";

    // The client has two encodings of these lists. Some contain shelf rows,
    // others item IDs. Suppress either match until its delivery flags are known.
    public static bool Read(JsonElement tokens, out JsonElement result, out HashSet<uint> blocked)
    {
        result = tokens;
        blocked = new();
        var seen = new HashSet<string>();
        var filtered = new List<JsonElement>();
        bool inItem = false;
        for (int i = 0; i < tokens.GetArrayLength(); i++)
        {
            var t = tokens[i];
            string? tag = Tag(t);
            if (tag == "[item]") inItem = true;
            if (tag == "[/item]") inItem = false;
            if (tag is not ("[not trade items]" or "[not refundable items]"))
            {
                filtered.Add(t);
                continue;
            }
            if (inItem || !seen.Add(tag)) return false;
            string end = "[/" + tag.Substring(1);
            var entries = new HashSet<uint>();
            while (++i < tokens.GetArrayLength() && Tag(tokens[i]) != end)
            {
                if (!Uint(tokens[i], out uint id) || !entries.Add(id)) return false;
            }
            if (i == tokens.GetArrayLength()) return false;
            blocked.UnionWith(entries);
        }
        if (inItem || seen.Count == 0) return false;
        result = JsonSerializer.SerializeToElement(filtered);
        return true;
    }

    public static JsonElement Banner(JsonElement tokens)
    {
        // Only the observed shop header: [banner img], string .img path, uint frame.
        // Other tags still pass through the regular catalog validation.
        if (tokens.GetArrayLength() < 8 || Tag(tokens[0]) != "[NPC]" ||
            Tag(tokens[2]) != "[type]" || Tag(tokens[4]) != "[banner img]") return tokens;
        var path = tokens[5];
        if (!Kind(path, 6) || path[1].ValueKind != JsonValueKind.String ||
            path[1].GetString()?.EndsWith(".img", StringComparison.OrdinalIgnoreCase) != true ||
            !Uint(tokens[6], out _) || Tag(tokens[7]) == null) return tokens;
        return JsonSerializer.SerializeToElement(tokens.EnumerateArray().Where((_, i) => i < 4 || i > 6));
    }

    static bool Kind(JsonElement token, int kind) => token.ValueKind == JsonValueKind.Array &&
        token.GetArrayLength() == 2 && token[0].ValueKind == JsonValueKind.Number &&
        token[0].TryGetInt32(out int actual) && actual == kind;
    static string? Tag(JsonElement token) => Kind(token, 3) && token[1].ValueKind == JsonValueKind.String
        ? token[1].GetString() : null;
    static bool Uint(JsonElement token, out uint value)
    {
        value = 0;
        return Kind(token, 0) && token[1].ValueKind == JsonValueKind.Number && token[1].TryGetUInt32(out value);
    }
}
