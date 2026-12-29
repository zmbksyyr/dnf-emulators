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

internal static class Cn110InaeWorldProjectionR177
{
    internal static string Digest(ModernRaidRun run)
    {
        ModernRaidRun.Checkpoint saved = run.Capture();
        var state = new
        {
            run.PhaseIndex,
            run.State,
            PhaseStartedAt = saved.PhaseStartedAt?.ToUnixTimeMilliseconds(),
            Deadline = run.Deadline?.ToUnixTimeMilliseconds(),
            MapOrders = run.MapOrders,
            DungeonStates = run.RuntimePhase.DungeonStates.OrderBy(pair => pair.Key).ToArray(),
            LocationStates = run.RuntimePhase.LocationStates.OrderBy(pair => pair.Key).ToArray(),
            Symbols = run.RuntimePhase.Symbols.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Objects = run.RuntimePhase.InaeObjects.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new
                {
                    pair.Key,
                    pair.Value.Id,
                    pair.Value.Location,
                    pair.Value.Generation,
                    pair.Value.Placed,
                    pair.Value.Dead,
                    pair.Value.Hp,
                    Damage = pair.Value.Damage.OrderBy(damage => damage.Key).ToArray(),
                    pair.Value.RigidityPercent,
                    pair.Value.RigidityNativeState
                }).ToArray(),
            Encounters = run.RuntimePhase.InaeEncounters.OrderBy(pair => pair.Key)
                .Select(pair => new
                {
                    pair.Key,
                    pair.Value.Location,
                    pair.Value.Generation,
                    Monsters = pair.Value.Monsters.Order().ToArray(),
                    Dead = pair.Value.Dead.Order().ToArray()
                }).ToArray(),
            Visits = saved.InaeVisits.OrderBy(visit => visit.Character).ToArray(),
            saved.InaeMoveSerial,
            saved.InaeAppliedPenalty,
            saved.InaeAppliedCoins,
            saved.InaeAppliedPause,
            saved.InaeVanityGeneration,
            PendingMoves = saved.InaePendingMoves.OrderBy(move => move.Character).ToArray(),
            PhaseRevives = saved.InaePhaseRevives.OrderBy(pair => pair.Key).ToArray(),
            Parties = run.Parties.OrderBy(party => party.Party).ToArray(),
            Timers = Cn115RaidWorldProjection.Timers(run.RuntimePhase, Array.Empty<(int, int)>())
                .OrderBy(timer => timer.Kind).ThenBy(timer => timer.Key)
                .Select(timer => new { timer.Kind, timer.Key, timer.Deadline }).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));
    }
}

public sealed partial class Cn115RaidPreparation
{
    private bool ConfirmInaeWorldProjectionR177(
        ModernRaidRun run, string id, Cn115RaidDirectory.Member member,
        GameConnectionState connection)
    {
        if (!run.IsInae || run.State != ModernRaidRun.RunState.Fighting ||
            !run.Owns(member.Account, member.Character, connection.ConnectionId))
            return false;
        string digest = Cn110InaeWorldProjectionR177.Digest(run);
        if (run.InaeWorldProjectedR177(member.Account, member.Character, run.PhaseIndex,
                digest, process, connection.ConnectionId))
            return true;
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{member.Account}|{member.Character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("iwr177", identity);
        var owner = new SpecialDungeonOwner(member.Account, member.Character);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmInaeWorldProjectionR177(member.Account, member.Character,
                        run.PhaseIndex, digest, process, connection.ConnectionId))
                    throw new InvalidDataException("Inae world projection generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }
}
