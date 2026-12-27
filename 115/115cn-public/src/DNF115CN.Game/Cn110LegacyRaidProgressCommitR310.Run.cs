#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidProgressCommitR310(long Account, int Phase, string RewardDigest);

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidProgressCommitR310> progressCommitR310 = [];

    internal static void ValidateProgressCommitR310(Checkpoint saved)
    {
        foreach (var pair in saved.ProgressCommitR310)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(m => m.Character == pair.Key);
            Cn110LegacyRaidProgressCommitR310 marker = pair.Value;
            if (member is null || member.Account != marker.Account || marker.Phase < 0 ||
                marker.Phase > saved.PhaseIndex || marker.RewardDigest.Length != 64 ||
                marker.RewardDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
                !saved.Rewards.TryGetValue(marker.Phase, out PhaseReward? reward) ||
                !reward.Committed || !StringComparer.Ordinal.Equals(marker.RewardDigest, RewardDigest(reward)))
                throw new InvalidDataException("Invalid legacy raid progress commit");
        }
    }

    internal void RestoreProgressCommitR310(
        IReadOnlyDictionary<long, Cn110LegacyRaidProgressCommitR310> saved)
    {
        progressCommitR310.Clear();
        foreach (var pair in saved) progressCommitR310.Add(pair.Key, pair.Value);
    }

    internal IReadOnlyDictionary<long, Cn110LegacyRaidProgressCommitR310> CaptureProgressCommitR310() =>
        new Dictionary<long, Cn110LegacyRaidProgressCommitR310>(progressCommitR310);

    internal string ProgressRewardDigestR310(int phase) =>
        rewards.TryGetValue(phase, out PhaseReward? reward) && reward.Committed
            ? RewardDigest(reward) : string.Empty;

    internal bool ProgressCommittedR310(long account, long character, int phase, string digest) =>
        progressCommitR310.GetValueOrDefault(character) ==
        new Cn110LegacyRaidProgressCommitR310(account, phase, digest);

    internal bool ConfirmProgressCommitR310(long account, long character, int phase, string digest)
    {
        if (State != Status.Succeeded || PhaseIndex != phase ||
            !rewards.TryGetValue(phase, out PhaseReward? reward) || !reward.Committed ||
            !StringComparer.Ordinal.Equals(digest, RewardDigest(reward)) ||
            !_members.TryGetValue(character, out Member? member) || member.Account != account ||
            member.Expired || Released.Contains(character) || !RewardEligible(character, phase))
            return false;
        progressCommitR310[character] = new(account, phase, digest);
        return true;
    }

    private static string RewardDigest(PhaseReward reward)
    {
        byte[] combined = new byte[checked(reward.Draw.Length + reward.Plan.Length + 1)];
        combined[0] = reward.Committed ? (byte)1 : (byte)0;
        reward.Draw.CopyTo(combined, 1);
        reward.Plan.CopyTo(combined, 1 + reward.Draw.Length);
        return Convert.ToHexString(SHA256.HashData(combined));
    }
}
