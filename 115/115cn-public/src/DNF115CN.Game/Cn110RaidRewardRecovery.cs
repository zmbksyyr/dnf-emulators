#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private sealed class RewardCheck
    {
        public LogicalSession.IdentityStamp Stamp;
        public string? Run;
        public DateTimeOffset Next;
        public bool Notified;
    }

    private readonly ConditionalWeakTable<GameConnectionState, RewardCheck> rewardChecks = new();

    private RewardCheck RewardCheckFor(GameConnectionState c)
    {
        var check = rewardChecks.GetValue(c, _ => new RewardCheck());
        var stamp = c.Session.ReadIdentity();
        if (check.Stamp != stamp)
        {
            check.Stamp = stamp;
            check.Run = null;
            check.Next = default;
            check.Notified = false;
        }
        return check;
    }

    private bool WaitingForRaidReward(GameConnectionState c, string id)
    {
        if (c.QuestAdventure is { } scene && scene.MichaelaLobbyId != id) return true;
        var check = RewardCheckFor(c);
        return check.Run == id && Clock.GetUtcNow() < check.Next && c.QuestAdventure == null;
    }

    private async Task DeferRaidRewardAsync(GameConnectionState c, SpecialDungeonOwner owner, string id, CancellationToken ct)
    {
        var check = RewardCheckFor(c);
        var stamp = check.Stamp;
        if (stamp.Account != owner.Account || stamp.Character != owner.Character || !c.Session.Owns(stamp)) return;
        if (check.Run != id) check.Notified = false;
        check.Run = id;
        check.Next = Clock.GetUtcNow().AddSeconds(5);
        if (c.QuestAdventure?.MichaelaLobbyId == id)
            await adventure!.ExitMichaelaLobby(c, owner.Account, owner.Character, id, ct);
        if (!check.Notified && c.Session.Owns(stamp))
            check.Notified = await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                "攻坚奖励暂未到账，奖励已保留。请清理背包或邮箱并检查金币上限，回城后将自动重试。"), ct);
    }

    // In-process rosters keep the original settlement UI and replay cursor. If the
    // roster no longer exists, recover ONLY a previously failed, frozen member claim.
    // Scan once per selection, then only while that member has a pending delivery.
    private async Task RecoverDetachedRaidRewardAsync(GameConnectionState c, CancellationToken ct)
    {
        if (PartyRunStoreR1729 is not { } store || c.Disconnected.IsCancellationRequested || c.StreamBroken ||
            !c.QuestTownId.HasValue || !Cn110CharacterBulk.InTown(c)) return;
        var check = RewardCheckFor(c);
        var stamp = check.Stamp;
        var now = Clock.GetUtcNow();
        if (now < check.Next || stamp.Account is not long account || stamp.Character is not long character ||
            !c.Session.Owns(stamp)) return;
        var owner = new SpecialDungeonOwner(account, character);
        try
        {
            // The original roster owns settlement only while its runtime can
            // actually reconcile this member on the current channel.
            if (raids.FindOwned(account, character) is { RunId: { } liveId } live &&
                raids.SameEntry(live.Server, live.Channel, c.Cn115ServerNo, c.Cn115ChannelNo) &&
                (michaelaLobbies.GetValueOrDefault(live.Key)?.Id == liveId ||
                 diregieSingleRunsR1740.GetValueOrDefault(live.Key)?.Id == liveId)) return;
            var active = store.FindActive(account, character, null);
            if (active == null ||
                active.Content is not (MichaelaContentR1729 or Cn110DiregieSinglePlayableR1740.Content) ||
                Cn110RaidRewardClaim.Find(store, owner, active.RunId) is not { } pending)
            {
                check.Run = null;
                check.Next = DateTimeOffset.MaxValue;
                return;
            }
            string id = active.RunId;
            check.Next = now.AddSeconds(5);
            var snapshot = store.PartySnapshotR1725(owner, id);
            if (snapshot == null || snapshot.Closed || snapshot.Content != active.Content ||
                snapshot.Members.SingleOrDefault(m => m.Owner == owner) is not { Active: true, Cleared: true } member ||
                store.PartyRewardDrawR1730(owner, id) == null) return;

            bool michaela = active.Content == MichaelaContentR1729;
            bool cap = false;
            if (!member.RewardCommitted)
            {
                var result = michaela
                    ? MichaelaSingleAwardsR1730?.TrySettle(owner, id, now, Random.Shared, pending.Difficulty)
                    : DiregieSingleAwardsR1740?.TrySettle(owner, id, now, Random.Shared, pending.Difficulty);
                if (result == null) return;
                if (result.Value.Deferred)
                {
                    await DeferRaidRewardAsync(c, owner, id, ct);
                    return;
                }
                cap = result.Value.WeeklyCap;
            }
            bool closed = cap
                ? store.AcknowledgePartyMemberR1725(owner, id, "departed", "town-limit"u8.ToArray(), [1], rewardlessDeparture: true)
                : store.DepartAfterRaidRewardRecovery(owner, id);
            if (!closed) return;
            check.Run = null;
            check.Next = DateTimeOffset.MaxValue;
            InvokeSeasonRaidClear(account, character, michaela ? 15 : 14, pending.Difficulty, id);
            if (!c.Session.Owns(stamp)) return;
            c.MailPollAt = 0;
            if (!cap) await projection.RewardInventory(c, ct);
            if (c.Session.Owns(stamp))
                await TrySend(c, 0, 488, Cn110RaidWave3.Notice(cap
                    ? "该次攻坚所属周的奖励次数已满。" : "已补发上次攻坚奖励，请查看背包或邮箱。"), ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException or System.Data.Common.DbException)
        {
            check.Next = now.AddSeconds(5);
            log.Write(ProtocolLogLevel.Warn, "RAID", "Town reward recovery interrupted: " + ex.GetType().Name, c.ConnectionId);
        }
    }
}
