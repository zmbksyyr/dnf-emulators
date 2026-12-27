#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Exact raid mission labels authored by the PVF spec parser.  This table is
/// intentionally closed: unknown raids and modes produce no mission rather than
/// treating a raid id as a dungeon condition.
/// </summary>
internal static class Cn110RaidSpecificProgressR181
{
    internal sealed record Mission(string Source, string Name);

    internal static IReadOnlyList<Mission> Select(
        int raid,
        string difficulty,
        bool inae)
    {
        var result = new List<Mission>(3);
        if (inae)
            result.Add(new("event510-afterglow", "defiance of afterglow clear spec"));

        // PvfMichaelaCatalog owns raid id 15; these are the four closed labels
        // accepted by PvfSpecEventScriptParser.RaidKinds.  The mode restrictions
        // are stated by the labels themselves and do not rely on guessed ids.
        if (raid == PvfMichaelaCatalog.RaidId)
        {
            result.Add(new("michaela-all", "michaela all difficulty clear spec"));
            if (difficulty is "normal" or "hard")
                result.Add(new("michaela-normal-hard", "michaela normal or hard clear spec"));
            if (difficulty == "hard")
                result.Add(new("michaela-hard", "michaela hard clear spec"));
        }
        return result;
    }
}
