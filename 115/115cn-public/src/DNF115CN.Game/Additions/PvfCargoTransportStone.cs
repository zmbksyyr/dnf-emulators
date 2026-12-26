#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF rule parser and target validator for <c>[cargo transport stone]</c> (<c>action=62</c>),
/// covering all 199 listed stones in CN115 PVF (including all 53 115-era stones across all 43 rule indices).
/// </summary>
public static class PvfCargoTransportStone
{
    public const string ActionToken = "[cargo transport stone]";

    public const uint ActionId = 62;

    public const string UnserviceableContentToken = "cargo transport stone unserviceability";

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]",
        "[action usable place]",
        "[Rarity possible explain]",
        "[able expire by em]",
        "[explain alpha]",
        "[hide booster info]",
        "[icon marks]",
        "[impossible contents]",
        "[item category]",
        "[mileage item version]",
        "[move to usable place seria room]",
        "[need material]",
        "[purchase limit]",
        "[usable expired item]",
        "[usable period]",
    };

    private static readonly HashSet<string> WeaponOnlyParts = new(StringComparer.Ordinal)
    {
        "[weapon]",
    };

    private static readonly HashSet<string> ArmorParts = new(StringComparer.Ordinal)
    {
        "[coat]",
        "[pants]",
        "[shoulder]",
        "[waist]",
        "[shoes]",
    };

    private static readonly HashSet<string> WeaponAccessoryParts = new(StringComparer.Ordinal)
    {
        "[weapon]",
        "[wrist]",
        "[amulet]",
        "[ring]",
    };

    private static readonly HashSet<string> WeaponArmorAccessoryParts = new(StringComparer.Ordinal)
    {
        "[weapon]",
        "[coat]",
        "[pants]",
        "[shoulder]",
        "[waist]",
        "[shoes]",
        "[wrist]",
        "[amulet]",
        "[ring]",
    };

    private static readonly HashSet<string> SupportMagicStoneParts = new(StringComparer.Ordinal)
    {
        "[support]",
        "[magic stone]",
    };

    private static readonly HashSet<string> AccessorySpecialParts = new(StringComparer.Ordinal)
    {
        "[wrist]",
        "[amulet]",
        "[ring]",
        "[support]",
        "[magic stone]",
        "[earring]",
    };

    private static readonly HashSet<string> SiroccoParts = new(StringComparer.Ordinal)
    {
        "[pants]",
        "[ring]",
        "[support]",
    };

    private static readonly HashSet<string> OzmaParts = new(StringComparer.Ordinal)
    {
        "[shoulder]",
        "[waist]",
        "[shoes]",
        "[amulet]",
        "[magic stone]",
    };

    private static readonly HashSet<string> StandardCombatParts = new(StringComparer.Ordinal)
    {
        "[weapon]",
        "[coat]",
        "[pants]",
        "[shoulder]",
        "[waist]",
        "[shoes]",
        "[wrist]",
        "[amulet]",
        "[ring]",
        "[support]",
        "[magic stone]",
        "[earring]",
    };

    private static readonly HashSet<string> StandardCombatAndAmalgamationParts = new(StringComparer.Ordinal)
    {
        "[weapon]",
        "[coat]",
        "[pants]",
        "[shoulder]",
        "[waist]",
        "[shoes]",
        "[wrist]",
        "[amulet]",
        "[ring]",
        "[support]",
        "[magic stone]",
        "[earring]",
        "[amalgamation stone]",
    };

    private static readonly HashSet<string> TitleParts = new(StringComparer.Ordinal)
    {
        "[title name]",
    };

    private static readonly HashSet<string> CharmParts = new(StringComparer.Ordinal)
    {
        "[charm]",
    };

    private static readonly HashSet<string> AmalgamationStoneParts = new(StringComparer.Ordinal)
    {
        "[amalgamation stone]",
    };

    private static readonly HashSet<string> PrimerParts = new(StringComparer.Ordinal)
    {
        "[primer]",
    };

    private readonly record struct IndexProfile(
        int MinEquipmentLevel,
        int MaxEquipmentLevel,
        HashSet<string> AllowedEquipmentTypes,
        uint DefaultRarityMask,
        bool ForbidSealed,
        bool ForbidExpiring);

    public sealed record Rule(
        int RuleIndex,
        uint AllowedRarityMask,
        int MinEquipmentLevel,
        int MaxEquipmentLevel,
        IReadOnlySet<string> AllowedEquipmentTypes,
        bool ForbidSealed,
        bool ForbidExpiring,
        bool UsableExpired,
        int? PeriodDays,
        PvfConsumableRules.Rule Use)
    {
        public bool AllowsRarity(int rarity)
        {
            return rarity is >= 0 and <= 30 && (AllowedRarityMask & (1u << rarity)) != 0;
        }
    }

    public static bool Matches(PvfContentRecord? item)
    {
        if (item == null || item.Id <= 0 || item.Id >= uint.MaxValue)
        {
            return false;
        }
        if (!item.Sections.TryGetProperty("[action type]", out JsonElement action))
        {
            return false;
        }
        return action.ValueKind == JsonValueKind.Array
            && action.GetArrayLength() == 1
            && action[0].ValueKind == JsonValueKind.Array
            && action[0].GetArrayLength() == 2
            && action[0][0].ValueKind == JsonValueKind.String
            && action[0][0].GetString() == ActionToken
            && action[0][1].ValueKind == JsonValueKind.Number
            && action[0][1].TryGetInt32(out int ruleIndex)
            && ruleIndex >= 0;
    }

    public static bool TryRead(PvfContentRecord? item, bool permanent, out Rule? rule)
    {
        if (!Matches(item))
        {
            rule = null;
            return false;
        }
        try
        {
            rule = Read(item!, permanent);
            return true;
        }
        catch (InvalidDataException)
        {
            rule = null;
            return false;
        }
    }

    public static Rule Read(PvfContentRecord item, bool permanent = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id <= 0 || item.Id >= uint.MaxValue)
        {
            throw new InvalidDataException($"Invalid cargo transport stone id {item.Id}");
        }

        JsonElement[] action = Values(item, "[action type]");
        if (action.Length != 2
            || action[0].ValueKind != JsonValueKind.String
            || action[0].GetString() != ActionToken
            || action[1].ValueKind != JsonValueKind.Number
            || !action[1].TryGetInt32(out int ruleIndex)
            || ruleIndex < 0)
        {
            throw new InvalidDataException($"Item {item.Id} is not a cargo transport stone");
        }

        PvfConsumableRules.Rule use = PvfConsumableRules.Read(item, permanent);
        if (use.Type != "[etc]"
            || use.Package.Length != 0
            || use.Hp != null
            || use.Mp != null
            || use.Cure != null
            || use.Cures.Length != 0
            || use.Sanity != null
            || use.Dungeons.Length != 0
            || use.ExcludedDungeons.Length != 0
            || use.ExclusiveDungeons.Length != 0
            || use.UnhandledSections.Any(section => !Metadata.Contains(section)))
        {
            throw new InvalidDataException($"Unsupported cargo transport stone rule for {item.Id}");
        }

        JsonElement[] places = Values(item, "[action usable place]");
        if (places.Length != 0)
        {
            bool allowsTown = false;
            foreach (JsonElement place in places)
            {
                if (place.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException($"Invalid [action usable place] for {item.Id}");
                }
                string? token = place.GetString();
                if (token is "[seria room]" or "[village]")
                {
                    allowsTown = true;
                }
                else if (token != "[dont use assult]")
                {
                    throw new InvalidDataException($"Unsupported [action usable place] '{token}' for {item.Id}");
                }
            }
            if (!allowsTown)
            {
                throw new InvalidDataException($"Cargo transport stone {item.Id} cannot be used in town");
            }
        }

        if (Values(item, "[able expire by em]").Length != 0)
        {
            throw new InvalidDataException($"Unsupported [able expire by em] value for {item.Id}");
        }

        bool usableExpired = false;
        if (item.Sections.TryGetProperty("[usable expired item]", out _))
        {
            if (Values(item, "[usable expired item]").Length != 0)
            {
                throw new InvalidDataException($"Unsupported [usable expired item] value for {item.Id}");
            }
            usableExpired = true;
        }

        if (item.Sections.TryGetProperty("[move to usable place seria room]", out _)
            && Values(item, "[move to usable place seria room]").Length != 0)
        {
            throw new InvalidDataException($"Unsupported [move to usable place seria room] value for {item.Id}");
        }

        JsonElement[] categories = AllValues(item, "[item category]");
        if (categories.Any(c => c.ValueKind != JsonValueKind.String || c.GetString() is not ("event" or "auction free")))
        {
            throw new InvalidDataException($"Unsupported [item category] for {item.Id}");
        }

        JsonElement[] impossibleContents = AllValues(item, "[impossible contents]");
        if (impossibleContents.Any(c => c.ValueKind != JsonValueKind.String))
        {
            throw new InvalidDataException($"Invalid [impossible contents] for {item.Id}");
        }

        JsonElement[] periodValues = Values(item, "[usable period]");
        int? periodDays = null;
        if (periodValues.Length != 0)
        {
            if (periodValues.Length != 1
                || periodValues[0].ValueKind != JsonValueKind.Number
                || !periodValues[0].TryGetInt32(out int days)
                || days <= 0)
            {
                throw new InvalidDataException($"Unsupported [usable period] for {item.Id}");
            }
            periodDays = days;
        }

        IndexProfile profile = ResolveProfile(ruleIndex);
        uint rarityMask = ReadRarityMask(item, profile.DefaultRarityMask);
        if (rarityMask == 0)
        {
            throw new InvalidDataException($"Cargo transport stone {item.Id} (rule={ruleIndex}) permits no rarity");
        }

        return new Rule(
            ruleIndex,
            rarityMask,
            profile.MinEquipmentLevel,
            profile.MaxEquipmentLevel,
            profile.AllowedEquipmentTypes,
            profile.ForbidSealed,
            profile.ForbidExpiring,
            usableExpired,
            periodDays,
            use);
    }

    public static bool ValidateTarget(
        Rule rule,
        PvfContentRecord targetScript,
        PvfEquipmentRules.Rule targetEquip,
        ReadOnlySpan<byte> targetState,
        DateTimeOffset utcNow,
        bool itemsNeverExpire,
        out ushort failureCode,
        out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(targetScript);
        ArgumentNullException.ThrowIfNull(targetEquip);

        if (targetState.Length != 212)
        {
            failureCode = CargoTransportCn115.ErrorInvalidItem;
            failureReason = "Invalid target item state";
            return false;
        }
        if (targetScript.Sections.TryGetProperty("[cannot store]", out _)
            || targetScript.Sections.TryGetProperty("[cannot put in cargo]", out _))
        {
            failureCode = CargoTransportCn115.ErrorCannotTransport;
            failureReason = $"Target item {targetScript.Id} forbids cargo storage";
            return false;
        }
        if (HasImpossibleContent(targetScript, UnserviceableContentToken))
        {
            failureCode = CargoTransportCn115.ErrorRestricted;
            failureReason = $"Target item {targetScript.Id} forbids cargo transport stones";
            return false;
        }
        if (!rule.AllowedEquipmentTypes.Contains(targetEquip.Type))
        {
            failureCode = CargoTransportCn115.ErrorCannotTransport;
            failureReason = $"Stone rule {rule.RuleIndex} does not support equipment type {targetEquip.Type}";
            return false;
        }
        if (targetEquip.MinimumLevel < rule.MinEquipmentLevel || targetEquip.MinimumLevel > rule.MaxEquipmentLevel)
        {
            failureCode = CargoTransportCn115.ErrorCannotTransport;
            failureReason = $"Target level {targetEquip.MinimumLevel} outside stone range {rule.MinEquipmentLevel}..{rule.MaxEquipmentLevel}";
            return false;
        }

        int rarity = ReadEquipmentRarity(targetScript);
        if (!rule.AllowsRarity(rarity))
        {
            failureCode = CargoTransportCn115.ErrorCannotTransport;
            failureReason = $"Target rarity {rarity} not allowed by stone rule {rule.RuleIndex}";
            return false;
        }

        if (rule.ForbidSealed && targetState[13] != 0)
        {
            failureCode = CargoTransportCn115.ErrorTradeBlocked;
            failureReason = $"Stone rule {rule.RuleIndex} cannot transport sealed items";
            return false;
        }

        string? attachType = ReadAttachType(targetScript);
        if (attachType is "[free]" or "[account]")
        {
            failureCode = CargoTransportCn115.ErrorTradeBlocked;
            failureReason = $"Target item {targetScript.Id} with attach type {attachType} does not require a cargo transport stone";
            return false;
        }

        DateTime? fixedExpiration = TryReadFixedExpiration(targetScript);
        if (Cn115ItemExpiration.IsExpired(targetState, fixedExpiration, utcNow, itemsNeverExpire))
        {
            failureCode = CargoTransportCn115.ErrorInvalidItem;
            failureReason = $"Target item {targetScript.Id} has expired";
            return false;
        }

        if (rule.ForbidExpiring && !itemsNeverExpire)
        {
            uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(targetState.Slice(Cn115ItemExpiration.Offset));
            bool hasFiniteDeadline = deadline is > 0u and < uint.MaxValue and not Cn115ItemExpiration.PermanentUntil and not Cn115ItemExpiration.LegacyPermanentUntil;
            if (fixedExpiration.HasValue
                || hasFiniteDeadline
                || targetScript.Sections.TryGetProperty("[usable period]", out _))
            {
                failureCode = CargoTransportCn115.ErrorCannotTransport;
                failureReason = $"Stone rule {rule.RuleIndex} requires a permanent target item";
                return false;
            }
        }

        failureCode = 0;
        failureReason = null;
        return true;
    }

    private static IndexProfile ResolveProfile(int ruleIndex)
    {
        return ruleIndex switch
        {
            // Legacy CN stones (2682949..10004534)
            4000 => new IndexProfile(0, 70, WeaponArmorAccessoryParts, RarityMask(3), false, false),
            4001 => new IndexProfile(71, 80, WeaponArmorAccessoryParts, RarityMask(3), false, false),
            4002 => new IndexProfile(0, 80, WeaponAccessoryParts, RarityMask(4), false, false),
            4003 => new IndexProfile(0, 80, ArmorParts, RarityMask(4), false, false),
            4006 => new IndexProfile(0, 85, SupportMagicStoneParts, RarityMask(2, 3), false, false),
            4007 => new IndexProfile(0, 85, StandardCombatParts, RarityMask(6), false, false),
            4009 => new IndexProfile(0, 70, StandardCombatParts, RarityMask(2, 3), false, false),

            // 95-100 cap CN stones
            4040 => new IndexProfile(95, 95, StandardCombatParts, RarityMask(4), false, false),
            4041 => new IndexProfile(0, int.MaxValue, TitleParts, RarityMask(2, 3, 6), ForbidSealed: true, ForbidExpiring: true),
            4044 => new IndexProfile(100, 100, WeaponOnlyParts, RarityMask(4), false, false),
            4045 => new IndexProfile(0, 100, StandardCombatParts, RarityMask(2, 3, 4, 6), false, false),
            4047 => new IndexProfile(100, 100, StandardCombatParts, RarityMask(4), false, false),
            4048 => new IndexProfile(100, 100, ArmorParts, RarityMask(4), false, false),
            4049 => new IndexProfile(100, 100, AccessorySpecialParts, RarityMask(4), false, false),
            4050 or 4056 => new IndexProfile(100, 100, StandardCombatParts, RarityMask(7), false, false),
            4054 => new IndexProfile(100, 100, SiroccoParts, RarityMask(4), false, false),
            4058 => new IndexProfile(100, 100, OzmaParts, RarityMask(4), false, false),
            4059 => new IndexProfile(0, int.MaxValue, CharmParts, RarityMask(2, 3), ForbidSealed: false, ForbidExpiring: true),

            // 105-115 cap CN stones
            4061 => new IndexProfile(105, 105, StandardCombatParts, RarityMask(4), false, false),
            4062 => new IndexProfile(105, 110, StandardCombatParts, RarityMask(4), false, false),
            4063 => new IndexProfile(110, 110, AmalgamationStoneParts, RarityMask(8), false, false),
            4064 => new IndexProfile(0, 110, StandardCombatParts, RarityMask(4), false, false),
            4065 => new IndexProfile(0, 115, StandardCombatParts, RarityMask(3), false, false),
            4066 => new IndexProfile(0, 115, StandardCombatParts, RarityMask(6), false, false),
            4067 => new IndexProfile(0, 115, StandardCombatParts, RarityMask(4), false, false),
            4068 => new IndexProfile(115, 115, StandardCombatParts, RarityMask(8), false, false),
            4069 => new IndexProfile(115, 115, PrimerParts, RarityMask(8), false, false),

            // Generic / KR-indexed stones (0..25)
            0 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 6), false, false),
            3 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 4, 6), false, false),
            5 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 5), false, false),
            6 => new IndexProfile(0, 90, StandardCombatParts, RarityMask(2, 3, 5, 6), false, false),
            15 or 16 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 4, 5, 6), false, false),
            17 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(7), false, false),
            18 => new IndexProfile(0, 115, StandardCombatAndAmalgamationParts, RarityMask(8), false, false),
            19 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2), false, false),
            20 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3), false, false),
            21 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 5, 6), false, false),
            22 or 24 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 4, 5, 6), false, false),
            23 or 25 => new IndexProfile(0, int.MaxValue, StandardCombatParts, RarityMask(2, 3, 4, 5, 6, 8), false, false),

            _ => new IndexProfile(0, int.MaxValue, StandardCombatParts, 0u, false, false),
        };
    }

    private static uint RarityMask(params int[] rarities)
    {
        uint mask = 0;
        foreach (int rarity in rarities)
        {
            if (rarity is >= 0 and <= 30)
            {
                mask |= 1u << rarity;
            }
        }
        return mask;
    }

    private static uint ReadRarityMask(PvfContentRecord script, uint fallback)
    {
        JsonElement[] flags = Values(script, "[Rarity possible explain]");
        if (flags.Length == 0)
        {
            return fallback;
        }
        if (flags.Length > 16)
        {
            throw new InvalidDataException($"Unsupported [Rarity possible explain] length for {script.Id}");
        }
        uint mask = 0;
        for (int i = 0; i < flags.Length; i++)
        {
            if (flags[i].ValueKind != JsonValueKind.Number
                || !flags[i].TryGetInt32(out int bit)
                || bit is not (0 or 1))
            {
                throw new InvalidDataException($"Invalid [Rarity possible explain] flag for {script.Id}");
            }
            if (bit == 1)
            {
                mask |= 1u << i;
            }
        }
        return mask;
    }

    private static int ReadEquipmentRarity(PvfContentRecord equipment)
    {
        if (!equipment.Sections.TryGetProperty("[rarity]", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array
            || groups.GetArrayLength() == 0)
        {
            return 0;
        }
        for (int i = groups.GetArrayLength() - 1; i >= 0; i--)
        {
            JsonElement group = groups[i];
            if (group.ValueKind == JsonValueKind.Array
                && group.GetArrayLength() == 1
                && group[0].ValueKind == JsonValueKind.Number
                && group[0].TryGetInt32(out int rarity)
                && rarity >= 0)
            {
                return rarity;
            }
        }
        return 0;
    }

    private static string? ReadAttachType(PvfContentRecord equipment)
    {
        if (!equipment.Sections.TryGetProperty("[attach type]", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array
            || groups.GetArrayLength() == 0)
        {
            return null;
        }
        for (int i = groups.GetArrayLength() - 1; i >= 0; i--)
        {
            JsonElement group = groups[i];
            if (group.ValueKind == JsonValueKind.Array
                && group.GetArrayLength() > 0
                && group[0].ValueKind == JsonValueKind.String)
            {
                return group[0].GetString();
            }
        }
        return null;
    }

    private static bool HasImpossibleContent(PvfContentRecord script, string token)
    {
        if (!script.Sections.TryGetProperty("[impossible contents]", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (JsonElement value in group.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String
                    && string.Equals(value.GetString(), token, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static DateTime? TryReadFixedExpiration(PvfContentRecord script)
    {
        if (!script.Sections.TryGetProperty("[expiration date]", out JsonElement groups)
            || groups.ValueKind != JsonValueKind.Array
            || groups.GetArrayLength() == 0)
        {
            return null;
        }
        for (int i = groups.GetArrayLength() - 1; i >= 0; i--)
        {
            JsonElement group = groups[i];
            if (group.ValueKind == JsonValueKind.Array
                && group.GetArrayLength() == 1
                && group[0].ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(
                    group[0].GetString(),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime parsed))
            {
                return DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
            }
        }
        return null;
    }

    private static JsonElement[] Values(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<JsonElement>();
        }
        if (groups.ValueKind != JsonValueKind.Array
            || groups.GetArrayLength() != 1
            || groups[0].ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Ambiguous cargo transport stone field " + tag);
        }
        return groups[0].EnumerateArray().ToArray();
    }

    private static JsonElement[] AllValues(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<JsonElement>();
        }
        if (groups.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Ambiguous cargo transport stone field " + tag);
        }
        List<JsonElement> values = new();
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Ambiguous cargo transport stone field " + tag);
            }
            foreach (JsonElement element in group.EnumerateArray())
            {
                values.Add(element);
            }
        }
        return values.ToArray();
    }
}
