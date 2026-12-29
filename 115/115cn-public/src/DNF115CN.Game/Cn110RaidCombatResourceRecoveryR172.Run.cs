#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    internal static void ValidateCombatResourceDeliveryR172(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        {
            bool absent = member.CombatResourceProcessR172 is null;
            if (absent != (member.CombatResourceConnectionR172 == 0) ||
                absent != (member.CombatResourcePhaseR172 == -1) ||
                absent != (member.CombatResourceDigestR172 is null) ||
                !absent && (member.CombatResourceProcessR172!.Length != 32 ||
                    member.CombatResourceProcessR172.Any(ch => !Uri.IsHexDigit(ch)) ||
                    member.CombatResourceConnectionR172 <= 0 ||
                    member.CombatResourcePhaseR172 < 0 ||
                    member.CombatResourcePhaseR172 > saved.PhaseIndex ||
                    member.CombatResourceDigestR172!.Length != 64 ||
                    member.CombatResourceDigestR172.Any(ch => !Uri.IsHexDigit(ch))))
                throw new InvalidDataException("Invalid raid combat-resource delivery checkpoint");
        }
    }

    internal string CombatResourceDigestR172(long character)
    {
        if (!members.ContainsKey(character)) return string.Empty;
        Checkpoint saved = Capture();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.RaidId,
            saved.State,
            saved.PhaseIndex,
            Character = character,
            Dead = saved.DeadMembers.Contains(character),
            PotionsUsed = saved.PotionsUsed.GetValueOrDefault(character),
            PotionsGranted = saved.PotionsGranted.GetValueOrDefault(character),
            DungeonPotion = saved.DungeonPotions.GetValueOrDefault(character),
            InaePhaseRevive = saved.InaePhaseRevives.GetValueOrDefault(character)
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    internal bool CombatResourceDeliveredR172(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest)
    {
        return members.TryGetValue(character, out Member? member) && member.Account == account &&
            member.CombatResourcePhaseR172 == expectedPhase &&
            member.CombatResourceProcessR172 == expectedProcess &&
            member.CombatResourceConnectionR172 == expectedConnection &&
            StringComparer.Ordinal.Equals(member.CombatResourceDigestR172, expectedDigest);
    }

    internal bool ConfirmCombatResourceDeliveryR172(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest)
    {
        if (State is not (RunState.Fighting or RunState.Intermission) ||
            PhaseIndex != expectedPhase || expectedProcess.Length != 32 ||
            expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) || expectedConnection <= 0 ||
            expectedDigest.Length != 64 || expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(CombatResourceDigestR172(character), expectedDigest) ||
            !Owns(account, character, expectedConnection) ||
            !members.TryGetValue(character, out Member? member))
            return false;

        members[character] = member with
        {
            CombatResourceProcessR172 = expectedProcess,
            CombatResourceConnectionR172 = expectedConnection,
            CombatResourcePhaseR172 = expectedPhase,
            CombatResourceDigestR172 = expectedDigest
        };
        return true;
    }
}
