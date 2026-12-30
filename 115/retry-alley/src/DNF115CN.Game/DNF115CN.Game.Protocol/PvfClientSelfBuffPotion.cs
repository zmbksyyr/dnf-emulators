using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Only the pinned self-superarmor consumable may use this client-effect path.</summary>
public static class PvfClientSelfBuffPotion
{
    public const uint Item = 2600022;
    public const string Path = "stackable/professional/potion/ptn_superarmor.stk";
    public const string Sha256 = "5656301ac9dabd1b4d77b6ba93744438b0795f3b77b4ad5671d1eda82d6f04e4";

    public static bool Handles(string tag)
        => tag is "[buff]" or "[expert type]" or "[inventory quick slot auto use]";

    public static bool Validate(PvfContentRecord item)
    {
        if (item.Id != Item) return false;
        if (item.Path != Path || !item.Sha256.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Self-buff source identity changed");
        var type = Values("[stackable type]");
        var buff = Values("[buff]");
        var expert = Values("[expert type]");
        if (type.Length != 2 || type[0].GetString() != "[waste]" || !Number(type[1], 0)
            || buff.Length != 4 || buff[0].GetString() != "superarmor" || !Number(buff[1], 30000)
            || buff[2].GetString() != "myself" || !Number(buff[3], 5)
            || expert.Length != 1 || expert[0].GetString() != "[alchemist]"
            || Values("[inventory quick slot auto use]").Length != 0
            || !Singleton("[minimum level]", 1) || !Singleton("[cool time]", 60000)
            || !Singleton("[cooltime group]", 15))
            throw new InvalidDataException("Unsupported self-buff lifecycle");
        // The client applies its authored effect after S44 accepts the owned source.
        // There is no effect-maintenance tag in this profile, so no relog-retention claim.
        return true;

        bool Singleton(string tag, int value)
        {
            var tokens = Values(tag);
            return tokens.Length == 1 && Number(tokens[0], value);
        }
        JsonElement[] Values(string tag)
        {
            if (!item.Sections.TryGetProperty(tag, out var rows) || rows.ValueKind != JsonValueKind.Array
                || rows.GetArrayLength() != 1 || rows[0].ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Ambiguous self-buff " + tag);
            return rows[0].EnumerateArray().ToArray();
        }
    }

    private static bool Number(JsonElement value, int expected)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) && number == expected;
}
