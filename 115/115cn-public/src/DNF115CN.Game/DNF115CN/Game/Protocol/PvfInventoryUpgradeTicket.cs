#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// PVF rule parser for inventory expansion tickets:
/// <list type="bullet">
/// <item><description>All 137 <c>[upgrade inventory]</c> step-up tickets (<c>+8</c> slots per use, <c>0-&gt;8-&gt;16-&gt;24</c>)</description></item>
/// <item><description>3 legacy fixed-tier tickets (<c>2660296 -&gt; 8</c>, <c>2660297 -&gt; 16</c>, <c>2683675 -&gt; 24</c>)</description></item>
/// <item><description>4 legacy step-up tickets without <c>[action type]</c> (<c>8251</c>, <c>2660298</c>, <c>10005280</c>, <c>10008054</c>)</description></item>
/// </list>
/// </summary>
public static class PvfInventoryUpgradeTicket
{
    public const string ActionToken = "[upgrade inventory]";

    public sealed record Rule(
        ushort? TargetExpansion,
        PvfConsumableRules.Rule Use,
        int? PeriodDays,
        bool HasWeeklyDelete,
        (string Job, int Growth)[] PossibleJobAndGrowTypes)
    {
        public ushort? ResolveNextExpansion(ushort currentExpansion)
        {
            if (currentExpansion is not (0 or 8 or 16 or 24))
            {
                throw new InvalidDataException("Invalid current inventory expansion capacity");
            }
            if (currentExpansion >= InventoryUpgradeCn115.MaxExpansion)
            {
                return null;
            }
            ushort next = checked((ushort)(currentExpansion + InventoryUpgradeCn115.ExpansionStep));
            if (TargetExpansion.HasValue)
            {
                return TargetExpansion.Value == next ? next : null;
            }
            return next;
        }
    }

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]",
        "[action usable place]",
        "[icon marks]",
        "[impossible contents]",
        "[item category]",
        "[usable period]",
        "[weekly delete item]",
        "[need material]",
        "[purchase limit]",
        "[hide booster info]",
        "[seria welcome]",
        "[possible job and grow type]",
    };

    private static readonly Dictionary<uint, ushort> LegacyFixedTierMap = new()
    {
        [2660296u] = 8,    // stackable/cash/inven_upgradekit1.stk (Stage 1: 0 -> 8)
        [2660297u] = 16,   // stackable/cash/inven_upgradekit2.stk (Stage 2: 8 -> 16)
        [2683675u] = 24,   // stackable/cash/chn_20140617_new_sales_item/chn_inventory_3rd_expansion_2683675.stk (Stage 3: 16 -> 24)
    };

    private static readonly HashSet<uint> LegacyStepUpIds = new()
    {
        8251u,       // stackable/event/hangawi/inven_next_upgradekit_8251.stk
        2660298u,    // stackable/cash/inven_next_upgradekit.stk
        10005280u,   // stackable/event/event_return_newbie/10005280.stk
        10008054u,   // stackable/cash/chn_20150730_horror_featured_package/chn_2015_inventory_upgrade_10008054.stk
    };

    public static IReadOnlyDictionary<uint, ushort> LegacyFixedTierTickets => LegacyFixedTierMap;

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
                && action[0][0].GetString() == ActionToken;
        }
        uint id = (uint)item.Id;
        return LegacyFixedTierMap.ContainsKey(id) || LegacyStepUpIds.Contains(id);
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
            throw new InvalidDataException($"Invalid inventory upgrade ticket id {item.Id}");
        }

        ushort? targetExpansion;
        JsonElement[] action = Values(item, "[action type]");
        if (action.Length != 0)
        {
            if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != ActionToken)
            {
                throw new InvalidDataException($"Item {item.Id} is not an inventory upgrade ticket");
            }
            targetExpansion = null;
        }
        else if (LegacyFixedTierMap.TryGetValue((uint)item.Id, out ushort fixedTarget))
        {
            targetExpansion = fixedTarget;
        }
        else if (LegacyStepUpIds.Contains((uint)item.Id))
        {
            targetExpansion = null;
        }
        else
        {
            throw new InvalidDataException($"Item {item.Id} is not an inventory upgrade ticket");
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
            throw new InvalidDataException($"Unsupported inventory upgrade ticket rule for {item.Id}");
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
                throw new InvalidDataException($"Inventory upgrade ticket {item.Id} cannot be used in town");
            }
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

        if (Values(item, "[seria welcome]").Length != 0)
        {
            throw new InvalidDataException($"Unsupported [seria welcome] value for {item.Id}");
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

        JsonElement[] weeklyValues = Values(item, "[weekly delete item]");
        bool hasWeeklyDelete = false;
        if (weeklyValues.Length != 0)
        {
            if (weeklyValues.Length != 1
                || weeklyValues[0].ValueKind != JsonValueKind.Number
                || !weeklyValues[0].TryGetInt32(out int weekday)
                || weekday is < 0 or > 6)
            {
                throw new InvalidDataException($"Unsupported [weekly delete item] for {item.Id}");
            }
            hasWeeklyDelete = true;
        }

        JsonElement[] jobGrowthValues = Values(item, "[possible job and grow type]");
        (string Job, int Growth)[] possibleJobAndGrowTypes = Array.Empty<(string Job, int Growth)>();
        if (jobGrowthValues.Length != 0)
        {
            if (jobGrowthValues.Length % 2 != 0)
            {
                throw new InvalidDataException($"Malformed [possible job and grow type] for {item.Id}");
            }
            (string Job, int Growth)[] parsed = new (string Job, int Growth)[jobGrowthValues.Length / 2];
            for (int i = 0; i < jobGrowthValues.Length; i += 2)
            {
                if (jobGrowthValues[i].ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(jobGrowthValues[i].GetString())
                    || jobGrowthValues[i + 1].ValueKind != JsonValueKind.Number
                    || !jobGrowthValues[i + 1].TryGetInt32(out int growth)
                    || growth is < 0 or > 5)
                {
                    throw new InvalidDataException($"Invalid [possible job and grow type] pair for {item.Id}");
                }
                parsed[i / 2] = (jobGrowthValues[i].GetString()!, growth);
            }
            possibleJobAndGrowTypes = parsed;
        }

        return new Rule(targetExpansion, use, periodDays, hasWeeklyDelete, possibleJobAndGrowTypes);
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
