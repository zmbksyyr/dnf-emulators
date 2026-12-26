#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110ModernRaidProgressCommitR311(
    long Account, int Phase, string RewardDigest);

public sealed partial class ModernRaidRun
{
    private readonly Dictionary<long, Cn110ModernRaidProgressCommitR311> progressCommitR311 = [];

    internal static void ValidateProgressCommitR311(Checkpoint saved)
    {
        foreach (var pair in saved.ProgressCommitR311)
        {
            Member? member = saved.Members.SingleOrDefault(m => m.Character == pair.Key);
            var marker = pair.Value;
            if (member is null || member.Account != marker.Account || marker.Phase < 0 ||
                marker.Phase > saved.PhaseIndex || marker.RewardDigest.Length != 64 ||
                marker.RewardDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
                saved.FrozenReward.Length == 0 || saved.RewardDraw.Length == 0 ||
                !StringComparer.Ordinal.Equals(marker.RewardDigest, RewardDigest(saved)))
                throw new InvalidDataException("Invalid modern raid progress commit");
        }
    }

    internal void RestoreProgressCommitR311(
        IReadOnlyDictionary<long, Cn110ModernRaidProgressCommitR311> saved)
    {
        progressCommitR311.Clear();
        foreach (var pair in saved) progressCommitR311.Add(pair.Key, pair.Value);
    }

    internal IReadOnlyDictionary<long, Cn110ModernRaidProgressCommitR311> CaptureProgressCommitR311() =>
        new Dictionary<long, Cn110ModernRaidProgressCommitR311>(progressCommitR311);

    internal string ProgressRewardDigestR311() =>
        FrozenReward.Length != 0 && RewardDraw.Length != 0 ? RewardDigest(Capture()) : string.Empty;

    internal bool ProgressCommittedR311(long account, long character, int phase, string digest) =>
        progressCommitR311.GetValueOrDefault(character) ==
        new Cn110ModernRaidProgressCommitR311(account, phase, digest);

    internal bool ConfirmProgressCommitR311(long account, long character, int phase, string digest)
    {
        if (State is not (RunState.Result or RunState.Complete) || PhaseIndex != phase ||
            !StringComparer.Ordinal.Equals(digest, ProgressRewardDigestR311()) ||
            !members.TryGetValue(character, out Member? member) || member.Account != account ||
            member.Expired || ReleasedFromRecruitment(member) || !RewardEligible(character))
            return false;
        progressCommitR311[character] = new(account, phase, digest);
        return true;
    }

    private static string RewardDigest(Checkpoint saved)
    {
        byte[] combined = new byte[checked(saved.RewardDraw.Length + saved.FrozenReward.Length + 8)];
        BitConverter.TryWriteBytes(combined.AsSpan(0, 4), saved.RaidId);
        BitConverter.TryWriteBytes(combined.AsSpan(4, 4), saved.PhaseIndex);
        saved.RewardDraw.CopyTo(combined, 8);
        saved.FrozenReward.CopyTo(combined, 8 + saved.RewardDraw.Length);
        return Convert.ToHexString(SHA256.HashData(combined));
    }
}
