using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ApocalypseScene
{
    // Native BuildLegion 121e8f0: operation keys are one-based; the scene uses key - 1.
    internal static byte[] EntryDifficulties(PvfLegionCatalog.Definition definition)
    {
        if (definition.Name != "Apocalypse") return new byte[] { 0 };
        var rules = definition.LateRules ?? throw new InvalidDataException("Missing Apocalypse CTP");
        return rules.ApocalypseOperations.Keys.Select(id => checked((byte)(id - 1)))
            .Order().ToArray();
    }

    // Native e73540: select from the persisted operation, including restored scenes.
    // Record copies preserve the cached base profile and all authored scene properties.
    internal static PvfLegionStageProfile Select(PvfLegionStageProfile stage, LegionRun run)
    {
        var operation = run.Apocalypse;
        if (operation is null || !(operation.Choice <= 2 || operation.Choice == 4))
            return stage;
        return stage with { Profile = stage.Profile.SelectDifficulty(operation.Choice) };
    }
}
