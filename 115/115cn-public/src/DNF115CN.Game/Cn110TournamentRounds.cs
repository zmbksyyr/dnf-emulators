using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110TournamentRounds
{
    public sealed record Plan(uint BonusExperience, CharacterFatigueConsumption? NextRoundFatigue);

    // Native C39: rounds 0..2 pay for the next fight. Round 3 adds the
    // authored four-win reward to the same kill receipt, after ordinary XP.
    public static Plan Prepare(QuestAdventureState run, CharacterRecord character, uint killExperience,
        PvfQuestRewards rewards, Cn115Fatigue? fatigue, DateTimeOffset now)
    {
        var policy = run.Profile.Tournament?.Admission;
        if (policy == null) return new(0, null);
        var tournament = run.Tournament ?? throw new InvalidDataException("Tournament runtime is missing");
        int round = tournament.CompletedRounds;
        if (round < 0 || round > 3 || policy.RoundExperience.Length != 5)
            throw new InvalidDataException("Invalid tournament round state");
        if (round < 3)
        {
            var charge = fatigue?.QuoteMinimum(character.AccountId, character.Id, policy.Fatigue, policy.Fatigue, now)
                ?? throw new InvalidDataException("Tournament round fatigue unavailable");
            return new(0, charge);
        }
        if (character.Level >= 115 || run.Profile.DisableExperience || run.Abyss != null) return new(0, null);
        long room = Math.Max(0L, checked(rewards.MaximumExperience(115) - character.Experience - killExperience));
        return new(checked((uint)Math.Min(policy.RoundExperience[4], room)), null);
    }

    public static void Committed(QuestAdventureState run, Plan plan)
    {
        if (run.Profile.Tournament?.Admission != null && run.Tournament?.CompletedRounds == 3)
            run.Tournament.RewardExperience = plan.BonusExperience;
    }

    // Native N374: the uint following round-count is the actual capped bonus,
    // not total monster XP. Preserve the existing card layout and protocol DLL.
    public static byte[] Rewards(QuestTournamentRun tournament)
    {
        var payload = TournamentCn115.Rewards(tournament.Cards);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1, 4), tournament.RewardExperience);
        return payload;
    }
}
