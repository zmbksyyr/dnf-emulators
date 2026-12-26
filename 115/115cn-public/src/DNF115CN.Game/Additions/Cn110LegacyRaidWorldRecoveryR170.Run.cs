#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110LegacyRaidWorldDeliveryR170(
    long Account,
    int Phase,
    string Process,
    long Connection,
    string Digest);

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Cn110LegacyRaidWorldDeliveryR170> worldDeliveryR170 = new();

    internal static void ValidateWorldDeliveryR170(Checkpoint saved)
    {
        foreach ((long character, Cn110LegacyRaidWorldDeliveryR170 delivery) in saved.WorldDeliveryR170)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null || member.Account != delivery.Account || delivery.Phase < 0 ||
                delivery.Phase > saved.PhaseIndex || delivery.Process.Length != 32 ||
                delivery.Process.Any(ch => !Uri.IsHexDigit(ch)) || delivery.Connection <= 0 ||
                delivery.Digest.Length != 64 || delivery.Digest.Any(ch => !Uri.IsHexDigit(ch)) ||
                saved.Phase is null)
                throw new InvalidDataException("Invalid legacy raid world-delivery checkpoint");
        }
    }

    internal void RestoreWorldDeliveryR170(
        IReadOnlyDictionary<long, Cn110LegacyRaidWorldDeliveryR170> saved)
    {
        worldDeliveryR170.Clear();
        foreach ((long character, Cn110LegacyRaidWorldDeliveryR170 delivery) in saved)
            worldDeliveryR170.Add(character, delivery);
    }

    internal static object? CanonicalLegacyPhase(RaidPhase.Checkpoint? phase)
    {
        if (phase is null)
            return null;
        // Exclude volatile clock/internal fields (Now, Revision, RandomState) so
        // tick-only advances do not invalidate R170/R700 receipts or stamps.
        return new
        {
            phase.Version,
            phase.RulesHash,
            phase.Cleared,
            Symbols = phase.Symbols.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            States = phase.States.OrderBy(pair => pair.Key).ToArray(),
            Occupants = phase.Occupants
                .OrderBy(pair => pair.Key)
                .Select(pair => new { pair.Key, Value = pair.Value.Order().ToArray() })
                .ToArray(),
            Timers = phase.Timers
                .OrderBy(timer => timer.Kind)
                .ThenBy(timer => timer.Key)
                .ThenBy(timer => timer.DueMilliseconds)
                .ThenBy(timer => timer.ReservedState, StringComparer.Ordinal)
                .ToArray(),
            Effects = phase.Effects
                .OrderBy(effect => effect.Kind, StringComparer.Ordinal)
                .ThenBy(effect => effect.Dungeon)
                .ThenBy(effect => effect.Value)
                .ThenBy(effect => effect.AtMilliseconds)
                .ToArray(),
            phase.OzmaCounterStartedAt,
            OzmaSpecialGenerations = phase.OzmaSpecialGenerations.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            OzmaStateChanges = phase.OzmaStateChanges
                .OrderBy(change => change.Revision)
                .ThenBy(change => change.Dungeon)
                .ThenBy(change => change.Previous, StringComparer.Ordinal)
                .ThenBy(change => change.State, StringComparer.Ordinal)
                .ToArray(),
            FiendWarAreas = phase.FiendWarAreas.OrderBy(area => area.Id).ToArray(),
            phase.FiendWarFailed,
            phase.FiendWarSinglePlayer,
            phase.SirocoSinglePlayer,
            SirocoSoloClears = phase.SirocoSoloClears.Order().ToArray(),
            AuthoredSets = phase.AuthoredSets.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            phase.FiendWarBaseThreatened,
            phase.FiendWarGroggyStarted,
            FiendWarRecoveryReports = phase.FiendWarRecoveryReports.Order(StringComparer.Ordinal).ToArray(),
            FiendWarPlanetReports = phase.FiendWarPlanetReports.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            phase.FiendWarMerchant,
            FiendWarPendingMoves = phase.FiendWarPendingMoves.OrderBy(pair => pair.Key).ToArray()
        };
    }

    internal string WorldDigestR170()
    {
        Checkpoint saved = Capture();
        object mode = _pvf.IsFiendWar
            ? new
            {
                Family = "fiend-war",
                saved.FiendWarPartyAreas,
                saved.FiendWarRetreats,
                saved.FiendWarBasePlacements,
                saved.FiendWarPlacements
            }
            : _pvf.IsPrey
                ? new { Family = "prey", saved.PreyOrders }
                : _pvf.IsOzma
                    ? new { Family = "ozma", saved.Sanity, saved.OzmaInner, saved.OzmaOrders }
                    : new { Family = _pvf.Kind.ToString() };
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.RaidType,
            saved.Mode,
            saved.State,
            saved.PhaseIndex,
            saved.Deadline,
            saved.RaidDeadline,
            Phase = CanonicalLegacyPhase(saved.Phase),
            saved.MapOrders,
            saved.Battles,
            saved.BattleDeadlines,
            saved.BattleCoins,
            saved.Deaths,
            saved.ClearedDungeons,
            saved.EnteredDungeons,
            saved.RevivedCharacters,
            saved.GroundDrops,
            saved.DungeonPotions,
            ModeState = mode
        });
        return Convert.ToHexString(SHA256.HashData(body));
    }

    internal bool WorldDeliveryDeliveredR170(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest) =>
        _members.TryGetValue(character, out Member? member) &&
        member.Account == account &&
        worldDeliveryR170.TryGetValue(character, out Cn110LegacyRaidWorldDeliveryR170? delivery) &&
        delivery == new Cn110LegacyRaidWorldDeliveryR170(
            account, expectedPhase, expectedProcess, expectedConnection, expectedDigest);

    internal bool ConfirmWorldDeliveryR170(
        long account, long character, int expectedPhase, string expectedProcess,
        long expectedConnection, string expectedDigest)
    {
        Member? member = Find(character);
        if (member is null || member.Account != account || member.Expired ||
            member.DisconnectedAt.HasValue || member.Connection != expectedConnection ||
            Phase is null || PhaseIndex != expectedPhase ||
            State is not (Status.Fighting or Status.Intermission) ||
            expectedProcess.Length != 32 || expectedProcess.Any(ch => !Uri.IsHexDigit(ch)) ||
            expectedConnection <= 0 || expectedDigest.Length != 64 ||
            expectedDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !string.Equals(WorldDigestR170(), expectedDigest, StringComparison.Ordinal))
            return false;

        worldDeliveryR170[character] = new Cn110LegacyRaidWorldDeliveryR170(
            account, expectedPhase, expectedProcess, expectedConnection, expectedDigest);
        return true;
    }
}
