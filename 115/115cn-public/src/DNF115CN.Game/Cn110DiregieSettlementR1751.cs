#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> PublishDiregieStageR1751(
        GameConnectionState c, Cn110DiregieSingleAwardsR1740 awards,
        SpecialDungeonOwner owner, string runId, string phase,
        ushort opcode, byte[] body, LogicalSession.IdentityStamp connectionOwner,
        CancellationToken ct)
    {
        byte[] identity = DeliveryIdentityR1732(opcode,body);
        if (awards.Delivered(owner,runId,phase,identity)) return true;
        if (!c.Session.Owns(connectionOwner) || c.Disconnected.IsCancellationRequested) return false;
        if (!await TrySend(c,0,opcode,body,ct)) return false;
        if (!c.Session.Owns(connectionOwner) || c.Disconnected.IsCancellationRequested) return false;
        return awards.ConfirmDelivery(owner,runId,phase,identity);
    }

    private async Task CompleteDiregieSingleCoreR1751(
        GameConnectionState c, Cn115RaidDirectory.Snapshot group,
        DiregieSingleRunR1740 run, CancellationToken ct)
    {
        Cn110DiregieSingleAwardsR1740 awards = DiregieSingleAwardsR1740 ??
            throw new InvalidOperationException("Diregie single rewards are not attached");
        LogicalSession.IdentityStamp connectionOwnerR1767 = c.Session.ReadIdentity();
        if (connectionOwnerR1767.Account is not long settlementAccount ||
            connectionOwnerR1767.Character is not long settlementCharacter) return;
        var memberOwner = new SpecialDungeonOwner(settlementAccount, settlementCharacter);
        bool CurrentR1767()
        {
            if (!c.Session.Owns(connectionOwnerR1767) || c.Disconnected.IsCancellationRequested)
                return false;
            Cn115RaidDirectory.Snapshot? current = raids.Find(c);
            return current?.Key == group.Key && current.RunId == run.Id &&
                current.Members.Any(seat => seat.Connection == c &&
                    seat.Account == memberOwner.Account && seat.Character == memberOwner.Character);
        }
        if (!CurrentR1767() || group.RunId != run.Id) return;

        if (WaitingForRaidReward(c, run.Id)) return;
        Cn110DiregieSingleAwardsR1740.FrozenDraw draw = awards.Freeze(memberOwner,run.Id,Random.Shared);
        bool rewardless = false;
        if (!awards.Committed(memberOwner,run.Id))
        {
            var result = awards.TrySettle(memberOwner, run.Id, Clock.GetUtcNow(), Random.Shared,
                run.DedicatedSoloR1789 ? "single" : "normal");
            if (result.Deferred)
            {
                await DeferRaidRewardAsync(c, memberOwner, run.Id, ct);
                return;
            }
            rewardless = result.WeeklyCap;
        }

        DateTimeOffset started = run.WorldStartedAtR2 ??
            (run.NativeCountdownStartedAtR1786 != default ? run.NativeCountdownStartedAtR1786 : Clock.GetUtcNow().AddSeconds(-1));
        uint elapsedSeconds = (uint)Math.Max(1L, (long)(Clock.GetUtcNow() - started).TotalSeconds);

        byte[] open = RaidCommandCn115.EncodeState8(4,0);
        if (rewardless)
        {
            // A failed delivery keeps its original draw; only a real cap ends without a grant.
            await TrySend(c,0,588,RaidResultCn115.Encode(success: true, 0, elapsedSeconds, 0, 0, 0),ct);
            await TrySend(c,0,574,open,ct);
            await TrySend(c,0,587,RaidRewardCn115.Encode(13, 0, Array.Empty<RaidRewardCn115.Member>()),ct);
            await TrySend(c,0,574,RaidCommandCn115.EncodeState8(6,0),ct);
            await TrySend(c,0,488,Cn110RaidWave3.Notice("本周狄瑞吉攻坚奖励次数已达上限，已安全结算并退出副本。"),ct);
        }
        else
        {
            byte[] openIdentity = DeliveryIdentityR1732(574,open);
            if (!awards.Delivered(memberOwner,run.Id,"result-open",openIdentity))
            {
                await TrySend(c,0,588,RaidResultCn115.Encode(success: true, 0, elapsedSeconds, 0, 0, 0),ct);
                await projection.RewardInventory(c,ct);
                if (!CurrentR1767() || !await TrySend(c,0,574,open,ct) || !CurrentR1767()) return;
                if (!awards.ConfirmDelivery(memberOwner,run.Id,"result-open",openIdentity)) return;
            }

            byte[][] cards = projection.DiregieSingleCardsR1740(awards.Projection(draw));
            for (int i=0;i<cards.Length;i++)
                if (!await PublishDiregieStageR1751(c,awards,memberOwner,run.Id,$"card-{i}",587,cards[i],
                        connectionOwnerR1767,ct) || !CurrentR1767()) return;

            byte[] done = RaidCommandCn115.EncodeState8(6,0);
            if (!await PublishDiregieStageR1751(c,awards,memberOwner,run.Id,"result-done",574,done,
                    connectionOwnerR1767,ct) || !CurrentR1767()) return;
            byte[] deliveredIdentity = DeliveryIdentityR1732(574, done);
            if (!awards.Delivered(memberOwner, run.Id, "reward-delivered", deliveredIdentity) &&
                !awards.ConfirmDelivery(memberOwner, run.Id, "reward-delivered", deliveredIdentity))
                return;
        }

        InvokeSeasonRaidClear(
            settlementAccount,
            settlementCharacter,
            DiregieRaidCn115.RaidId,
            Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(group.Options.NativeOptions) ? "single" : "normal",
            run.Id);
        await InvokeSeasonRaidNotifyAsync(c, settlementAccount, settlementCharacter, ct);
        await adventure!.ExitMichaelaLobby(c,memberOwner.Account,memberOwner.Character,run.Id,ct);
        if (!CurrentR1767() || c.QuestAdventure != null) return;
        byte[] remove = RaidCommandCn115.Remove(group.Key);
        byte[] departure = DeliveryIdentityR1732(578,remove);
        if (PartyRunStoreR1729 == null ||
            !PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                memberOwner,run.Id,"departed",departure,[1],rewardlessDeparture: rewardless)) return;
        try
        {
            if (CurrentR1767())
                await TrySend(c,0,9,PartyCn115.EncodeDisband(
                    unchecked((ushort)group.Key),c.Cn115ServerNo,c.Cn115ChannelNo),ct);
            if (CurrentR1767()) await TrySend(c,0,578,remove,ct);
        }
        finally
        {
            PartyRunSnapshotR1725? snapAfter = PartyRunStoreR1729?.PartySnapshotR1725(memberOwner, run.Id);
            if (snapAfter == null || snapAfter.Closed)
            {
                raids.ReleaseRun(run.Id);
                diregieSingleRunsR1740.Remove(group.Key);
            }
        }
    }
}
