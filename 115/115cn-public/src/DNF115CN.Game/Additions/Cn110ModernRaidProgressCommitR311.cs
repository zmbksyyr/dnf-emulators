#nullable enable
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> PublishModernRaidProgressR311Async(
        ModernRaidRun run, string id, GameConnectionState connection,
        long account, long character, bool genericDungeonSpec, CancellationToken ct)
    {
        if (!run.RewardEligible(character)) return true;
        string digest = run.ProgressRewardDigestR311();
        if (digest.Length == 0) return false;
        if (run.ProgressCommittedR311(account, character, run.PhaseIndex, digest)) return true;
        if (adventure is null || !await adventure.NotifyCn110RaidProgressR180Async(
                connection, account, character, id, run.RaidId, run.PhaseIndex,
                run.Difficulty, run.IsInae, genericDungeonSpec, sharedPlay: false, ct))
            return false;

        int phase = run.PhaseIndex;
        string key = $"modern-progress-r311:{character}:{phase}:{digest}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{run.RaidId}|{account}|{character}|{phase}|{digest}");
        try
        {
            bool committed = runs.Execute(new SpecialDungeonOwner(account, character), id,
                key, identity, Clock.GetUtcNow(), next =>
                {
                    if (!next.ConfirmProgressCommitR311(account, character, phase, digest))
                        throw new InvalidDataException("Modern raid progress settlement changed");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                }) is not null;
            if (committed) run.ConfirmProgressCommitR311(account, character, phase, digest);
            return committed;
        }
        catch (InvalidDataException) { return false; }
    }
}
