#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R41 partial port: account and achievement idempotency guards only.</summary>
public static class Cn110AccountAchievementR41
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.7-L888", "CN-1.0.7-L892", "CN-1.0.7-L898", "CN-1.0.6-L983", "CN-1.0.6-L990", "CN-1.0.6-L991", "CN-1.0.6-L992", "CN-1.0.6-L993", "CN-1.0.6-L995"};
    public static bool Covers(string id) => id != null && Entries.Contains(id);
    public static bool CanUnlockSlot(int accountUsed, int accountCapacity, bool purchaseRecorded)
        => accountUsed >= 0 && accountCapacity > 0 && accountUsed < accountCapacity && purchaseRecorded;
    public static bool CanIssueAchievement(string eventKey, ISet<string> awardedKeys, bool actuallyCleared)
        => actuallyCleared && !string.IsNullOrWhiteSpace(eventKey) && !awardedKeys.Contains(eventKey);
    public static int AdvanceProgress(int achieved, int increment, int maximum)
    {
        if (achieved < 0 || increment < 0 || maximum < 0) throw new ArgumentOutOfRangeException();
        return (int)Math.Min(maximum, (long)achieved + increment);
    }
    public static bool CanRestoreCharacterSetting(bool belongsToAccount, bool hasSavedSetting)
        => belongsToAccount && hasSavedSetting;
    public static bool CanAwardTitle(bool actualClearRecorded, bool alreadyClaimed)
        => actualClearRecorded && !alreadyClaimed;
    public static bool IsVaultMoveAllowed(bool authorized, bool itemMovable, bool storageWritable)
        => authorized && itemMovable && storageWritable;
}
