#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Rebuilds the per-member Mist reward entitlement from the durable
/// cards-commit receipt.  Old receipts whose response was the legacy one-byte
/// acknowledgement remain readable, while new reports are checked against the
/// restored run before any reconnect delivery is attempted.
/// </summary>
internal static class Cn110RaidMemberRewardRecoveryR58
{
    internal static Cn110MistRaidSettlement.Report? Read(
        ModernRaidRunStore runs, ModernRaidRun run, string id)
    {
        if (run.RaidId != 11 || run.State != ModernRaidRun.RunState.Result ||
            run.RewardDraw.Length == 0 || run.FrozenReward.Length == 0)
            return null;

        ModernRaidRun.Member anchor = run.Members.First();
        var actor = new SpecialDungeonOwner(anchor.Account, anchor.Character);
        SpecialDungeonCommitResult? receipt = runs.Receipt(
            actor, id, "cards-commit", Encoding.UTF8.GetBytes("cards-commit"));
        if (receipt is null)
            throw new InvalidDataException("Missing committed raid reward receipt");
        if (receipt.Response.Length == 1)
            return null; // Pre-R55 save; reward draw/frozen economy remain authoritative.

        Cn110MistRaidSettlement.Report report;
        try
        {
            report = JsonSerializer.Deserialize<Cn110MistRaidSettlement.Report>(receipt.Response)
                ?? throw new InvalidDataException("Empty committed Mist result report");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Invalid committed Mist result report", ex);
        }

        if (report.Run != run.Id || report.Raid != run.RaidId ||
            report.Difficulty != run.Difficulty || report.Phase != run.PhaseIndex ||
            !report.Success || report.Members.Length != run.Members.Count)
            throw new InvalidDataException("Committed Mist result differs from restored run");

        foreach (ModernRaidRun.Member saved in run.Members)
        {
            Cn110MistRaidSettlement.Member? member = report.Members.SingleOrDefault(m =>
                m.Account == saved.Account && m.Character == saved.Character && m.Seat == saved.Seat);
            if (member is null ||
                member.Participated != run.Participants.Contains(saved.Character) ||
                member.RewardEligible != run.RewardEligible(saved.Character) ||
                member.PhaseClears != run.Clears(saved.Character, run.PhaseIndex))
                throw new InvalidDataException("Committed Mist member entitlement differs from restored run");
        }
        return report;
    }

    internal static bool Owns(Cn110MistRaidSettlement.Report? report, long account, long character) =>
        report is null || report.Members.Any(m => m.Account == account && m.Character == character);
}
