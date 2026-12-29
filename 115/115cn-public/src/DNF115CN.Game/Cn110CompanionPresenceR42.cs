#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R42 first-entry and companion admission guards; no puppet runtime or real party handler connected.</summary>
public static class Cn110CompanionPresenceR42
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.7-L927", "CN-1.0.5-L1121", "CN-1.0.5-L1125", "CN-1.0.5-L1126"};
    public static bool Covers(string? id) => id != null && Entries.Contains(id);
    public static bool CanSpawn(bool ownedByPlayer, bool sceneReady, bool alreadySpawned, bool offlineSuppressed)
        => ownedByPlayer && sceneReady && !alreadySpawned && !offlineSuppressed;
    public static bool RegisterSpawnReceipt(string? id, ISet<string> seen)
        => !string.IsNullOrWhiteSpace(id) && seen.Add(id);
    public static bool CanInvite(bool ownerOnline, bool guestVisible, bool capacityAvailable, bool requestPending)
        => ownerOnline && guestVisible && capacityAvailable && !requestPending;
    public static bool CanRestoreRoster(bool sameAccount, bool selectedCharacterExists, bool savedRosterAvailable)
        => sameAccount && selectedCharacterExists && savedRosterAvailable;
    public static bool CanFollowAfterTransfer(bool ownerPresent, bool zoneAllowed, bool sceneSynchronized)
        => ownerPresent && zoneAllowed && sceneSynchronized;
}
