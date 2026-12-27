#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R42 proposed server-only item constraints; not hooked to inventory, PVF or transactions.</summary>
public static class Cn110ItemIntegrityR42
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.6-L942", "CN-1.0.6-L1005", "CN-1.0.6-L1062", "CN-1.0.6-L1067", "CN-1.0.6-L1078"};
    public static bool Covers(string? id) => id != null && Entries.Contains(id);
    public static bool RequiresEpicDiscardConfirmation(bool epicConfirmationEnabled, bool isEpic, bool isProtected)
        => epicConfirmationEnabled && isEpic && !isProtected;
    public static bool TryPreviewMistExperienceConsumption(
        int owned, int required, bool mappedInServerCatalog, bool dungeonDifficultyMatches, out int remainder)
    {
        remainder=owned;
        if (owned < 0 || required <= 0 || !mappedInServerCatalog || !dungeonDifficultyMatches || owned < required)
            return false;
        remainder=owned-required;
        return true;
    }
    public static bool CanGrantDungeonDrop(bool mapCatalogMatches, bool rewardedByServer, bool eligible, bool alreadyClaimed)
        => mapCatalogMatches && rewardedByServer && eligible && !alreadyClaimed;
    public static bool KeepPhysicalCrystal(bool rewardIsCrystal, bool tradeable, bool isWalletMaterial)
        => rewardIsCrystal && tradeable && !isWalletMaterial;
    public static bool MayCascadeCharacterRow(bool ownedByDeletedCharacter, bool accountShared)
        => ownedByDeletedCharacter && !accountShared;
    public static int BoundedServerReward(int baseline, int bonus, int maximum)
    {
        if (baseline < 0 || bonus < 0 || maximum < 0) throw new ArgumentOutOfRangeException();
        return (int)Math.Min((long)baseline+bonus,maximum);
    }
}
