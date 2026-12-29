#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R42 raid transition and recovery constraints; does not implement dungeon stages or wire messages.</summary>
public static class Cn110RaidPhasesR42
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.6-L1083", "CN-1.0.6-L1084", "CN-1.0.6-L1085", "CN-1.0.6-L1086", "CN-1.0.6-L1091", "CN-1.0.6-L1092"};
    public static bool Covers(string? id) => id != null && Entries.Contains(id);
    public static bool CanPickOrb(bool stageAlive, bool inScene, bool dropped, bool alreadyHolding)
        => stageAlive && inScene && dropped && !alreadyHolding;
    public static bool CanReleaseOrb(bool holding, bool keyPressed, bool targetExists)
        => holding && keyPressed && targetExists;
    public static long PreserveWeatherDeadline(long storedTicks, long nowTicks, long durationTicks)
    {
        if (storedTicks>0) return storedTicks;
        if (nowTicks < 0 || durationTicks <= 0) throw new ArgumentOutOfRangeException();
        return checked(nowTicks+durationTicks);
    }
    public static int AccumulateMeter(int recorded, int delta, int maximum)
    {
        if (recorded < 0 || delta < 0 || maximum < 0) throw new ArgumentOutOfRangeException();
        return (int)Math.Min((long)recorded+delta,maximum);
    }
    public static bool CanIssueRaidClear(bool actuallyCleared, bool persisted, bool alreadyAwarded)
        => actuallyCleared && persisted && !alreadyAwarded;
    public static bool TrySceneEntry(string? actualPosition, IReadOnlyDictionary<string,int> knownLocations, out int sceneId)
    {
        sceneId=0;
        return !string.IsNullOrWhiteSpace(actualPosition)
            && knownLocations.TryGetValue(actualPosition, out sceneId) && sceneId>0;
    }
    public static bool CanOpenPortal(bool prerequisitesRecorded, bool phaseActive, bool playerInCorrectScene)
        => prerequisitesRecorded && phaseActive && playerInCorrectScene;
    public static bool CanIssueHardModeTitle(bool hardMode, bool cleared, bool committed)
        => hardMode && cleared && committed;
}
