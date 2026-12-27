#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110NabelWorldProjectionR176
{
    internal static string Digest(ModernRaidRun run)
    {
        var state = new
        {
            run.PhaseIndex,
            run.State,
            PhaseStartedAt = run.Capture().PhaseStartedAt?.ToUnixTimeMilliseconds(),
            Deadline = run.Deadline?.ToUnixTimeMilliseconds(),
            MapOrders = run.MapOrders,
            Locations = run.Phase.Locations
                .Where(location => ModernRaidPhase.IsNabelField(location.Index))
                .Select(location => new { location.Index, Locked = run.RuntimePhase.IsNabelLocked(location.Index) })
                .OrderBy(location => location.Index).ToArray(),
            Objects = run.RuntimePhase.NabelObjects.OrderBy(pair => pair.Key).ToArray(),
            Buffs = run.RuntimePhase.NabelBuffStock.OrderBy(pair => pair.Key).ToArray(),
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
    private bool ConfirmNabelWorldProjectionR176(
        ModernRaidRun run, string id, Cn115RaidDirectory.Member member,
        GameConnectionState connection)
    {
        if (!run.IsNabel || run.State != ModernRaidRun.RunState.Fighting ||
            !run.Owns(member.Account, member.Character, connection.ConnectionId))
            return false;
        string digest = Cn110NabelWorldProjectionR176.Digest(run);
        if (run.NabelWorldProjectedR176(member.Account, member.Character, run.PhaseIndex,
                digest, process, connection.ConnectionId))
            return true;
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{member.Account}|{member.Character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("nwr176", identity);
        var owner = new SpecialDungeonOwner(member.Account, member.Character);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmNabelWorldProjectionR176(member.Account, member.Character,
                        run.PhaseIndex, digest, process, connection.ConnectionId))
                    throw new InvalidDataException("Artificial God world projection generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }
}
