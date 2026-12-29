using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>The authored account fatigue reward rule read by the CN115 native client.</summary>
public sealed class PvfFatigueUseRewardCatalog
{
    public const string ScriptPath = "event/fatigueusereward.evt";

    public int RequiredFatigue { get; }
    public int RewardItemId { get; }
    public int RewardCount { get; }
    public string PostalTitle { get; }
    public string PostalMessage { get; }

    private PvfFatigueUseRewardCatalog(int requiredFatigue, int rewardItemId,
        int rewardCount, string postalTitle, string postalMessage)
    {
        RequiredFatigue = requiredFatigue;
        RewardItemId = rewardItemId;
        RewardCount = rewardCount;
        PostalTitle = postalTitle;
        PostalMessage = postalMessage;
    }

    public static PvfFatigueUseRewardCatalog Parse(IReadOnlyList<PvfToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var sections = PvfTokens.Sections(tokens, quotedLabels: false).ToArray();
        var names = new[] { "reward fatigue", "reward item index", "reward item count", "postal title", "postal message" };
        if (sections.Length != names.Length || sections.Any(s => !names.Contains(s.Name, StringComparer.Ordinal)))
            throw new InvalidDataException("Unexpected fatigue reward rule section");

        PvfToken Value(string name)
        {
            var matches = sections.Where(s => s.Name == name).ToArray();
            if (matches.Length != 1 || matches[0].Values.Count != 1)
                throw new InvalidDataException("Fatigue reward rule requires one value for " + name);
            return matches[0].Values[0];
        }

        int PositiveInteger(string name)
        {
            var value = Value(name);
            if (!value.IsInteger || value.Bits <= 0)
                throw new InvalidDataException("Fatigue reward rule requires a positive integer for " + name);
            return value.Bits;
        }

        string Text(string name)
        {
            var value = Value(name);
            if (value.Kind is not (6 or 7 or 8) || string.IsNullOrWhiteSpace(value.Text))
                throw new InvalidDataException("Fatigue reward rule requires text for " + name);
            return value.Text;
        }

        // Native 0x147B279A0 reads three signed integers and two strings.
        // Daily activation, account progress, claim settlement and delivery are separate concerns.
        return new PvfFatigueUseRewardCatalog(PositiveInteger(names[0]), PositiveInteger(names[1]),
            PositiveInteger(names[2]), Text(names[3]), Text(names[4]));
    }
}