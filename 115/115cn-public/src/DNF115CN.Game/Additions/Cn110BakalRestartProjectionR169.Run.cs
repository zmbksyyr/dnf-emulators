#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateBakalProjectionR169(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.BakalProjectionProcessR169 is null;
            if (absent != (member.BakalProjectionConnectionR169 == 0) ||
                absent != (member.BakalProjectionPhaseR169 == -1) ||
                absent != (member.BakalProjectionDigestR169 is null) ||
                !absent && (saved.RaidId != 8 || member.BakalProjectionProcessR169!.Length != 32 ||
                    member.BakalProjectionProcessR169.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.BakalProjectionConnectionR169 <= 0 ||
                    member.BakalProjectionPhaseR169 < 0 ||
                    member.BakalProjectionPhaseR169 > saved.PhaseIndex ||
                    member.BakalProjectionDigestR169!.Length != 64 ||
                    member.BakalProjectionDigestR169.Any(ch => !Uri.IsHexDigit(ch))))
                throw new InvalidDataException("Invalid Bakal projection delivery checkpoint");
        }
    }

    internal string BakalProjectionDigestR169()
    {
        if (RaidId != 8)
            return string.Empty;
        Checkpoint saved = Capture();
        ModernRaidPhase.Checkpoint phase = saved.Phase;
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.RaidId,
            saved.State,
            saved.PhaseIndex,
            // Exclude volatile clock/internal fields (NowMilliseconds, Revision, RandomState,
            // AngerRemainder) so tick-only advances do not invalidate the camp projection.
            DungeonStates = phase.DungeonStates.OrderBy(pair => pair.Key).ToArray(),
            LocationStates = phase.LocationStates.OrderBy(pair => pair.Key).ToArray(),
            Objects = phase.Objects.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Symbols = phase.Symbols.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Timers = phase.Timers
                .OrderBy(timer => timer.Kind)
                .ThenBy(timer => timer.Key)
                .ThenBy(timer => timer.DueMilliseconds)
                .ThenBy(timer => timer.State, StringComparer.Ordinal)
                .ThenBy(timer => timer.PausedAt)
                .ThenBy(timer => timer.WorldGeneration)
                .ToArray(),
            WorldMonsters = phase.WorldMonsters.OrderBy(pair => pair.Key).ToArray(),
            WorldGenerations = phase.WorldGenerations.OrderBy(pair => pair.Key).ToArray(),
            EngagedWorldMonsters = phase.EngagedWorldMonsters.OrderBy(pair => pair.Key).ToArray(),
            Parties = saved.Parties.OrderBy(party => party.Party).ToArray(),
            WorldBattles = saved.WorldBattles.OrderBy(battle => battle.Location).ToArray(),
            DeadMembers = saved.DeadMembers.Order().ToArray(),
            saved.BakalFinaleParty,
            BakalBuffs = saved.BakalBuffs is null ? null : new
            {
                Active = saved.BakalBuffs.Active
                    .OrderBy(item => item.Party)
                    .ThenBy(item => item.Name, StringComparer.Ordinal)
                    .ThenBy(item => item.Until)
                    .ToArray(),
                Charges = saved.BakalBuffs.Charges
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .ToArray(),
                Cooldowns = saved.BakalBuffs.Cooldowns
                    .OrderBy(item => item.Party)
                    .ThenBy(item => item.Name, StringComparer.Ordinal)
                    .ThenBy(item => item.Until)
                    .ToArray(),
                SharedCooldowns = saved.BakalBuffs.SharedCooldowns
                    .OrderBy(pair => pair.Key)
                    .ToArray(),
                saved.BakalBuffs.CastSerial,
                saved.BakalBuffs.LastUsed,
                saved.BakalBuffs.LastParty,
                Rewards = saved.BakalBuffs.Rewards
                    .OrderBy(item => item.Generation)
                    .ToArray()
            }
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    internal bool BakalProjectionDeliveredR169(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest)
    {
        return RaidId == 8 && members.TryGetValue(character, out Member? member) && member.Account == account &&
               member.BakalProjectionPhaseR169 == expectedPhase &&
               member.BakalProjectionProcessR169 == expectedProcess &&
               member.BakalProjectionConnectionR169 == expectedConnection &&
               StringComparer.Ordinal.Equals(member.BakalProjectionDigestR169, expectedDigest);
    }

    internal bool ConfirmBakalProjectionR169(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest)
    {
        if (RaidId != 8 || PhaseIndex != expectedPhase || expectedProcess.Length != 32 ||
            expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) || expectedConnection <= 0 ||
            expectedDigest.Length != 64 || expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(BakalProjectionDigestR169(), expectedDigest) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member))
            return false;

        members[character] = member with
        {
            BakalProjectionProcessR169 = expectedProcess,
            BakalProjectionConnectionR169 = expectedConnection,
            BakalProjectionPhaseR169 = expectedPhase,
            BakalProjectionDigestR169 = expectedDigest
        };
        return true;
    }
}
