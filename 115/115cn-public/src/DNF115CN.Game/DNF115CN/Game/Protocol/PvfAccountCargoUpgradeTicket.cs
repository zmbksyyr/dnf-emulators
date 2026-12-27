#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfAccountCargoUpgradeTicket
{
    public const string ActionToken = "[upgrade account cargo]";

    public sealed record Rule(PvfConsumableRules.Rule Use);

    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]",
        "[action usable place]",
        "[icon marks]",
        "[impossible contents]",
        "[item category]",
        "[able expire by em]"
    };

    public static bool Matches(PvfContentRecord? item)
    {
        if (item == null || !item.Sections.TryGetProperty("[action type]", out JsonElement action))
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
        JsonElement[] action = Values(item, "[action type]");
        if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != ActionToken)
        {
            throw new InvalidDataException($"Item {item.Id} is not an account-cargo upgrade ticket");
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
            throw new InvalidDataException($"Unsupported account-cargo upgrade ticket rule for {item.Id}");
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
                throw new InvalidDataException($"Account-cargo upgrade ticket {item.Id} cannot be used in town");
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
        return new Rule(use);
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
