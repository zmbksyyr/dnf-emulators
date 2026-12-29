#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Completes the existing Bakal result/card chain with the same durable
/// per-member acknowledgement used by the later modern raids.  It introduces
/// no packet shape; the receipt is bound to the frozen reward generation.
/// </summary>
internal static class Cn110BakalMemberResultR335
{
    internal static bool Confirmed(ModernRaidRun run, long character) =>
        run.RaidId == 8 && run.Acknowledgements.Contains(character);

    internal static ModernRaidRun Confirm(
        ModernRaidRunStore runs, ModernRaidRun run, string id,
        long account, long character, string process, long connection,
        DateTimeOffset now)
    {
        if (run.RaidId != 8 || !run.IsFinalResult ||
            run.State is not (ModernRaidRun.RunState.Result or ModernRaidRun.RunState.Complete) ||
            run.RewardDraw.Length == 0 || run.FrozenReward.Length == 0 ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            !run.Participants.Contains(character) ||
            !run.Members.Any(member => member.Account == account && member.Character == character) ||
            !run.Acknowledgements.Contains(character) && !run.Owns(account, character, connection))
            throw new InvalidDataException("Bakal result delivery no longer owns this generation");

        if (run.Acknowledgements.Contains(character)) return run;

        string reward = RewardDigest(run);
        var owner = new SpecialDungeonOwner(account, character);
        string operation = $"bakal-member-result-r335:{character}:{process}:{connection}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.PhaseIndex}|{reward}|{process}|{connection}");
        SpecialDungeonCommitResult? committed = runs.Execute(owner, id, operation, identity, now, next =>
        {
            if (next.RaidId != 8 || next.PhaseIndex != run.PhaseIndex ||
                !StringComparer.Ordinal.Equals(RewardDigest(next), reward) ||
                !next.Owns(account, character, connection) ||
                !next.Acknowledge(character) && !next.Acknowledgements.Contains(character))
                throw new InvalidDataException("Bakal result delivery changed");
            return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        });
        if (committed is null)
            throw new InvalidDataException("Bakal result delivery receipt conflicted");
        return runs.Find(owner, id, now)
            ?? throw new InvalidDataException("Committed Bakal member disappeared");
    }

    private static string RewardDigest(ModernRaidRun run)
    {
        byte[] draw = run.RewardDraw;
        byte[] frozen = run.FrozenReward;
        byte[] combined = new byte[checked(draw.Length + frozen.Length + 8)];
        BitConverter.TryWriteBytes(combined.AsSpan(0, 4), run.RaidId);
        BitConverter.TryWriteBytes(combined.AsSpan(4, 4), run.PhaseIndex);
        draw.CopyTo(combined, 8);
        frozen.CopyTo(combined, 8 + draw.Length);
        return Convert.ToHexString(SHA256.HashData(combined));
    }
}

public sealed partial class Cn115RaidPreparation
{
    private static void RestoreBakalResultR335(
        ModernRaidRun run, long character, Delivery sent)
    {
        if (!Cn110BakalMemberResultR335.Confirmed(run, character)) return;
        sent.CardsTown = true;
        sent.Cards = true;
    }

    private async Task<bool> CompleteBakalResultR335Async(
        ModernRaidRun run, string id, CancellationToken ct)
    {
        if (run.RaidId != 8 || !run.Closed || run.State != ModernRaidRun.RunState.Complete)
            return false;
        Cn115RaidDirectory.Snapshot? recruitment = raids.ReturnToRecruitment(run);
        active.Remove(id);
        CompleteModernExitStateR370(id);
        if (recruitment != null)
            await DeliverRecruitmentRosterR88(recruitment, ct);
        return true;
    }
}
