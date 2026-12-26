using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class LegionRun
{
    public bool LocalMatch => Recruitment?.Options.NativeByte5 == 4 && Content is "Venus Legion" or "Apocalypse";

    public static void ValidateLocalMatch(PvfLegionCatalog.Definition rule)
    {
        var operations = rule.Name switch
        {
            "Venus Legion" => rule.LateRules?.VenusOperations,
            "Apocalypse" => rule.LateRules?.ApocalypseOperations,
            _ => null
        };
        if (operations is null || !operations.TryGetValue(5, out var operation) || operation.Difficulty != "match" ||
            !rule.Rewards.TryGetValue("solo", out var solo) || !solo.Any(row => row.Difficulty == "match" && row.Kind == "basic"))
            throw new InvalidDataException("Local matching requires an authored solo match reward and operation 5");
    }

    public bool SelectLocalMatch()
    {
        if (!LocalMatch || members.Count is < 1 or > 4 || Phase != 0 || Attempt != 0 ||
            State is not (RunState.Waiting or RunState.Selecting) ||
            (venus?.Choice ?? apocalypse?.Choice) != byte.MaxValue)
            return false;
        ValidateLocalMatch(rules);
        if (venus is not null)
            venus = venus with { Choice = 4, Submode = 1 };
        else
            apocalypse = apocalypse! with { Choice = 4 };
        Difficulty = "match";
        SelectionDeadline = null;
        State = RunState.Ready;
        return true;
    }
}
