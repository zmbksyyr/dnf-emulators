using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    // Pay and replace verified stale locks in one transaction. Never retry an
    // economy/weekly-limit rejection or clean runtime state on receipt replay.
    internal static SpecialDungeonCommitResult? CommitRaidEntry(
        Cn115QuestAdventure? engine, DateTimeOffset now,
        Func<SpecialDungeonOrphanReleasePlan?, SpecialDungeonCommitAttempt> commit)
    {
        var attempt = commit(null);
        if (attempt.Result != null || engine?.Raids == null ||
            attempt.FailureReason is not (SpecialDungeonRejectReason.OccupiedBySpecialDungeon
                or SpecialDungeonRejectReason.OccupiedByAdventure) ||
            attempt.BlockingLocks is not { Count: > 0 } locks)
            return attempt.Result;

        var plan = engine.TryBuildTunerOrphanReleasePlan(locks, now);
        if (plan == null)
            throw new System.IO.InvalidDataException("Another special run owns this character");
        var retry = commit(plan);
        if (retry.Result is { Replayed: false })
            engine.CleanupReclaimedTunerOrphanRuntime(plan);
        return retry.Result;
    }
}
