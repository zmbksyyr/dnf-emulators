#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Resumes the independently receipted activity/pass projections after a modern
/// raid reward transaction has committed.  The caller must not acknowledge the
/// member result until this method succeeds; consequently a disconnect or a
/// process restart re-enters the same durable consumers before the result is
/// allowed to close.
/// </summary>
public sealed partial class Cn115QuestAdventure
{
    private readonly ConcurrentDictionary<string, byte> cn110RaidProgressR180 =
        new(StringComparer.Ordinal);

    internal async Task<bool> NotifyCn110RaidProgressR180Async(
        GameConnectionState connection,
        long account,
        long character,
        string run,
        int raid,
        int phase,
        string difficulty,
        bool inae,
        bool genericDungeonSpec,
        bool sharedPlay,
        CancellationToken ct)
    {
        if (connection.Session.AccountId != account ||
            connection.Session.SelectedCharacterId != character ||
            string.IsNullOrWhiteSpace(run) || run.Length > 80 || raid < 0 || phase < 0)
            return false;

        // R123/R118 bind the final network acknowledgement to the process and
        // connection generation.  This receipt binds the durable progress to the
        // gameplay identity, so a replacement socket resumes rather than counts.
        string receiptRun = $"{run}:raid-{raid}:phase-{phase}";
        string receiptKey = $"raid:{account}:{character}:{receiptRun}";
        if (!cn110RaidProgressR180.TryAdd(receiptKey, 0))
            return true;

        CharacterRecord? owner = _characters.Find(account, character);
        if (owner is null)
        {
            cn110RaidProgressR180.TryRemove(receiptKey, out _);
            _log.Write(ProtocolLogLevel.Warn, "RAID-PROGRESS",
                $"R180 owner missing: {receiptKey}", connection.ConnectionId);
            return false;
        }

        try
        {
            if (WeeklyActivity is null && SpecEvents is null && Passes is null &&
                NativeGuild is null &&
                (!sharedPlay || SharedPlayTasks is null))
            {
                return true;
            }
            if (!Cn110ActivityFanoutR860.TryOpen(WeeklyActivity, owner,
                "raid", receiptRun, out Cn110ActivityFanoutR860.Lease fanoutR860))
            {
                cn110RaidProgressR180.TryRemove(receiptKey, out _);
                _log.Write(ProtocolLogLevel.Warn, "RAID-PROGRESS",
                    $"R860 receipt rejected: {receiptKey}", connection.ConnectionId);
                return false;
            }

            // Each independently receipted consumer gets its own outer cursor.
            // Optional consumers still advance a logical stage, so reconnects use
            // the exact same stage layout for every raid/mode combination.
            if (Cn110ActivityFanoutR860.Pending(fanoutR860, 1))
            {
                if (genericDungeonSpec && SpecEvents is { } genericSpecs)
                    await genericSpecs.RecordCompletionAsync(connection, owner, "clear dungeon",
                        Array.Empty<int>(), "raid", receiptRun, ct);
                Cn110ActivityFanoutR860.Advance(fanoutR860, 1);
            }

            var missionsR860 = Cn110RaidSpecificProgressR181.Select(raid, difficulty, inae);
            for (int indexR860 = 0; indexR860 < missionsR860.Count; indexR860++)
            {
                int stageR860 = 2 + indexR860;
                if (!Cn110ActivityFanoutR860.Pending(fanoutR860, stageR860))
                    continue;
                Cn110RaidSpecificProgressR181.Mission missionR860 = missionsR860[indexR860];
                if (SpecEvents is { } raidSpecs)
                    await raidSpecs.RecordCompletionAsync(connection, owner, missionR860.Name,
                        Array.Empty<int>(), missionR860.Source, receiptRun, ct);
                Cn110ActivityFanoutR860.Advance(fanoutR860, stageR860);
            }

            int passStageR860 = 2 + missionsR860.Count;
            if (Cn110ActivityFanoutR860.Pending(fanoutR860, passStageR860))
            {
                if (Passes is { } passes)
                    await passes.RecordContentAsync(connection, owner, "raid", receiptRun, ct);
                if (BoostUpPass is { } boostUpPass)
                    await boostUpPass.RecordRaidAsync(connection, owner, raid, difficulty, inae, receiptRun, ct);
                Cn110ActivityFanoutR860.Advance(fanoutR860, passStageR860);
            }
            int playStageR860 = passStageR860 + 1;
            if (Cn110ActivityFanoutR860.Pending(fanoutR860, playStageR860))
            {
                if (sharedPlay)
                    SharedPlayTasks?.RecordContentClear(account, character, "raid", receiptRun);
                if (NativeGuild is { } nativeGuild)
                    await nativeGuild.RecordDungeonClearAsync(connection, owner, "raid", $"raid:{receiptRun}", ct);
                Cn110ActivityFanoutR860.Advance(fanoutR860, playStageR860);
            }
            if (!Cn110ActivityFanoutR860.Complete(fanoutR860, playStageR860))
                throw new InvalidDataException("R860 raid fanout cursor did not reach terminal stage");

            _log.Write(ProtocolLogLevel.Info, "RAID-PROGRESS",
                $"R180 projected: {receiptKey}", connection.ConnectionId);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or
            OverflowException or IOException or SqliteException)
        {
            // Every consumer above owns a per-run receipt.  Drop only the process
            // guard, allowing the same member result to resume on the next tick or
            // reconnect without rolling back the committed raid economy.
            cn110RaidProgressR180.TryRemove(receiptKey, out _);
            _log.Write(ProtocolLogLevel.Warn, "RAID-PROGRESS",
                $"R180 projection pending: {ex.Message}", connection.ConnectionId);
            return false;
        }
        catch (OperationCanceledException)
        {
            cn110RaidProgressR180.TryRemove(receiptKey, out _);
            if (ct.IsCancellationRequested)
                throw;
            return false;
        }
    }
}
