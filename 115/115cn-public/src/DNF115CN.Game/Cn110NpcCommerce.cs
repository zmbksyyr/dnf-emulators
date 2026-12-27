#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Reconstructed from CN110 RVA13aaf20 and14f0f20; no client/protocol changes.
public static class Cn110NpcCommerce
{
    public static bool Category(string? value) => value is "basic job" or "expert job" or "expert job non filter";

    // Native parser accepts exactly this four-token display toggle. Unknown toggles
    // remain in the token stream and are rejected by the existing catalog parser.
    public static JsonElement CatalogTokens(JsonElement tokens)
    {
        var result = new List<JsonElement>();
        int length = tokens.GetArrayLength();
        for (int i = 0; i < length; i++)
        {
            if (i + 3 < length && Tag(tokens[i], "[use toggle]") && Tag(tokens[i + 1], "[expert job level]") &&
                tokens[i + 2].GetArrayLength() == 2 && tokens[i + 2][0].GetInt32() == 0 &&
                tokens[i + 2][1].ValueKind == JsonValueKind.Number && tokens[i + 2][1].TryGetInt32(out _) &&
                Tag(tokens[i + 3], "[/use toggle]"))
            { i += 3; continue; }
            result.Add(tokens[i]);
        }
        return result.Count == length ? tokens : JsonSerializer.SerializeToElement(result);
    }

    static bool Tag(JsonElement token, string name) => token.ValueKind == JsonValueKind.Array &&
        token.GetArrayLength() == 2 && token[0].ValueKind == JsonValueKind.Number && token[0].TryGetInt32(out int kind) &&
        kind == 3 && token[1].ValueKind == JsonValueKind.String && token[1].GetString() == name;

    public static void ValidatePurchaseLevel(PvfContentRecord item, int characterLevel)
    {
        var values = Cn110ConsumableCompatibility.Values(item, "[purchase minimum level]");
        if (values == null) return;
        if (values.Length != 1 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetUInt32(out uint minimum))
            throw new InvalidDataException("Invalid item purchase minimum level");
        if (characterLevel < minimum) throw new InvalidDataException("Character does not meet the item purchase level");
    }
}
