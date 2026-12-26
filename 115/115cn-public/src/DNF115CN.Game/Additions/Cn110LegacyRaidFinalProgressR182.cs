#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyRaidPreparation
{
    private async Task<bool> PublishLegacyRaidFinalProgressR182Async(
        RaidRun run,
        GameConnectionState connection,
        ResultDelivery sent,
        CancellationToken ct)
    {
        if (sent.ProgressR182) return true;
        if (run.State != RaidRun.Status.Succeeded || adventure is null ||
            connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            !run.Members.Any(m => m.Account == account && m.Character == character &&
                !m.Expired && !run.Released.Contains(m.Character)) ||
            run.RewardFor(run.PhaseIndex)?.Committed != true)
            return false;

        if (!run.RewardEligible(character, run.PhaseIndex))
        {
            sent.ProgressR182 = true;
            return true;
        }

        string rewardDigest = run.ProgressRewardDigestR310(run.PhaseIndex);
        if (run.ProgressCommittedR310(account, character, run.PhaseIndex, rewardDigest))
        {
            sent.ProgressR182 = true;
            return true;
        }

        string difficulty = run.Rules.Mode switch
        {
            RaidRules.Mode.Normal => "normal",
            RaidRules.Mode.Hard => "hard",
            RaidRules.Mode.Guide => "guide",
            RaidRules.Mode.Squad => "squad",
            _ => throw new InvalidOperationException("Unknown legacy raid mode")
        };
        bool projected = await adventure.NotifyCn110RaidProgressR180Async(
            connection, account, character, run.Id.ToString("N"), run.RaidType,
            run.PhaseIndex, difficulty, inae: false,
            genericDungeonSpec: false, sharedPlay: true, ct);
        sent.ProgressR182 = projected && ConfirmLegacyProgressCommitR310(run, connection);
        return sent.ProgressR182;
    }
}
