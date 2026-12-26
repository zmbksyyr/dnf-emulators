using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Durable Mist-raid settlement projection.  It is deliberately produced only
/// by the existing cards-commit transaction; entering/leaving a raid never
/// creates a report or advances the hard-clear counter.
/// </summary>
public static class Cn110MistRaidSettlement
{
    public sealed record Member(long Account, long Character, byte Seat, bool Participated,
        bool RewardEligible, int PhaseClears);

    public sealed record Report(Guid Run, int Raid, string Difficulty, int Phase,
        bool Success, Member[] Members);

    public static byte[] CommitResponse(ModernRaidRun run)
    {
        if (run.RaidId != 11)
            return [1];
        if (run.State != ModernRaidRun.RunState.Result || !run.IsFinalResult ||
            run.RewardDraw.Length == 0 || run.FrozenReward.Length == 0)
            throw new InvalidOperationException("Mist battle report requires a committed final result");

        return JsonSerializer.SerializeToUtf8Bytes(new Report(
            run.Id, run.RaidId, run.Difficulty, run.PhaseIndex, Success: true,
            run.Members.OrderBy(m => m.Seat).Select(m => new Member(
                m.Account, m.Character, m.Seat,
                run.Participants.Contains(m.Character),
                run.RewardEligible(m.Character),
                run.Clears(m.Character, run.PhaseIndex))).ToArray()));
    }

    public static bool EarnsHardTitle(ModernRaidRun run, SpecialDungeonOwner owner)
        => run.RaidId == 11 && run.Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase) &&
           run.IsFinalResult && run.RewardEligible(owner.Character);
}
