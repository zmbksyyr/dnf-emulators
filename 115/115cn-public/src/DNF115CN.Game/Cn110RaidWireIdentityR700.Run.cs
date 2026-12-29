#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DNF115CN.Game.SpecialDungeons;

public sealed record Cn110RaidWireIdentityR700(
    long Account, int Phase, string Process, long Connection,
    string IdentityStamp, ushort Opcode, string PayloadDigest);

public sealed partial class ModernRaidRun
{
    internal static void ValidateWireIdentityR700(Checkpoint saved)
    {
        foreach (Member member in saved.Members)
        foreach ((string kind, Cn110RaidWireIdentityR700 marker) in member.WireIdentityR700)
            if (string.IsNullOrWhiteSpace(kind) || kind.Length > 96 || marker.Account != member.Account ||
                marker.Phase < 0 || marker.Phase > saved.PhaseIndex || marker.Process.Length != 32 ||
                marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                marker.IdentityStamp.Length != 64 || marker.IdentityStamp.Any(ch => !Uri.IsHexDigit(ch)) ||
                marker.Opcode == 0 || marker.PayloadDigest.Length != 64 ||
                marker.PayloadDigest.Any(ch => !Uri.IsHexDigit(ch)))
                throw new InvalidDataException("Invalid modern raid wire identity checkpoint");
    }

    private static object CanonicalModernPhaseForWireR700(ModernRaidPhase.Checkpoint phase) => new
    {
        // Exclude volatile clock/internal fields (NowMilliseconds, Revision, RandomState,
        // AngerRemainder, Nabel.DreamRemainder) so tick-only advances keep wire identity stable.
        phase.RulesFingerprint,
        phase.Cleared,
        phase.Failed,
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
        UnsupportedActions = phase.UnsupportedActions.Order(StringComparer.Ordinal).ToArray(),
        phase.PendingEffects,
        WorldMonsters = phase.WorldMonsters.OrderBy(pair => pair.Key).ToArray(),
        phase.WorldReservations,
        phase.WorldSerial,
        WorldGenerations = phase.WorldGenerations.OrderBy(pair => pair.Key).ToArray(),
        EngagedWorldMonsters = phase.EngagedWorldMonsters.OrderBy(pair => pair.Key).ToArray(),
        Nabel = phase.Nabel is null ? null : phase.Nabel with { DreamRemainder = 0 },
        phase.Inae
    };

    private static object? CanonicalBakalBuffsForWireR700(BakalBuffState.Checkpoint? buffs) =>
        buffs is null ? null : new
        {
            Pairs = buffs.Pairs.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Rewards = buffs.Rewards.OrderBy(item => item.Generation).ToArray(),
            Active = buffs.Active
                .OrderBy(item => item.Party)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Until)
                .ToArray(),
            Charges = buffs.Charges.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Cooldowns = buffs.Cooldowns
                .OrderBy(item => item.Party)
                .ThenBy(item => item.Name, StringComparer.Ordinal)
                .ThenBy(item => item.Until)
                .ToArray(),
            SharedCooldowns = buffs.SharedCooldowns.OrderBy(pair => pair.Key).ToArray(),
            buffs.CastSerial,
            buffs.LastUsed,
            buffs.LastParty
        };

    internal string WireIdentityStampR700()
    {
        Checkpoint saved = Capture();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.Id, saved.RaidId, saved.Content, saved.RulesHash, saved.Difficulty,
            saved.State, saved.PhaseIndex,
            Phase = CanonicalModernPhaseForWireR700(saved.Phase),
            saved.ActiveDungeons,
            Members = saved.Members.Select(member => new
            {
                member.Account, member.Character, member.Connection, member.Seat,
                member.Party, member.Expired, member.Withdrawn
            }).ToArray(),
            saved.Participants, saved.Acknowledgements, saved.Deadline, saved.PhaseBreakAt,
            saved.MapOrders, saved.PhaseStartedAt, saved.BattleMembers, saved.WorldBattles,
            saved.Parties, saved.DeadMembers, saved.Auction, saved.PotionsUsed,
            saved.PotionsGranted, saved.DungeonPotions,
            BakalBuffs = CanonicalBakalBuffsForWireR700(saved.BakalBuffs),
            saved.MistChoices, saved.MistActors, saved.MistStaticBattles,
            saved.MistDungeonClears, saved.MistRooms, saved.MistRelays,
            saved.MistElements, saved.MistBeastPulses, saved.MistWeatherPulses,
            saved.MistTerminusPulses, saved.InaeVisits, saved.InaePendingMoves,
            saved.InaePhaseRevives
        });
        return Convert.ToHexString(SHA256.HashData(body));
    }

    internal bool WireDeliveredR700(long account, long character, string kind, int phase,
        string process, long connection, string identityStamp, ushort opcode, string payloadDigest) =>
        members.TryGetValue(character, out Member? member) && member.Account == account &&
        member.WireIdentityR700.TryGetValue(kind, out Cn110RaidWireIdentityR700? marker) &&
        marker == new Cn110RaidWireIdentityR700(account, phase, process, connection,
            identityStamp, opcode, payloadDigest);

    internal bool ConfirmWireIdentityR700(long account, long character, string kind, int phase,
        string process, long connection, string identityStamp, ushort opcode, string payloadDigest)
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 96 || PhaseIndex != phase ||
            process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) || connection <= 0 ||
            identityStamp.Length != 64 || identityStamp.Any(ch => !Uri.IsHexDigit(ch)) || opcode == 0 ||
            payloadDigest.Length != 64 || payloadDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(WireIdentityStampR700(), identityStamp) ||
            !Owns(account, character, connection) || !members.TryGetValue(character, out Member? member))
            return false;
        var markers = new Dictionary<string, Cn110RaidWireIdentityR700>(member.WireIdentityR700)
        {
            [kind] = new(account, phase, process, connection, identityStamp, opcode, payloadDigest)
        };
        members[character] = member with { WireIdentityR700 = markers };
        return true;
    }
}

public sealed partial class RaidRun
{
    private readonly Dictionary<long, Dictionary<string, Cn110RaidWireIdentityR700>> wireIdentityR700 = [];

    internal static void ValidateWireIdentityR700(Checkpoint saved)
    {
        foreach ((long character, Dictionary<string, Cn110RaidWireIdentityR700> markers) in saved.WireIdentityR700)
        {
            MemberCheckpoint? member = saved.Members.SingleOrDefault(candidate => candidate.Character == character);
            if (member is null) throw new InvalidDataException("Invalid legacy raid wire identity member");
            foreach ((string kind, Cn110RaidWireIdentityR700 marker) in markers)
                if (string.IsNullOrWhiteSpace(kind) || kind.Length > 96 || marker.Account != member.Account ||
                    marker.Phase < 0 || marker.Phase > saved.PhaseIndex || marker.Process.Length != 32 ||
                    marker.Process.Any(ch => !Uri.IsHexDigit(ch)) || marker.Connection <= 0 ||
                    marker.IdentityStamp.Length != 64 || marker.IdentityStamp.Any(ch => !Uri.IsHexDigit(ch)) ||
                    marker.Opcode == 0 || marker.PayloadDigest.Length != 64 ||
                    marker.PayloadDigest.Any(ch => !Uri.IsHexDigit(ch)))
                    throw new InvalidDataException("Invalid legacy raid wire identity checkpoint");
        }
    }

    internal void RestoreWireIdentityR700(
        IReadOnlyDictionary<long, Dictionary<string, Cn110RaidWireIdentityR700>> saved)
    {
        wireIdentityR700.Clear();
        foreach ((long character, Dictionary<string, Cn110RaidWireIdentityR700> markers) in saved)
            wireIdentityR700.Add(character, new(markers));
    }

    internal string WireIdentityStampR700()
    {
        Checkpoint saved = Capture();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            saved.Id, saved.Key, saved.Leader, saved.Mode, saved.Route, saved.State,
            saved.PhaseIndex, saved.Deadline, saved.PhaseStartedAt, saved.Paid,
            Members = saved.Members.Select(member => new
            {
                member.Account, member.Character, member.Party, member.Connection,
                member.Disconnected, member.Expired, member.Clears, member.RetryAfter,
                member.PreySlot, member.GroupRetryAfter
            }).ToArray(),
            saved.Captains, saved.Battles, Phase = CanonicalLegacyPhase(saved.Phase), saved.MapOrders, saved.RulesHash,
            saved.RaidType, saved.Rewards, saved.ResultStartedAt, saved.MovieFinished,
            saved.Auction, saved.Released, saved.Departures, saved.BattleDeadlines,
            saved.BattleCoins, saved.PreyOrders, saved.Deaths, saved.ClearedDungeons,
            saved.EnteredDungeons, saved.RevivedCharacters, saved.Sanity, saved.OzmaInner,
            saved.GroundDrops, saved.DungeonPotions, saved.RaidDeadline, saved.OzmaOrders,
            saved.FiendWarPartyAreas, saved.FiendWarRetreats,
            saved.FiendWarBasePlacements, saved.FiendWarPlacements
        });
        return Convert.ToHexString(SHA256.HashData(body));
    }

    internal bool WireDeliveredR700(long account, long character, string kind, int phase,
        string process, long connection, string identityStamp, ushort opcode, string payloadDigest) =>
        wireIdentityR700.TryGetValue(character, out Dictionary<string, Cn110RaidWireIdentityR700>? markers) &&
        markers.TryGetValue(kind, out Cn110RaidWireIdentityR700? marker) &&
        marker == new Cn110RaidWireIdentityR700(account, phase, process, connection,
            identityStamp, opcode, payloadDigest);

    internal bool ConfirmWireIdentityR700(long account, long character, string kind, int phase,
        string process, long connection, string identityStamp, ushort opcode, string payloadDigest)
    {
        Member? member = Find(character);
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 96 || PhaseIndex != phase ||
            member is null || member.Account != account || member.Connection != connection || member.Expired ||
            member.DisconnectedAt.HasValue || process.Length != 32 || process.Any(ch => !Uri.IsHexDigit(ch)) ||
            connection <= 0 || identityStamp.Length != 64 || identityStamp.Any(ch => !Uri.IsHexDigit(ch)) ||
            opcode == 0 || payloadDigest.Length != 64 || payloadDigest.Any(ch => !Uri.IsHexDigit(ch)) ||
            !StringComparer.Ordinal.Equals(WireIdentityStampR700(), identityStamp)) return false;
        if (!wireIdentityR700.TryGetValue(character, out Dictionary<string, Cn110RaidWireIdentityR700>? markers))
            wireIdentityR700.Add(character, markers = []);
        markers[kind] = new(account, phase, process, connection, identityStamp, opcode, payloadDigest);
        return true;
    }
}
