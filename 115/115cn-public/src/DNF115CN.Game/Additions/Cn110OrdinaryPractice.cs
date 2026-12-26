using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>CN 1.1.0 native 0x1051f50; ordinary practice is distinct from the training room.</summary>
public static class Cn110OrdinaryPractice
{
    public static bool Allows(IReadOnlyList<PvfToken> tokens)
    {
        var type = PvfSpecialFields.Field(tokens, "dungeon type");
        return (type.Count == 0 || (type.Count == 1 && type[0].Text == "seon normal")) &&
            (PvfSpecialFields.OptionalInteger(tokens, "prohibit practice") ?? 0) <= 0;
    }

    public static QuestAdventureProfile Prepare(QuestAdventureProfile profile)
    {
        if (!profile.Ordinary || !profile.AllowsPractice || profile.IsTrainingRoom ||
            profile.IsBoostUpTraining || profile.Tournament != null)
            throw new InvalidDataException("This dungeon does not support ordinary practice");
        byte[] request = Convert.FromHexString(profile.RequestHex);
        byte[] info = Convert.FromHexString(profile.InfoHex);
        if (request.Length <= 8 || info.Length <= 12)
            throw new InvalidDataException("Invalid ordinary practice packet layout");
        request[8] = 1;
        info[12] = 1;
        return profile with
        {
            IsPractice = true,
            NoFatigue = true,
            DisableExperience = true,
            DisableDrop = true,
            DisableCardReward = true,
            NoClearGold = true,
            Experience = 0,
            RequestHex = Convert.ToHexString(request),
            InfoHex = Convert.ToHexString(info)
        };
    }
}
