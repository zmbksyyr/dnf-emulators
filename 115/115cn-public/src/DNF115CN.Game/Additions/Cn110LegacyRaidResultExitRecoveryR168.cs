#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Persists the already verified legacy-raid result, auction and departure
/// delivery chains.  No new packet shape or opcode is introduced.
/// </summary>
public sealed partial class Cn115LegacyRaidPreparation
{
    private readonly Dictionary<(string Run, long Character, long Connection), byte>
        legacyRestartDepartureR168 = new();

    private bool ConfirmLegacyResultR168(RaidRun run, GameConnectionState connection, bool auction)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (!account.HasValue || !character.HasValue || !run.ResultStartedAt.HasValue)
            return false;

        string id = run.Id.ToString("N");
        string operation = $"legacy-{(auction ? "auction" : "result")}-delivery-r168:{character}:{run.PhaseIndex}:{process}:{connection.ConnectionId}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.PhaseIndex}|{run.ResultStartedAt.Value.ToUnixTimeMilliseconds()}|{process}|{connection.ConnectionId}");
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmResultDeliveryR168(account.Value, character.Value, run.PhaseIndex,
                        run.ResultStartedAt.Value, process, connection.ConnectionId, auction))
                    throw new InvalidDataException("Legacy result delivery generation changed");
                return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private async Task RecoverLegacyDeparturesR168(
        RaidRun run, Cn115RaidDirectory.Snapshot snapshot, CancellationToken ct)
    {
        if (adventure is null)
            return;

        string id = run.Id.ToString("N");
        foreach (RaidRun.Member saved in run.Members.OrderBy(member => member.Character))
        {
            RaidRun.Departure? departure = run.Departures.GetValueOrDefault(saved.Character);
            if (departure?.Saved != true || run.DepartureDeliveredR370(saved.Character))
                continue;

            Cn115RaidDirectory.Member? member = snapshot.Members.SingleOrDefault(candidate =>
                candidate.Account == saved.Account && candidate.Character == saved.Character);
            if (member is null || !Current(member) || member.Connection is null)
                continue;

            GameConnectionState connection = member.Connection;
            var cursorKey = (id, saved.Character, connection.ConnectionId);
            byte stage = legacyRestartDepartureR168.GetValueOrDefault(cursorKey);
            Cn110LegacyRaidDepartureNetworkR107.Result network = await Cn110LegacyRaidDepartureNetworkR107.PublishAsync(
                stage,
                () => TrySend(connection, 0, 9,
                    PartyCn115.EncodeDisband((ushort)(run.Key & 0xFFFFu), connection.Cn115ServerNo, connection.Cn115ChannelNo), ct),
                () => TrySend(connection, 0, 578, RaidCommandCn115.Remove(run.Key), ct));
            legacyRestartDepartureR168[cursorKey] = network.Stage;
            if (!network.Complete)
                continue;

            try
            {
                await Cn115TownQuestRefresh.RestoreUserStateAsync(connection, saved.Character, ct);
                RaidTownPosition position = departure.Position;
                await adventure.MoveLegacyTownAsync(connection,
                    checked(new Cn115TownAreaRequest((uint)position.TownId, (uint)position.AreaId,
                        (ushort)position.X, (ushort)position.Y, 0, Array.Empty<byte>())), ct);
                if (!await TrySend(connection, 1, 657, RaidCommandCn115.LeaveResponse(0), ct))
                    continue;
            }
            catch (IOException)
            {
                continue;
            }
            catch (OperationCanceledException ex) when (
                Cn110LegacyRaidDeliveryR69.IsDisconnectedRecipient(ex, connection, ct))
            {
                continue;
            }

            string operation = $"legacy-departure-delivery-r168:{saved.Character}:{run.PhaseIndex}:{process}:{connection.ConnectionId}";
            byte[] identity = Encoding.UTF8.GetBytes(
                $"{id}|{saved.Account}|{saved.Character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}");
            var owner = new SpecialDungeonOwner(saved.Account, saved.Character);
            try
            {
                if (runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
                    {
                        if (!next.ConfirmDepartureDeliveryR168(saved.Account, saved.Character,
                                run.PhaseIndex, process, connection.ConnectionId))
                            throw new InvalidDataException("Legacy departure delivery generation changed");
                        return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                    }) is not null)
                    legacyRestartDepartureR168.Remove(cursorKey);
            }
            catch (InvalidDataException)
            {
                // A concurrent reconnect or phase transition owns the next retry.
            }
        }
    }

    private bool ConfirmLegacyDepartureR168(
        RaidRun run, SpecialDungeonOwner owner, long connection)
    {
        string id = run.Id.ToString("N");
        string operation = $"legacy-departure-delivery-r168:{owner.Character}:{run.PhaseIndex}:{process}:{connection}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{owner.Account}|{owner.Character}|{run.PhaseIndex}|{process}|{connection}");
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmDepartureDeliveryR168(owner.Account, owner.Character,
                        run.PhaseIndex, process, connection))
                    throw new InvalidDataException("Legacy departure delivery generation changed");
                return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private void CompleteLegacyRecoveryR168(string id)
    {
        foreach ((string Run, long Character, long Connection) key in
                 legacyRestartDepartureR168.Keys.Where(key => key.Run == id).ToArray())
            legacyRestartDepartureR168.Remove(key);
    }
}
