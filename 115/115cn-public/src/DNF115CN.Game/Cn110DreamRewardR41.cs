#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
/// <summary>R41 partial port: dungeon/reward admission rules only; not hooked to wire or storage.</summary>
public static class Cn110DreamRewardR41
{
    private static readonly HashSet<string> Entries = new(StringComparer.OrdinalIgnoreCase){"CN-1.0.7-L842", "CN-1.0.7-L843", "CN-1.0.7-L844", "CN-1.0.7-L853", "CN-1.0.7-L865", "CN-1.0.7-L866", "CN-1.0.7-L908", "CN-1.0.7-L910"};
    public static bool Covers(string id) => id != null && Entries.Contains(id);
    public static bool MayJoinInstance(bool hasEntry, bool squadApproved, bool currentRunAlive)
        => hasEntry && squadApproved && currentRunAlive;
    public static long KeepPhaseDeadline(long persistedDeadlineTicks, long nowTicks, long phaseDurationTicks)
    {
        if (persistedDeadlineTicks > 0) return persistedDeadlineTicks;
        if (phaseDurationTicks <= 0) throw new ArgumentOutOfRangeException(nameof(phaseDurationTicks));
        return checked(nowTicks + phaseDurationTicks);
    }
    public static bool CanIssueReward(string receipt, ISet<string> deliveredReceipts, bool eligible)
        => eligible && !string.IsNullOrWhiteSpace(receipt) && !deliveredReceipts.Contains(receipt);
    public static bool CanAcceptContribution(bool cleared, bool inOriginalGroup)
        => cleared && inOriginalGroup;
    public static int BoundedRewardLevel(int earned, int maximum) => Math.Clamp(earned, 0, Math.Max(0, maximum));
    public static bool CanSettleQuest(bool objectiveMet, bool recordedClear) => objectiveMet && recordedClear;
}
