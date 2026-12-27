#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Commits only a complete per-member result delivery.  The receipt identity
/// includes the server process and socket generation, so a partial/old socket
/// can never confirm a replacement connection.  Reward economy remains owned
/// by the pre-existing cards-commit receipt.
/// </summary>
internal static class Cn110ModernRaidMemberDeliveryR123
{
    internal static ModernRaidRun Confirm(
        ModernRaidRunStore runs,
        ModernRaidRun run,
        string id,
        long account,
        long character,
        string process,
        long connection,
        DateTimeOffset now)
    {
        if (run.RaidId is not (12 or 13) || !run.IsFinalResult ||
            run.State is not (ModernRaidRun.RunState.Result or ModernRaidRun.RunState.Complete) ||
            string.IsNullOrWhiteSpace(process) || process.Length != 32 ||
            connection <= 0 || !run.Participants.Contains(character) ||
            !run.Members.Any(m => m.Account == account && m.Character == character) ||
            !run.Acknowledgements.Contains(character) &&
                !run.Owns(account, character, connection))
            throw new InvalidDataException("Modern raid result delivery no longer owns this connection generation");

        if (run.Acknowledgements.Contains(character)) return run;

        var owner = new SpecialDungeonOwner(account, character);
        string key = $"member-result-delivered:{character}:{process}:{connection}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.RaidId}|{run.PhaseIndex}|{process}|{connection}|complete");
        SpecialDungeonCommitResult? committed = runs.Execute(owner, id, key, identity, now, next =>
        {
            if (next.RaidId != run.RaidId || next.PhaseIndex != run.PhaseIndex ||
                !next.Owns(account, character, connection) ||
                !next.Acknowledge(character) && !next.Acknowledgements.Contains(character))
                throw new InvalidDataException("Modern raid member delivery phase changed");
            return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        });
        if (committed == null)
            throw new InvalidDataException("Modern raid member delivery receipt conflicted");
        return runs.Find(owner, id, now)
            ?? throw new InvalidDataException("Committed modern raid member disappeared");
    }
}

public sealed partial class Cn115RaidPreparation
{
    private async System.Threading.Tasks.Task<bool> CompleteModernRaidResultR123Async(
        ModernRaidRun run, string id, System.Threading.CancellationToken ct)
    {
        if (!run.Closed || run.State != ModernRaidRun.RunState.Complete ||
            !(run.IsInae || run.IsNabel && !run.HasAuction))
            return false;
        ReportSeasonRaidClear(run);
        await NotifySeasonRaidAsync(run, ct);
        Cn115RaidDirectory.Snapshot? recruitment = raids.ReturnToRecruitment(run);
        if (run.IsInae && recruitment != null)
        {
            await SendInaePartyDisbandAsync(recruitment, ct);
        }
        active.Remove(id);
        CompleteModernExitStateR370(id);
        if (recruitment != null)
            await DeliverRecruitmentRosterR88(recruitment, ct);
        return true;
    }

    private async System.Threading.Tasks.Task SendInaePartyDisbandAsync(
        Cn115RaidDirectory.Snapshot recruitment, System.Threading.CancellationToken ct)
    {
        byte[] disband = DNF115CN.Protocol.Game.PartyCn115.EncodeDisband(
            unchecked((ushort)(recruitment.Key & 0xFFFFu)),
            recruitment.Server,
            recruitment.Channel);
        foreach (Cn115RaidDirectory.Member m in recruitment.Members.Where(Current))
        {
            if (m.Connection != null)
            {
                await TrySend(m.Connection, 0, 9, disband, ct).ConfigureAwait(false);
            }
        }
    }
}
