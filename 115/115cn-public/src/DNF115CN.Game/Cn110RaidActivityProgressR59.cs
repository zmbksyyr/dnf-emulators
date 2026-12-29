#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    internal async Task NotifyCn110RaidActivityCompletionAsync(
        GameConnectionState connection,
        long account,
        long character,
        string runId,
        string source,
        string mission,
        CancellationToken ct)
    {
        if (SpecEvents is null || WeeklyActivity is null ||
            connection.Session.AccountId != account ||
            connection.Session.SelectedCharacterId != character ||
            string.IsNullOrWhiteSpace(runId))
            return;

        CharacterRecord? owner = _characters.Find(account, character);
        if (owner is null)
        {
            _log.Write(ProtocolLogLevel.Warn, "ACTIVITY",
                $"{source} activity owner missing: {account}:{character}:{runId}", connection.ConnectionId);
            return;
        }

        ActivityClaimStatus receipt = WeeklyActivity.ClaimContentCompletion(owner, source, runId);
        if (receipt is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed))
        {
            _log.Write(ProtocolLogLevel.Warn, "ACTIVITY",
                $"{source} activity receipt rejected ({receipt}): {account}:{character}:{runId}",
                connection.ConnectionId);
            return;
        }

        try
        {
            if (!Cn110ActivityFanoutR860.TryOpen(WeeklyActivity, owner,
                source, runId, out Cn110ActivityFanoutR860.Lease fanoutR860))
                return;
            if (Cn110ActivityFanoutR860.Pending(fanoutR860, 1))
            {
                await SpecEvents.RecordCompletionAsync(connection, owner, mission,
                    Array.Empty<int>(), source, runId, ct);
                Cn110ActivityFanoutR860.Advance(fanoutR860, 1);
            }
            Cn110ActivityFanoutR860.Complete(fanoutR860, 1);
            _log.Write(ProtocolLogLevel.Info, "ACTIVITY",
                $"{source} activity bridged: {account}:{character}:{runId}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or
            OverflowException or IOException or SqliteException)
        {
            // The raid reward and completion receipt are already durable.  Event
            // presentation must not roll back the raid result or duplicate rewards.
            _log.Write(ProtocolLogLevel.Warn, "ACTIVITY",
                $"{source} completion retained after event failure: {ex.Message}", connection.ConnectionId);
        }
    }
}

