#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidCombatResourceR294(
    int Phase, string Process, long Connection, string Digest);

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidCombatResourceR294> combatResourceR294 = [];

    internal static void ValidateCombatResourceR294(Checkpoint saved)
    {
        foreach (var pair in saved.CombatResourceR294)
        {
            Cn110LegacyRaidCombatResourceR294 marker = pair.Value;
            if (!saved.Members.Any(m => m.Character == pair.Key) || marker.Phase < 0 ||
                marker.Phase > saved.PhaseIndex || marker.Process.Length != 32 ||
                marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                marker.Digest.Length != 64 || marker.Digest.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid legacy raid combat-resource delivery");
        }
    }

    internal void RestoreCombatResourceR294(
        IReadOnlyDictionary<long, Cn110LegacyRaidCombatResourceR294> saved)
    {
        combatResourceR294.Clear();
        foreach (var pair in saved) combatResourceR294.Add(pair.Key, pair.Value);
    }

    internal IReadOnlyDictionary<long, Cn110LegacyRaidCombatResourceR294> CaptureCombatResourceR294() =>
        new Dictionary<long, Cn110LegacyRaidCombatResourceR294>(combatResourceR294);

    internal string CombatResourceDigestR294(long character)
    {
        if (!_members.ContainsKey(character)) return string.Empty;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            RaidType,
            State,
            PhaseIndex,
            Character = character,
            Dead = Deaths.Contains(character),
            Revived = RevivedCharacters.Contains(character),
            Potion = dungeonPotions.GetValueOrDefault(character),
            Sanity = Sanity?.Capture()
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal bool CombatResourceDeliveredR294(long account, long character, int phase,
        string process, long connection, string digest) =>
        _members.TryGetValue(character, out Member? member) && member.Account == account &&
        combatResourceR294.GetValueOrDefault(character) is { } marker &&
        marker == new Cn110LegacyRaidCombatResourceR294(phase, process, connection, digest);

    internal bool ConfirmCombatResourceR294(long account, long character, int phase,
        string process, long connection, string digest)
    {
        if (State is not (Status.Fighting or Status.Intermission) || PhaseIndex != phase ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            digest.Length != 64 || digest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(CombatResourceDigestR294(character), digest) ||
            !_members.TryGetValue(character, out Member? member) || member.Account != account ||
            member.Connection != connection || member.Expired || member.DisconnectedAt.HasValue)
            return false;
        combatResourceR294[character] = new(phase, process, connection, digest);
        return true;
    }
}
