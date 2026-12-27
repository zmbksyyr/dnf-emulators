#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Persists that one concrete Mist connection generation received the existing
/// world reconstruction chain.  The digest deliberately covers the durable VM
/// state (including opaque weather/terminus observations) without assigning a
/// client packet or semantic meaning to those four authored values.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private bool ConfirmMistWorldProjectionR124(
        ModernRaidRun run,
        string id,
        GameConnectionState connection)
    {
        if (run.RaidId != 11 || run.State is not
                (ModernRaidRun.RunState.Waiting or ModernRaidRun.RunState.Fighting) ||
            string.IsNullOrWhiteSpace(process) || process.Length != 32 ||
            connection.ConnectionId <= 0 ||
            !connection.Session.AccountId.HasValue ||
            !connection.Session.SelectedCharacterId.HasValue)
            return false;

        long account = connection.Session.AccountId.Value;
        long character = connection.Session.SelectedCharacterId.Value;
        if (!run.Owns(account, character, connection.ConnectionId) ||
            !run.ActiveMembers.Any(member =>
                member.Account == account && member.Character == character))
            return false;

        int phase = run.PhaseIndex;
        string digest = MistWorldProjectionDigestR124(run);
        string key = $"mist-world-projected:{character}:{phase}:{process}:{connection.ConnectionId}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{phase}|{process}|{connection.ConnectionId}|{digest}");
        var owner = new SpecialDungeonOwner(account, character);

        try
        {
            SpecialDungeonCommitResult? committed = runs.Execute(
                owner, id, key, identity, Clock.GetUtcNow(), next =>
                {
                    if (next.RaidId != 11 || next.PhaseIndex != phase ||
                        next.State is not (ModernRaidRun.RunState.Waiting or ModernRaidRun.RunState.Fighting) ||
                        !next.Owns(account, character, connection.ConnectionId) ||
                        !StringComparer.Ordinal.Equals(digest, MistWorldProjectionDigestR124(next)))
                        throw new InvalidDataException("Mist world changed during connection projection");
                    return new ModernRaidRunStore.Transition(
                        [1], Array.Empty<SpecialDungeonEconomy>());
                });
            return committed is not null;
        }
        catch (InvalidDataException)
        {
            // A concurrent VM transition invalidates this projection.  The next
            // normal Publish pass rebuilds from the newer durable checkpoint.
            return false;
        }
    }

    private static string MistWorldProjectionDigestR124(ModernRaidRun run)
    {
        var snapshot = new
        {
            run.RaidId,
            run.PhaseIndex,
            State = (int)run.State,
            Deadline = run.Deadline?.ToUnixTimeMilliseconds(),
            Symbols = run.RuntimePhase.Symbols
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new { pair.Key, pair.Value })
                .ToArray(),
            Dungeons = run.RuntimePhase.DungeonStates
                .OrderBy(pair => pair.Key)
                .Select(pair => new { pair.Key, pair.Value })
                .ToArray(),
            Parties = run.Parties.OrderBy(party => party.Party).ToArray(),
            Members = run.ActiveMembers.OrderBy(member => member.Seat)
                .Select(member => new
                {
                    member.Seat,
                    member.Account,
                    member.Character,
                    member.Party,
                    Element = run.MistElement(member.Character)
                }).ToArray(),
            Choices = run.MistChoices.OrderBy(choice => choice.Character).ToArray(),
            Rooms = run.MistRooms.OrderBy(room => room.Character).ToArray(),
            Actors = run.MistActors.OrderBy(actor => actor.Dungeon).ToArray(),
            StaticBattles = run.MistStaticBattles.OrderBy(battle => battle.Dungeon).ToArray(),
            BeastPulses = run.MistBeastPulses.OrderBy(pulse => pulse.Serial).ToArray(),
            WeatherPulses = run.MistWeatherPulses.OrderBy(pulse => pulse.Serial).ToArray(),
            TerminusPulses = run.MistTerminusPulses.OrderBy(pulse => pulse.Serial).ToArray()
        };
        byte[] canonical = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        return Convert.ToHexString(SHA256.HashData(canonical));
    }
}
