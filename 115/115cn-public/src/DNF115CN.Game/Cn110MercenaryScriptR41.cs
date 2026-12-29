#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R41 partial port: eligibility, throttle and script command guards; no Lua VM or AI wire integration.</summary>
public static class Cn110MercenaryScriptR41
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.6-L948", "CN-1.0.6-L949", "CN-1.0.6-L951", "CN-1.0.6-L952", "CN-1.0.6-L953", "CN-1.0.6-L954", "CN-1.0.6-L955", "CN-1.0.6-L956", "CN-1.0.6-L957", "CN-1.0.6-L958", "CN-1.0.6-L959", "CN-1.0.6-L960", "CN-1.0.6-L961"};
    public static bool Covers(string id) => id != null && Entries.Contains(id);
    public const int MaxScriptDefinitions = 500;
    public enum Mode { Native, Scripted }
    public static bool CanJoin(bool active, bool ownerPresent, int humans, int currentMercenaries, int maxParty)
        => active && ownerPresent && maxParty > 0 && humans >= 1 && currentMercenaries >= 0
           && (long)humans + currentMercenaries < maxParty;
    public static bool CanCast(bool knownSkill, bool alive, int currentMana, int skillCost, bool ready)
        => knownSkill && alive && skillCost >= 0 && currentMana >= skillCost && ready;
    public static bool CanExecuteCommand(bool ownerAuthorized, bool loaded, bool targetValid, bool inBattle)
        => ownerAuthorized && loaded && targetValid && inBattle;
    public static bool IsDefinitionCountAllowed(int count) => count >= 0 && count <= MaxScriptDefinitions;
    public static bool IsNewCommand(long nowTicks, long previousTicks, long minimumIntervalTicks)
        => nowTicks >= previousTicks && minimumIntervalTicks >= 0 && nowTicks - previousTicks >= minimumIntervalTicks;
    public static Mode ResolveMode(Mode requested, bool scriptLoaded)
        => requested == Mode.Scripted && scriptLoaded ? Mode.Scripted : Mode.Native;
    public static bool CanRestoreSlot(bool alreadyActive, bool ownerOnline, bool notSuppressed)
        => !alreadyActive && ownerOnline && notSuppressed;
}
