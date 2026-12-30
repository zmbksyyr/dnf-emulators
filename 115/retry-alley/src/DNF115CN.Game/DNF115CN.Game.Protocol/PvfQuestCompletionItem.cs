using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>The native kAnyQuestClear action (128) carries no chosen quest ID.
/// Its allow-list comes only from this item's original [action type] row.</summary>
public sealed record PvfQuestCompletionItem(PvfConsumableRules.Rule Use, ushort[] Quests)
{
    public const uint Action = 128;
    private static readonly HashSet<string> Metadata = new(StringComparer.Ordinal)
    {
        "[action type]", "[action usable place]", "[use action packet]",
        "[impossible contents]", "[usable period]", "[daily delete item]",
        "[weekly delete item]", "[icon marks]", "[item category]"
    };

    public static PvfQuestCompletionItem Read(PvfContentRecord script, bool permanentItems)
    {
        PvfConsumableRules.Rule use = PvfConsumableRules.Read(script, permanentItems);
        JsonElement[] action = PvfUpgradeTicket.Values(script, "[action type]");
        if (use.Type != "[etc]" || action.Length < 2
            || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != "[any quest clear]"
            || use.Package.Length != 0 || use.Hp != null || use.Mp != null || use.Cure != null || use.Sanity != null
            || use.Dungeons.Length != 0 || use.UnhandledSections.Any(tag => !Metadata.Contains(tag)))
            throw new InvalidDataException("Unsupported original-PVF quest-completion item family");
        var quests = new List<ushort>();
        foreach (JsonElement token in action.Skip(1))
        {
            if (!token.TryGetUInt16(out ushort id) || id is 0 or ushort.MaxValue || quests.Contains(id))
                throw new InvalidDataException("Invalid or duplicate authored quest-completion target");
            quests.Add(id);
        }
        JsonElement[] packet = PvfUpgradeTicket.Values(script, "[use action packet]");
        if (packet.Length != 1 || !packet[0].TryGetInt32(out int mode) || mode != 0)
            throw new InvalidDataException("Quest-completion callback must retain native action-packet mode zero");
        JsonElement[] places = PvfUpgradeTicket.Values(script, "[action usable place]");
        if (places.Length == 0 || places.Any(v => v.ValueKind != JsonValueKind.String
            || v.GetString() is not ("[village]" or "[seria room]")))
            throw new InvalidDataException("Unsupported quest-completion item scene rule");
        JsonElement[] impossible = PvfUpgradeTicket.Values(script, "[impossible contents]");
        if (impossible.Any(v => v.ValueKind != JsonValueKind.String || v.GetString() != "ban redeemitem"))
            throw new InvalidDataException("Unimplemented quest-completion content restriction");
        return new(use, quests.ToArray());
    }
}
