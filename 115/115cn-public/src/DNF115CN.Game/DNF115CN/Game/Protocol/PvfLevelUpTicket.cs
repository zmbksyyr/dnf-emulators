#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF rule parser for <c>[level up ticket]</c> (action 39) stackable items.
/// Verified across all 487 <c>[level up ticket]</c> items in Script.pvf, covering:
/// <list type="bullet">
/// <item><description>478 standard +1 level tickets (<c>[levelup range] 1</c>)</description></item>
/// <item><description>8 multi-level +10 tickets (<c>[levelup range] 10</c>, 7 with <c>[booster info]</c>/<c>[etc]</c> probability table)</description></item>
/// <item><description>1 weighted random +1~+3 ticket (<c>2683638</c>, <c>[levelup range] 3</c> with <c>[etc]</c> weights 50000/30000/10000)</description></item>
/// <item><description>Odyssey allowlist (<c>[allowed charac type] odyssey</c>) and job restrictions (<c>[usable job]</c>)</description></item>
/// </list>
/// </summary>
public static class PvfLevelUpTicket
{
    public const string ActionToken = "[level up ticket]";

    public sealed record WeightedGain(int Levels, int Weight);

    public sealed record Rule(
        uint Item,
        int MinimumLevel,
        int MaximumLevel,
        int LevelUpRange,
        WeightedGain[] WeightedGains,
        int CooldownMilliseconds,
        int? CooldownGroup,
        DateTime? ExpirationLocal,
        string[] Jobs,
        bool AllowsOdyssey,
        bool HasTimedExpiryTag)
    {
        public bool AllowsJob(string? jobToken)
        {
            if (Jobs.Length == 0)
            {
                return true;
            }
            if (Jobs.Contains("[all]", StringComparer.Ordinal) || Jobs.Contains("[account]", StringComparer.Ordinal))
            {
                return true;
            }
            return jobToken != null && Jobs.Contains(jobToken, StringComparer.Ordinal);
        }

        public int RollLevels(Func<int, int>? random = null)
        {
            if (WeightedGains.Length == 0)
            {
                return LevelUpRange;
            }
            if (WeightedGains.Length == 1)
            {
                return WeightedGains[0].Levels;
            }
            int totalWeight = 0;
            foreach (WeightedGain entry in WeightedGains)
            {
                totalWeight = checked(totalWeight + entry.Weight);
            }
            int roll = (random ?? RandomNumberGenerator.GetInt32)(totalWeight);
            if (roll < 0 || roll >= totalWeight)
            {
                throw new InvalidDataException($"Invalid level-up ticket roll {roll} for weight {totalWeight}");
            }
            int cumulative = 0;
            foreach (WeightedGain entry in WeightedGains)
            {
                cumulative = checked(cumulative + entry.Weight);
                if (roll < cumulative)
                {
                    return entry.Levels;
                }
            }
            return WeightedGains[^1].Levels;
        }
    }

    private static readonly HashSet<string> SupportedSections = new(StringComparer.Ordinal)
    {
        // Descriptive / base stackable sections
        "[name]",
        "[explain]",
        "[flavor text]",
        "[grade]",
        "[rarity]",
        "[usable job]",
        "[attach type]",
        "[minimum level]",
        "[weight]",
        "[icon]",
        "[field image]",
        "[stackable type]",
        "[move wav]",
        "[cool time]",
        "[cooltime group]",
        "[cooltime maintenance]",
        "[stack limit]",
        "[expiration date]",
        "[price]",
        "[value]",
        "[trade limit]",
        "[trade only auction]",
        "[item group name]",
        "[inventory quick slot group]",
        "[fatiguetime monthly delete]",
        "[monthly delete]",

        // Level-up ticket core sections
        "[action type]",
        "[maximum level]",
        "[levelup range]",
        "[booster info]",
        "[etc]",
        "[action usable place]",
        "[allowed charac type]",

        // Verified metadata & timed-deletion sections across all 487 PVF items
        "[impossible contents]",
        "[icon marks]",
        "[usable game server type]",
        "[item category]",
        "[usable period]",
        "[daily delete item]",
        "[weekly delete item]",
        "[need material]",
        "[purchase limit]",
        "[resent day]",
        "[hide booster info]",
        "[able expire by em]",
        "[seria welcome]",
        "[using limit info]",
        "[npc gift disallowance]",
        "[mileage item version]",
        "[possible events]",
        "[event id]",
        "[attr]"
    };

    private static readonly string[] TimedExpiryTags =
    [
        "[usable period]",
        "[daily delete item]",
        "[weekly delete item]",
        "[fatiguetime monthly delete]"
    ];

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
            && action[0].GetArrayLength() == 1
            && action[0][0].ValueKind == JsonValueKind.String
            && action[0][0].GetString() == ActionToken;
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
        JsonElement[] action = SingleGroupValues(item, "[action type]");
        if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != ActionToken)
        {
            throw new InvalidDataException($"Item {item.Id} is not a level-up ticket");
        }

        PvfStackableInventoryRules.Rule inventoryRule = PvfStackableInventoryRules.Read(item);
        if (inventoryRule.Type != "[etc]")
        {
            throw new InvalidDataException($"Unsupported level-up ticket stackable type '{inventoryRule.Type}' for {item.Id}");
        }

        foreach (JsonProperty section in item.Sections.EnumerateObject())
        {
            if (!SupportedSections.Contains(section.Name) && !Cn110WeeklyEquipmentExpiry.Supports(item, section.Name))
            {
                throw new InvalidDataException($"Unsupported level-up ticket section '{section.Name}' for {item.Id}");
            }
        }

        // Uses last non-empty group to handle repeated [minimum level] declarations (e.g. item 10319068: [[0], [91]]).
        int minimumLevel = ReadLastOptionalInt(item.Sections, "[minimum level]", 0);
        if (minimumLevel < 0 || minimumLevel > 150)
        {
            throw new InvalidDataException($"Invalid [minimum level] {minimumLevel} for level-up ticket {item.Id}");
        }

        int maximumLevel = ReadRequiredSingleInt(item, "[maximum level]");
        if (maximumLevel < 1 || maximumLevel > 150 || maximumLevel < minimumLevel)
        {
            throw new InvalidDataException($"Invalid [maximum level] {maximumLevel} (min {minimumLevel}) for level-up ticket {item.Id}");
        }

        int levelUpRange = ReadRequiredSingleInt(item, "[levelup range]");
        if (levelUpRange < 1 || levelUpRange > 150)
        {
            throw new InvalidDataException($"Invalid [levelup range] {levelUpRange} for level-up ticket {item.Id}");
        }

        WeightedGain[] weightedGains = ReadWeightedGains(item, levelUpRange);

        int cooldownMilliseconds = Cn110ConsumableRestrictions.LastNumber(item.Sections, "[cool time]", 0);
        if (cooldownMilliseconds < 0)
        {
            throw new InvalidDataException($"Negative [cool time] for level-up ticket {item.Id}");
        }
        int? cooldownGroup = item.Sections.TryGetProperty("[cooltime group]", out _)
            ? Cn110ConsumableRestrictions.LastNumber(item.Sections, "[cooltime group]", 0)
            : null;

        string[] jobs = ReadJobs(item);
        ValidateUsablePlaces(item);
        bool allowsOdyssey = ReadAllowsOdyssey(item);
        ValidateServerType(item);
        ValidateStringGroups(item, "[impossible contents]");
        ValidateItemCategory(item);
        ValidateEmptySectionIfPresent(item, "[able expire by em]");
        ValidateEmptySectionIfPresent(item, "[seria welcome]");
        ValidateEmptySectionIfPresent(item, "[using limit info]");

        if (item.Sections.TryGetProperty("[usable period]", out _))
        {
            int periodDays = ReadRequiredSingleInt(item, "[usable period]");
            if (periodDays <= 0)
            {
                throw new InvalidDataException($"Invalid [usable period] {periodDays} for level-up ticket {item.Id}");
            }
        }

        bool hasTimedExpiryTag = TimedExpiryTags.Any(tag => item.Sections.TryGetProperty(tag, out _));

        return new Rule(
            inventoryRule.Item,
            minimumLevel,
            maximumLevel,
            levelUpRange,
            weightedGains,
            cooldownMilliseconds,
            cooldownGroup,
            inventoryRule.ExpirationLocal,
            jobs,
            allowsOdyssey,
            hasTimedExpiryTag);
    }

    private static WeightedGain[] ReadWeightedGains(PvfContentRecord item, int levelUpRange)
    {
        bool hasBoosterInfo = item.Sections.TryGetProperty("[booster info]", out _);
        bool hasEtc = item.Sections.TryGetProperty("[etc]", out _);
        if (hasBoosterInfo)
        {
            ValidateEmptySectionIfPresent(item, "[booster info]");
        }
        if (!hasEtc)
        {
            if (hasBoosterInfo)
            {
                throw new InvalidDataException($"Level-up ticket {item.Id} has [booster info] without [etc] table");
            }
            return Array.Empty<WeightedGain>();
        }

        JsonElement[] values = SingleGroupValues(item, "[etc]");
        if (values.Length < 4 || (values.Length - 1) % 3 != 0)
        {
            throw new InvalidDataException($"Malformed [etc] level-up weight table for {item.Id}");
        }
        if (!TryGetInt32(values[0], out int header) || header != 1)
        {
            throw new InvalidDataException($"Unsupported [etc] table header for level-up ticket {item.Id}");
        }

        List<WeightedGain> gains = new List<WeightedGain>((values.Length - 1) / 3);
        int totalWeight = 0;
        for (int i = 1; i < values.Length; i += 3)
        {
            if (!TryGetInt32(values[i], out int kind)
                || !TryGetInt32(values[i + 1], out int weight)
                || !TryGetInt32(values[i + 2], out int levels)
                || kind != 1
                || weight < 0
                || levels < 1
                || levels > levelUpRange)
            {
                throw new InvalidDataException($"Invalid [etc] level-up weight entry at index {i} for {item.Id}");
            }
            if (weight > 0)
            {
                totalWeight = checked(totalWeight + weight);
                gains.Add(new WeightedGain(levels, weight));
            }
        }
        if (totalWeight <= 0 || gains.Count == 0)
        {
            throw new InvalidDataException($"Level-up ticket {item.Id} [etc] table has zero total weight");
        }
        return gains.ToArray();
    }

    private static string[] ReadJobs(PvfContentRecord item)
    {
        JsonElement[] jobElements = SingleGroupValues(item, "[usable job]");
        if (jobElements.Length == 0)
        {
            return Array.Empty<string>();
        }
        string[] jobs = new string[jobElements.Length];
        for (int i = 0; i < jobElements.Length; i++)
        {
            if (jobElements[i].ValueKind != JsonValueKind.String || string.IsNullOrEmpty(jobElements[i].GetString()))
            {
                throw new InvalidDataException($"Invalid [usable job] entry for level-up ticket {item.Id}");
            }
            jobs[i] = jobElements[i].GetString()!;
        }
        return jobs;
    }

    private static void ValidateUsablePlaces(PvfContentRecord item)
    {
        JsonElement[] places = SingleGroupValues(item, "[action usable place]");
        if (places.Length == 0)
        {
            return;
        }
        bool allowsTown = false;
        foreach (JsonElement place in places)
        {
            if (place.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Invalid [action usable place] for level-up ticket {item.Id}");
            }
            string? token = place.GetString();
            if (token is "[village]" or "[seria room]")
            {
                allowsTown = true;
            }
            else if (token != "[dont use assult]")
            {
                throw new InvalidDataException($"Unsupported [action usable place] '{token}' for level-up ticket {item.Id}");
            }
        }
        if (!allowsTown)
        {
            throw new InvalidDataException($"Level-up ticket {item.Id} cannot be used in town");
        }
    }

    private static bool ReadAllowsOdyssey(PvfContentRecord item)
    {
        JsonElement[] allowed = SingleGroupValues(item, "[allowed charac type]");
        if (allowed.Length == 0)
        {
            return false;
        }
        bool allowsOdyssey = false;
        foreach (JsonElement entry in allowed)
        {
            if (entry.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Invalid [allowed charac type] for level-up ticket {item.Id}");
            }
            string? token = entry.GetString();
            if (string.Equals(token, "odyssey", StringComparison.OrdinalIgnoreCase))
            {
                allowsOdyssey = true;
            }
            else
            {
                throw new InvalidDataException($"Unsupported [allowed charac type] '{token}' for level-up ticket {item.Id}");
            }
        }
        return allowsOdyssey;
    }

    private static void ValidateServerType(PvfContentRecord item)
    {
        JsonElement[] values = SingleGroupValues(item, "[usable game server type]");
        if (values.Length == 0)
        {
            return;
        }
        if (values.Length != 1 || !TryGetInt32(values[0], out int serverType) || serverType != -1)
        {
            throw new InvalidDataException($"Unsupported [usable game server type] for level-up ticket {item.Id}");
        }
    }

    private static void ValidateItemCategory(PvfContentRecord item)
    {
        JsonElement[] categories = SingleGroupValues(item, "[item category]");
        foreach (JsonElement category in categories)
        {
            if (category.ValueKind != JsonValueKind.String
                || category.GetString() is not ("event" or "auction free" or "must use at pcbang"))
            {
                throw new InvalidDataException($"Unsupported [item category] for level-up ticket {item.Id}");
            }
        }
    }

    private static void ValidateEmptySectionIfPresent(PvfContentRecord item, string tag)
    {
        if (!item.Sections.TryGetProperty(tag, out _))
        {
            return;
        }
        if (SingleGroupValues(item, tag).Length != 0)
        {
            throw new InvalidDataException($"Unsupported non-empty section {tag} for level-up ticket {item.Id}");
        }
    }

    private static void ValidateStringGroups(PvfContentRecord item, string tag)
    {
        if (!item.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return;
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
        {
            throw new InvalidDataException($"Invalid section {tag} for level-up ticket {item.Id}");
        }
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Invalid group in section {tag} for level-up ticket {item.Id}");
            }
            foreach (JsonElement entry in group.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException($"Non-string value in section {tag} for level-up ticket {item.Id}");
                }
            }
        }
    }

    private static int ReadRequiredSingleInt(PvfContentRecord item, string tag)
    {
        JsonElement[] values = SingleGroupValues(item, tag);
        if (values.Length != 1 || !TryGetInt32(values[0], out int parsed))
        {
            throw new InvalidDataException($"Missing or invalid {tag} for level-up ticket {item.Id}");
        }
        return parsed;
    }

    private static int ReadLastOptionalInt(JsonElement sections, string tag, int fallback)
    {
        if (!sections.TryGetProperty(tag, out JsonElement groups))
        {
            return fallback;
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Invalid numeric section " + tag);
        }
        int? result = null;
        foreach (JsonElement group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Invalid numeric section " + tag);
            }
            if (group.GetArrayLength() == 0)
            {
                continue;
            }
            if (group.GetArrayLength() != 1 || !TryGetInt32(group[0], out int value))
            {
                throw new InvalidDataException("Invalid numeric section " + tag);
            }
            result = value;
        }
        return result ?? fallback;
    }

    private static JsonElement[] SingleGroupValues(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<JsonElement>();
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Ambiguous level-up ticket field " + tag);
        }
        return groups[0].EnumerateArray().ToArray();
    }

    private static bool TryGetInt32(JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
