using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Validates the pinned client-owned fortune-coin health effect.</summary>
public static class PvfClientFortuneCoin
{
    public const uint Item = 2600011;
    public const string Path = "stackable/professional/potion/coin_strengthenfortune.stk";
    public const string Sha256 = "4000dc6a35d6967cdeae75ff392fdfb21cb935f68e6cb37418b42ae5b00978bf";

    public static bool Handles(string tag) => tag is "[int data]" or "[expert type]";

    public static bool Validate(PvfContentRecord item)
    {
        if (item.Id != Item) return false;
        if (item.Path != Path || !item.Sha256.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Fortune coin source identity changed");
        var type = Values("[stackable type]");
        var expert = Values("[expert type]");
        var data = Values("[int data]");
        int[] expected = [50, 0, 30, 25, 100];
        if (type.Length != 2 || type[0].GetString() != "[waste]" || !Number(type[1], 0)
            || expert.Length != 1 || expert[0].GetString() != "[alchemist]"
            || data.Length != expected.Length || data.Where((value, index) => !Number(value, expected[index])).Any()
            || !Singleton("[minimum level]", 1) || !Singleton("[cool time]", 10000))
            throw new InvalidDataException("Fortune coin profile changed");
        // The pinned client dispatches item 2600011 to sub_146F86380.
        // Its authored health outcome stays on that client path after an accepted S44.
        // The server commits the owned item, cooldown and successful-use fact atomically.
        return true;

        bool Singleton(string tag, int value)
        {
            var values = Values(tag);
            return values.Length == 1 && Number(values[0], value);
        }
        JsonElement[] Values(string tag)
        {
            if (!item.Sections.TryGetProperty(tag, out var rows) || rows.ValueKind != JsonValueKind.Array
                || rows.GetArrayLength() != 1 || rows[0].ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous fortune coin " + tag);
            return rows[0].EnumerateArray().ToArray();
        }
    }

    private static bool Number(JsonElement value, int expected)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) && number == expected;
}