#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    /// <summary>
    /// Returns true if any member of <paramref name="runId"/> currently holds a live,
    /// connected session in the raid directory or active combat room.
    /// A disconnected solo raid waiting out its offline grace window has no live
    /// connected members and returns false so cross-content entry (Abyss/Legion)
    /// is never held hostage after the player relogs on another channel.
    /// </summary>
    internal bool HasLiveConnectedRaidMemberR1797(string runId)
    {
        Cn115RaidDirectory.Snapshot? existing = raids.FindRun(runId);
        if (existing != null && existing.Members.Any(Current))
        {
            return true;
        }
        foreach (RaidBattle battle in rooms.Values)
        {
            if (battle.RunId == runId && battle.Members.Any(m =>
                !m.Connection.StreamBroken &&
                !m.Connection.Disconnected.IsCancellationRequested &&
                ReferenceEquals(m.Connection.QuestAdventure, m.State)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Evaluates whether a blocking raid special-dungeon lock can be atomically
    /// reclaimed inside a new Abyss (Tuner) or Legion admission transaction.
    /// Strictly preserves live runs, completed-stage archives, unclaimed rewards,
    /// corrupted receipts, and unrecognized/tampered rows.
    /// </summary>
    internal SpecialDungeonReclaimTarget? EvaluateReclaimableRaidLock(
        SpecialDungeonLockOccupancy block,
        DateTimeOffset now)
    {
        if (!block.IsSpecialDungeon || block.ActiveRunOwners.Count == 0)
        {
            return null;
        }

        if (string.Equals(block.Content, MichaelaContentR1729, StringComparison.Ordinal))
        {
            return EvaluateReclaimableLocalPartyRaidLockR1797(block, MichaelaRulesR1729, expectedRaidId: "15");
        }

        if (string.Equals(block.Content, Cn110DiregieSinglePlayableR1740.Content, StringComparison.Ordinal))
        {
            return EvaluateReclaimableLocalPartyRaidLockR1797(block, Cn110DiregieSinglePlayableR1740.Rules, expectedRaidId: "14");
        }

        if (block.Content.StartsWith("modern-raid:", StringComparison.Ordinal))
        {
            return runs.TryPrepareReclaimTarget(block, now, HasLiveConnectedRaidMemberR1797);
        }

        if (block.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
        {
            return Legacy?.EvaluateReclaimableLegacyRaidLock(block, now);
        }

        return null;
    }

    private SpecialDungeonReclaimTarget? EvaluateReclaimableLocalPartyRaidLockR1797(
        SpecialDungeonLockOccupancy block,
        string expectedRulesHash,
        string expectedRaidId)
    {
        if (PartyRunStoreR1729 == null ||
            !string.Equals(block.RulesHash, expectedRulesHash, StringComparison.Ordinal))
        {
            return null;
        }

        if (!TryParseKeyValuePayloadR1796(block.Payload, out Dictionary<string, string> fields) ||
            !fields.TryGetValue("raid", out string? raidText) ||
            !string.Equals(raidText, expectedRaidId, StringComparison.Ordinal))
        {
            return null;
        }

        if (HasLiveConnectedRaidMemberR1797(block.RunId))
        {
            return null;
        }

        PartyRunSnapshotR1725? snapshot = PartyRunStoreR1729.PartySnapshotR1725(block.Owner, block.RunId);
        if (snapshot == null ||
            snapshot.Closed != block.Closed ||
            !string.Equals(snapshot.Content, block.Content, StringComparison.Ordinal) ||
            !string.Equals(snapshot.RulesHash, expectedRulesHash, StringComparison.Ordinal))
        {
            return null;
        }

        HashSet<SpecialDungeonOwner> snapshotOwners = snapshot.Members.Select(m => m.Owner).ToHashSet();
        if (block.ActiveRunOwners.Any(owner => !snapshotOwners.Contains(owner)))
        {
            return null;
        }

        if (block.Closed)
        {
            return new SpecialDungeonReclaimTarget(
                block.Owner,
                block.RunId,
                block.Content,
                block.RulesHash,
                block.Revision,
                ExpectAlreadyClosed: true,
                block.ActiveRunOwners);
        }

        foreach (PartyRunMemberR1725 member in snapshot.Members)
        {
            if (!member.Active)
            {
                continue;
            }
            if (!member.Loaded)
            {
                continue;
            }
            if (HasProtectedPartyProgressR1796(member.Owner, snapshot.Content, block.RunId, member, out _, out _))
            {
                return null;
            }
        }

        return new SpecialDungeonReclaimTarget(
            block.Owner,
            block.RunId,
            block.Content,
            block.RulesHash,
            block.Revision,
            ExpectAlreadyClosed: false,
            block.ActiveRunOwners);
    }

    internal void CleanupReclaimedRaidRuntime(string runId)
    {
        foreach (uint key in michaelaLobbies.Where(kv => kv.Value.Id == runId).Select(kv => kv.Key).ToArray())
        {
            var lobby = michaelaLobbies[key];
            Auction?.DetachMichaelaBid(lobby.Id, lobby.HardAuction, lobby.HardAuctionOwners);
            michaelaLobbies.Remove(key);
        }
        foreach (uint key in diregieSingleRunsR1740.Where(kv => kv.Value.Id == runId).Select(kv => kv.Key).ToArray())
        {
            diregieSingleRunsR1740.Remove(key);
        }
        active.Remove(runId);
        CleanupDiregieState(runId, clearPendingTown: true);
        if (raids.FindRun(runId) != null)
        {
            raids.ReleaseRun(runId);
        }
        Legacy?.CleanupReclaimedLegacyRaidRuntime(runId);
        log.Write(ProtocolLogLevel.Info, "RAID", $"Cleaned up reclaimed orphan raid runtime run={runId}");
    }

    /// <summary>
    /// Builds a clear Chinese notice explaining why a protected or active raid lock
    /// blocked cross-content entry (Abyss / Legion / Raid), so players are never met
    /// with silent failures.
    /// </summary>
    internal string? DescribeBlockingRaidLockNoticeR1797(IReadOnlyList<SpecialDungeonLockOccupancy>? blockingLocks)
    {
        if (blockingLocks == null || blockingLocks.Count == 0)
        {
            return null;
        }

        foreach (SpecialDungeonLockOccupancy block in blockingLocks)
        {
            if (!block.IsSpecialDungeon)
            {
                continue;
            }

            if (string.Equals(block.Content, MichaelaContentR1729, StringComparison.Ordinal) ||
                string.Equals(block.Content, Cn110DiregieSinglePlayableR1740.Content, StringComparison.Ordinal))
            {
                string raidName = string.Equals(block.Content, Cn110DiregieSinglePlayableR1740.Content, StringComparison.Ordinal)
                    ? "狄瑞吉"
                    : "米歇尔";

                if (HasLiveConnectedRaidMemberR1797(block.RunId))
                {
                    return $"无法进入：当前角色仍属于运行中的{raidName}攻坚队，请先返回或退出原攻坚队。";
                }

                if (PartyRunStoreR1729 != null)
                {
                    PartyRunSnapshotR1725? snap = PartyRunStoreR1729.PartySnapshotR1725(block.Owner, block.RunId);
                    PartyRunMemberR1725? member = snap?.Members.SingleOrDefault(m => m.Owner == block.Owner);
                    if (snap is { Closed: false } && member is { Active: true } &&
                        HasProtectedPartyProgressR1796(block.Owner, block.Content, block.RunId, member, out int stages, out bool invalid))
                    {
                        if (invalid)
                        {
                            return $"无法进入：检测到{raidName}攻坚战进度回执异常，原进度已保留。请在聊天框输入 #raid abandon 清理后再试。";
                        }
                        if (member.Cleared && !member.RewardDelivered)
                        {
                            return $"无法进入：检测到{raidName}攻坚战有未领取的通关奖励，请先回原团本领奖，或在聊天框输入 #raid abandon force 放弃后再试。";
                        }
                        return $"无法进入：检测到未完成的{raidName}进度（已完成 {stages} 阶段），原进度已保留。请回原团本继续，或在聊天框输入 #raid abandon 放弃后再试。";
                    }
                }

                return $"无法进入：检测到未关闭的{raidName}攻坚进度锁，请在聊天框输入 #raid status 查看或 #raid abandon 清理后再试。";
            }

            if (block.Content.StartsWith("modern-raid:", StringComparison.Ordinal) ||
                block.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
            {
                return HasLiveConnectedRaidMemberR1797(block.RunId)
                    ? "无法进入：当前角色仍有进行中的攻坚战队伍，请先完成或退出原攻坚队。"
                    : "无法进入：当前角色仍有未结束的攻坚战断线重连保护期进度，请稍候重连期结束或返回原攻坚队退出。";
            }
        }

        return null;
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    internal bool HasLiveConnectedLegacyMemberR1797(string runId)
    {
        Cn115RaidDirectory.Snapshot? existing = raids.FindRun(runId);
        if (existing != null && existing.Members.Any(Current))
        {
            return true;
        }
        foreach (Room room in rooms.Values)
        {
            if (room.Battle.RunId == runId && room.Battle.Members.Any(m =>
                !m.Connection.StreamBroken &&
                !m.Connection.Disconnected.IsCancellationRequested &&
                ReferenceEquals(m.Connection.QuestAdventure, m.State)))
            {
                return true;
            }
        }
        return false;
    }

    internal SpecialDungeonReclaimTarget? EvaluateReclaimableLegacyRaidLock(
        SpecialDungeonLockOccupancy block,
        DateTimeOffset now) =>
        runs.TryPrepareReclaimTarget(block, now, HasLiveConnectedLegacyMemberR1797);

    internal void CleanupReclaimedLegacyRaidRuntime(string runId)
    {
        active.Remove(runId);
        foreach ((string Run, byte Party) key in rooms.Keys.Where(k => k.Run == runId).ToArray())
        {
            rooms.Remove(key);
        }
        if (raids.FindRun(runId) != null)
        {
            raids.ReleaseRun(runId);
        }
    }
}
