#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF rule parser and fixed-tier catalog for personal cargo upgrade tickets:
/// <list type="bullet">
/// <item><description>93 <c>[upgrade cargo]</c> step-upgrade tickets (Cargo 1, space 2, +16 up to 264)</description></item>
/// <item><description>2 <c>[upgrade second cargo]</c> step-upgrade tickets (Cargo 2, space 49, +16 up to 264; requires Cargo 1 = 264)</description></item>
/// <item><description>16 Cargo 1 + 15 Cargo 2 fixed-tier tickets from <c>etc/(r)cerashop_devtest.etc</c> (<c>[cargo 1]</c>/<c>[cargo 2]</c>)</description></item>
/// <item><description>8 legacy Cargo 1 fixed-tier tickets verified against <c>DNF(1).exe</c> (<c>0x1432f3340</c>, <c>0x1432f65b0</c>) and PVF (<c>110</c>, <c>490000463</c>, <c>415</c>, <c>10334926</c>, <c>68</c>, <c>10332501</c>, <c>490709687</c>, <c>490705297</c>)</description></item>
/// </list>
/// </summary>
public static class PvfPersonalCargoUpgradeTicket
{
    public const string FirstCargoActionToken = "[upgrade cargo]";

    public const string SecondCargoActionToken = "[upgrade second cargo]";

    public const byte FirstSpace = 2;

    public const byte SecondSpace = 49;

    public const ushort MinCapacity = 8;

    public const ushort StepCapacity = 16;

    public const ushort MaxCapacity = 264;

    public sealed record FixedTierTarget(byte Space, ushort TargetCapacity);

    public sealed record Rule(
        byte Space,
        ushort? TargetCapacity,
        PvfConsumableRules.Rule Use,
        int? PeriodDays,
        bool RequiresFirstCargoMaxed)
    {
        public ushort? ResolveNextCapacity(ushort firstCapacity, ushort secondCapacity)
        {
            if (!PvfStorageRules.PersonalCapacity(firstCapacity) || !PvfStorageRules.PersonalCapacity(secondCapacity))
            {
                throw new InvalidDataException("Invalid current personal storage capacity");
            }
            if (RequiresFirstCargoMaxed && firstCapacity < MaxCapacity)
            {
                return null;
            }
            ushort current = Space switch
            {
                FirstSpace => firstCapacity,
                SecondSpace => secondCapacity,
                _ => throw new InvalidDataException("Unknown personal cargo space"),
            };
            if (TargetCapacity.HasValue)
            {
                ushort target = TargetCapacity.Value;
                return current < target ? target : null;
            }
            if (current >= MaxCapacity)
            {
                return null;
            }
            int next = current + StepCapacity;
            return (ushort)(next > MaxCapacity ? MaxCapacity : next);
        }
    }

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]",
        "[action usable place]",
        "[icon marks]",
        "[impossible contents]",
        "[item category]",
        "[able expire by em]",
        "[usable period]",
        "[need material]",
        "[purchase limit]",
        "[hide booster info]",
    };

    private static readonly Dictionary<uint, FixedTierTarget> FixedTierMap = new()
    {
        // etc/(r)cerashop_devtest.etc [cargo 1] (Space 2, Tiers 1..16 -> 24..264)
        [50u] = new FixedTierTarget(FirstSpace, 24),          // Tier 1  (stackable/cash/safe_upgradekit.stk)
        [57u] = new FixedTierTarget(FirstSpace, 40),          // Tier 2  (stackable/cash/safe_upgradekit2.stk)
        [58u] = new FixedTierTarget(FirstSpace, 56),          // Tier 3  (stackable/cash/safe_upgradekit3.stk)
        [59u] = new FixedTierTarget(FirstSpace, 72),          // Tier 4  (stackable/cash/safe_upgradekit4.stk)
        [60u] = new FixedTierTarget(FirstSpace, 88),          // Tier 5  (stackable/cash/safe_upgradekit5.stk)
        [61u] = new FixedTierTarget(FirstSpace, 104),         // Tier 6  (stackable/cash/safe_upgradekit6.stk)
        [62u] = new FixedTierTarget(FirstSpace, 120),         // Tier 7  (stackable/cash/safe_upgradekit7.stk)
        [2660235u] = new FixedTierTarget(FirstSpace, 136),    // Tier 8  (stackable/cash/safe_upgradekit8.stk)
        [2660236u] = new FixedTierTarget(FirstSpace, 152),    // Tier 9  (stackable/cash/safe_upgradekit9.stk)
        [10098631u] = new FixedTierTarget(FirstSpace, 168),   // Tier 10 (stackable/10098001/10098631.stk)
        [10098632u] = new FixedTierTarget(FirstSpace, 184),   // Tier 11 (stackable/10098001/10098632.stk)
        [10098633u] = new FixedTierTarget(FirstSpace, 200),   // Tier 12 (stackable/10098001/10098633.stk)
        [10304724u] = new FixedTierTarget(FirstSpace, 216),   // Tier 13 (stackable/10304001/10304724.stk)
        [10304725u] = new FixedTierTarget(FirstSpace, 232),   // Tier 14 (stackable/10304001/10304725.stk)
        [10304726u] = new FixedTierTarget(FirstSpace, 248),   // Tier 15 (stackable/10304001/10304726.stk)
        [10304727u] = new FixedTierTarget(FirstSpace, 264),   // Tier 16 (stackable/10304001/10304727.stk)

        // Legacy fixed-tier Cargo 1 tickets verified in DNF(1).exe (0x1432f3340, 0x1432f65b0) & PVF
        [110u] = new FixedTierTarget(FirstSpace, 40),         // Tier 2  银质金库升级工具 (0x6e, < 2)
        [490000463u] = new FixedTierTarget(FirstSpace, 40),   // Tier 2  银质金库升级工具 (honeytime event copy of 110)
        [415u] = new FixedTierTarget(FirstSpace, 56),         // Tier 3  精炼的银质金库升级工具 (safe_upgradekitsilver_56.stk)
        [10334926u] = new FixedTierTarget(FirstSpace, 56),    // Tier 3  精炼的银质金库升级工具 (0x9db2ce, < 3)
        [68u] = new FixedTierTarget(FirstSpace, 72),          // Tier 4  黄金金库升级工具 (0x44, < 4)
        [10332501u] = new FixedTierTarget(FirstSpace, 88),    // Tier 5  耀眼的黄金金库升级工具 (0x9da955, < 5)
        [490709687u] = new FixedTierTarget(FirstSpace, 104),  // Tier 6  华丽的黄金金库扩展券 (0x1d3fa2b7, < 6)
        [490705297u] = new FixedTierTarget(FirstSpace, 120),  // Tier 7  坚固的金刚石金库扩展券 (0x1d3f9191, < 7)

        // etc/(r)cerashop_devtest.etc [cargo 2] (Space 49, Tiers 2..16 -> 40..264; Tier 1 shares item 50)
        [10333160u] = new FixedTierTarget(SecondSpace, 40),   // Tier 2  (0x9dabe8)
        [10333161u] = new FixedTierTarget(SecondSpace, 56),   // Tier 3  (0x9dabe9)
        [10333162u] = new FixedTierTarget(SecondSpace, 72),   // Tier 4  (0x9dabea)
        [10333163u] = new FixedTierTarget(SecondSpace, 88),   // Tier 5  (0x9dabeb)
        [10333164u] = new FixedTierTarget(SecondSpace, 104),  // Tier 6  (0x9dabec)
        [10333165u] = new FixedTierTarget(SecondSpace, 120),  // Tier 7  (0x9dabed)
        [10333166u] = new FixedTierTarget(SecondSpace, 136),  // Tier 8  (0x9dabee)
        [10333167u] = new FixedTierTarget(SecondSpace, 152),  // Tier 9  (0x9dabef)
        [10333168u] = new FixedTierTarget(SecondSpace, 168),  // Tier 10 (0x9dabf0)
        [10333169u] = new FixedTierTarget(SecondSpace, 184),  // Tier 11 (0x9dabf1)
        [10333170u] = new FixedTierTarget(SecondSpace, 200),  // Tier 12 (0x9dabf2)
        [10333171u] = new FixedTierTarget(SecondSpace, 216),  // Tier 13 (0x9dabf3)
        [10333172u] = new FixedTierTarget(SecondSpace, 232),  // Tier 14 (0x9dabf4)
        [10333173u] = new FixedTierTarget(SecondSpace, 248),  // Tier 15 (0x9dabf5)
        [10333174u] = new FixedTierTarget(SecondSpace, 264),  // Tier 16 (0x9dabf6)
    };

    public static IReadOnlyDictionary<uint, FixedTierTarget> FixedTierTickets => FixedTierMap;

    public static bool IsFixedTierItem(uint itemId)
    {
        return FixedTierMap.ContainsKey(itemId);
    }

    public static FixedTierTarget? FindFixedTier(uint itemId)
    {
        return FixedTierMap.GetValueOrDefault(itemId);
    }

    /// <summary>
    /// Parses <c>etc/(r)cerashop_devtest.etc</c> <c>[cargo 1]</c> and <c>[cargo 2]</c> item-to-capacity tables.
    /// Useful for cross-verifying the static PVF tier table against a live PVF script.
    /// </summary>
    public static IReadOnlyDictionary<uint, FixedTierTarget> ParseCerashopFixedTiers(JsonElement script)
    {
        Dictionary<string, List<int>> tables = new(StringComparer.Ordinal);
        string? currentTag = null;
        foreach (JsonElement token in script.GetProperty("tokens").EnumerateArray())
        {
            if (token[0].GetInt32() == 3)
            {
                string? tag = token[1].GetString();
                currentTag = tag is "[cargo 1]" or "[cargo 2]" ? tag : null;
                if (currentTag != null)
                {
                    tables.TryAdd(currentTag, new List<int>());
                }
            }
            else if (currentTag != null)
            {
                tables[currentTag].Add(token[1].GetInt32());
            }
        }

        Dictionary<uint, FixedTierTarget> result = new();
        Dictionary<int, int> primary = ParseSection("[cargo 1]", FirstSpace, 16, null);
        ParseSection("[cargo 2]", SecondSpace, 15, primary);
        return result;

        Dictionary<int, int> ParseSection(string tag, byte space, int pairs, Dictionary<int, int>? fallbackTemplates)
        {
            if (!tables.TryGetValue(tag, out List<int>? values) || values.Count != pairs * 2 + 48)
            {
                throw new InvalidDataException("Unsupported CN cargo tier layout: " + tag);
            }
            Dictionary<int, int> templates = new();
            for (int i = 0; i < pairs * 2; i += 2)
            {
                if (values[i] <= 0 || values[i + 1] <= 0 || !templates.TryAdd(values[i], values[i + 1]))
                {
                    throw new InvalidDataException("Invalid cargo template mapping: " + tag);
                }
            }
            for (int tier = 1; tier <= 16; tier++)
            {
                int offset = pairs * 2 + (tier - 1) * 3;
                Dictionary<int, int> lookup = tier == 1 && fallbackTemplates != null ? fallbackTemplates : templates;
                if (values[offset] != tier || values[offset + 2] <= 0 || !lookup.TryGetValue(values[offset + 1], out int itemId))
                {
                    throw new InvalidDataException("Invalid CN cargo tier reference: " + tag);
                }
                if (space == SecondSpace && tier == 1)
                {
                    // Tier 1 in [cargo 2] shares item 50 with [cargo 1].
                    continue;
                }
                result[checked((uint)itemId)] = new FixedTierTarget(space, checked((ushort)(MinCapacity + tier * StepCapacity)));
            }
            return templates;
        }
    }

    public static bool Matches(PvfContentRecord? item)
    {
        if (item == null || item.Id <= 0 || item.Id >= uint.MaxValue)
        {
            return false;
        }
        if (item.Sections.TryGetProperty("[action type]", out JsonElement action))
        {
            return action.ValueKind == JsonValueKind.Array
                && action.GetArrayLength() == 1
                && action[0].ValueKind == JsonValueKind.Array
                && action[0].GetArrayLength() == 1
                && action[0][0].ValueKind == JsonValueKind.String
                && action[0][0].GetString() is FirstCargoActionToken or SecondCargoActionToken;
        }
        return FixedTierMap.ContainsKey((uint)item.Id);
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
            throw new InvalidDataException($"Invalid personal-cargo upgrade ticket id {item.Id}");
        }

        byte space;
        ushort? targetCapacity;
        JsonElement[] action = Values(item, "[action type]");
        if (action.Length != 0)
        {
            if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Item {item.Id} is not a personal-cargo upgrade ticket");
            }
            switch (action[0].GetString())
            {
                case FirstCargoActionToken:
                    space = FirstSpace;
                    targetCapacity = null;
                    break;
                case SecondCargoActionToken:
                    space = SecondSpace;
                    targetCapacity = null;
                    break;
                default:
                    throw new InvalidDataException($"Item {item.Id} is not a personal-cargo upgrade ticket");
            }
        }
        else if (FixedTierMap.TryGetValue((uint)item.Id, out FixedTierTarget? fixedTier))
        {
            space = fixedTier.Space;
            targetCapacity = fixedTier.TargetCapacity;
        }
        else
        {
            throw new InvalidDataException($"Item {item.Id} is not a personal-cargo upgrade ticket");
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
            throw new InvalidDataException($"Unsupported personal-cargo upgrade ticket rule for {item.Id}");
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
                if (token is "[village]" or "[seria room]")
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
                throw new InvalidDataException($"Personal-cargo upgrade ticket {item.Id} cannot be used in town");
            }
        }

        if (Values(item, "[able expire by em]").Length != 0)
        {
            throw new InvalidDataException($"Unsupported [able expire by em] value for {item.Id}");
        }

        JsonElement[] categories = Values(item, "[item category]");
        if (categories.Any(c => c.ValueKind != JsonValueKind.String || c.GetString() is not ("event" or "auction free")))
        {
            throw new InvalidDataException($"Unsupported [item category] for {item.Id}");
        }

        JsonElement[] impossibleContents = Values(item, "[impossible contents]");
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

        return new Rule(space, targetCapacity, use, periodDays, RequiresFirstCargoMaxed: space == SecondSpace);
    }

    private static JsonElement[] Values(PvfContentRecord script, string tag)
    {
        if (!script.Sections.TryGetProperty(tag, out JsonElement groups))
        {
            return Array.Empty<JsonElement>();
        }
        if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() != 1 || groups[0].ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Ambiguous ticket field " + tag);
        }
        return groups[0].EnumerateArray().ToArray();
    }
}
