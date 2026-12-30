using System.IO;

namespace DNF115CN.Game.Protocol;

/// <summary>Shared Seon admission predicates. Reasons stay in server logs, not response bodies.</summary>
internal static class Cn115SeonAdmissionGate
{
    internal static void RequireWaitingArea(bool activeAdventure, bool dungeonMenu,
        bool sceneEntrySent, bool tutorialReturnSent, uint? town, uint area, int requiredTown, int requiredArea)
    {
        if (activeAdventure || dungeonMenu || (sceneEntrySent && !tutorialReturnSent))
            throw new InvalidDataException("Seon admission: not in town state");
        if (town != requiredTown || area != requiredArea)
            throw new InvalidDataException($"Seon admission: waiting area {town}/{area}, required {requiredTown}/{requiredArea}");
    }

    internal static void RequireFame(uint actual, int minimum)
    {
        if (actual < minimum)
            throw new InvalidDataException($"Seon admission: fame {actual}, required {minimum}");
    }
}
