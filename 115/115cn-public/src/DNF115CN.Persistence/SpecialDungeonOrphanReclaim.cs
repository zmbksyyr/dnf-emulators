using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

/// <summary>
/// Distinguishes why <see cref="SqliteInventoryStore.CommitSpecialDungeonDetailed"/> rejected a commit.
/// </summary>
public enum SpecialDungeonRejectReason
{
    None = 0,
    CharacterUnavailable,
    RunRosterConflict,
    RunRulesConflict,
    ReceiptConflict,
    ReplayNotActive,
    ReservedActivationConflict,
    OccupiedBySpecialDungeon,
    OccupiedByAdventure,
    RunAlreadyExists,
    VersionOrClosedConflict,
    QuestStateConflict,
    UsageLimitOrCounterConflict,
    EconomyOrInventoryConflict,
    OrphanReclaimConflict,
}

/// <summary>
/// Snapshot of an open special-dungeon or adventure row currently blocking new admission.
/// </summary>
public sealed record SpecialDungeonLockOccupancy(
    SpecialDungeonOwner Owner,
    bool IsSpecialDungeon,
    string RunId,
    string Content,
    string RulesHash,
    long Revision,
    byte[] Payload,
    bool Closed,
    IReadOnlyList<SpecialDungeonOwner> ActiveRunOwners);

/// <summary>
/// Explicit optimistic-concurrency target to deactivate and close one verified expired special-dungeon run.
/// </summary>
public sealed record SpecialDungeonReclaimTarget(
    SpecialDungeonOwner Actor,
    string RunId,
    string ExpectedContent,
    string ExpectedRulesHash,
    long ExpectedRevision,
    bool ExpectAlreadyClosed,
    IReadOnlyList<SpecialDungeonOwner> MemberOwnersToDeactivate,
    byte[]? UpdatedClosedPayload = null);

/// <summary>
/// Explicit optimistic-concurrency target to close one verified expired adventure checkpoint row.
/// </summary>
public sealed record AdventureReclaimTarget(
    SpecialDungeonOwner Owner,
    string RunId,
    long ExpectedRevision,
    byte[]? UpdatedClosedPayload = null);

/// <summary>
/// Scoped targets to reclaim atomically inside the same write transaction as a new special-dungeon admission.
/// </summary>
public sealed record SpecialDungeonOrphanReleasePlan(
    IReadOnlyList<SpecialDungeonReclaimTarget> SpecialDungeons,
    IReadOnlyList<AdventureReclaimTarget> Adventures)
{
    public static SpecialDungeonOrphanReleasePlan Empty { get; } =
        new(Array.Empty<SpecialDungeonReclaimTarget>(), Array.Empty<AdventureReclaimTarget>());
}

/// <summary>
/// Detailed outcome of a special-dungeon commit attempt including structured rejection reasons and blocking locks.
/// </summary>
public sealed record SpecialDungeonCommitAttempt(
    SpecialDungeonCommitResult? Result,
    SpecialDungeonRejectReason FailureReason = SpecialDungeonRejectReason.None,
    IReadOnlyList<SpecialDungeonLockOccupancy>? BlockingLocks = null);
