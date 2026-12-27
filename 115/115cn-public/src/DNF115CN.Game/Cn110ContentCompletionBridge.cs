using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    // Special-content results are delivered by many independent preparations.  Keep
    // the cross-cutting activity notification here so every path uses the same
    // ownership checks and a reconnect cannot count the same run twice in-process.
    private readonly ConcurrentDictionary<string, byte> cn110ContentCompletions = new(StringComparer.Ordinal);
    public Cn110PlayTasksR28? SharedPlayTasks { get; set; }
    public Cn115ConquestEntrySync? ConquestEntries { get; set; }
    public Cn115NativeGuildService? NativeGuild { get; set; }
    public Cn115BoostUpPass? BoostUpPass { get; set; }

    internal static string ResolveGuildClearContent(QuestAdventureState run, CharacterRecord character) =>
        run.Abyss is not null ? "abyss" :
        run.Wisdom is not null ? "wisdom" :
        run.LegacyHell is not null ? "legacy-hell" :
        run.Weiyang is not null ? "weiyang" :
        character.IsOdyssey ? "odyssey" :
        run.Profile.Ordinary ? "ordinary" : "story";

    internal static string ResolveGuildClearRunId(QuestAdventureState run) =>
        string.IsNullOrWhiteSpace(run.RunId) ? $"profile-{run.Profile.Id}" : run.RunId;

    internal void RecordCn110OrdinaryPlayCompletion(
        CharacterRecord character,
        QuestAdventureState state)
    {
        if (!state.Settled || state.Profile.IsPractice || SharedPlayTasks is null)
            return;

        // The normal settlement stores the clear and advances play tasks in the
        // same transaction.  The compatibility bridge must not count that clear
        // a second time after the result packets are sent.  Odyssey owns a
        // separate settlement store, while the legacy no-Settlement quest path
        // still needs this durable completion receipt.
        if (Settlement is not null && !character.IsOdyssey)
            return;
        if (Settlement is null && state.Profile.Ordinary)
            return;

        string content = state.Abyss is not null ? "abyss" :
            state.Wisdom is not null ? "wisdom" :
            state.LegacyHell is not null ? "legacy-hell" :
            state.Weiyang is not null ? "weiyang" :
            character.IsOdyssey ? "odyssey" :
            state.Profile.Ordinary ? "ordinary" : "quest";
        string run = string.IsNullOrWhiteSpace(state.RunId)
            ? $"profile-{state.Profile.Id}"
            : state.RunId;
        SharedPlayTasks.RecordContentClear(character.AccountId, character.Id, content, run);
    }

    internal async Task NotifyCn110ContentCompletionAsync(
        GameConnectionState connection,
        long account,
        long character,
        QuestAdventureState state,
        string content,
        CancellationToken ct)
    {
        if (!state.Settled || connection.Session.AccountId != account ||
            connection.Session.SelectedCharacterId != character)
            return;

        string run = string.IsNullOrWhiteSpace(state.RunId)
            ? $"profile-{state.Profile.Id}"
            : state.RunId;
        string receiptKey = $"{content}:{account}:{character}:{run}";
        if (!cn110ContentCompletions.TryAdd(receiptKey, 0))
            return;

        CharacterRecord? owner = _characters.Find(account, character);
        if (owner is null)
        {
            cn110ContentCompletions.TryRemove(receiptKey, out _);
            _log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"{content} completion owner missing: {receiptKey}", connection.ConnectionId);
            return;
        }

        ActivityClaimStatus completionStatus = ActivityClaimStatus.Applied;
        bool durableReceipt = WeeklyActivity is not null;
        if (WeeklyActivity is { } receiptStore)
        {
            completionStatus = receiptStore.ClaimContentCompletion(owner, content, run);
            if (!Cn110ActivityCompletionReplayR67.CanResume(completionStatus))
            {
                cn110ContentCompletions.TryRemove(receiptKey, out _);
                _log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"{content} completion receipt rejected ({completionStatus}): {receiptKey}", connection.ConnectionId);
                return;
            }
        }

        bool completed = false;
        try
        {
            int projectionStageR840 = WeeklyActivity?.CompletionProjectionStageR840(owner, content, run) ?? -1;
            // The PVF event layer ignores mission names it does not define.  R70
            // binds every matching event's progress to its own per-run receipt.
            if (projectionStageR840 < 1)
            {
                if (SpecEvents is { } specs)
                    await specs.RecordCompletionAsync(connection, owner, "clear dungeon",
                        [(int)state.Profile.Id], content, run, ct);
                WeeklyActivity?.AdvanceCompletionProjectionR840(owner, content, run, 1);
            }

            if (projectionStageR840 < 2)
            {
                if (WeeklyActivity is { } weekly)
                    await weekly.RecordWeekClearAsync(connection, owner, state, settlementApplied: true, ct);
                WeeklyActivity?.AdvanceCompletionProjectionR840(owner, content, run, 2);
            }
            if (projectionStageR840 < 3)
            {
                if (Passes is { } passes)
                    await passes.RecordContentAsync(connection, owner, content, run, ct);
                if (BoostUpPass is { } boostUpPass)
                    await boostUpPass.RecordContentAsync(connection, owner, content, unchecked((int)state.Profile.Id), run, ct);
                WeeklyActivity?.AdvanceCompletionProjectionR840(owner, content, run, 3);
            }

            if (projectionStageR840 < 4)
            {
                if (!content.StartsWith("raid", StringComparison.Ordinal) && content != "legion" &&
                    !content.StartsWith("legion-", StringComparison.Ordinal))
                    SharedPlayTasks?.RecordContentClear(account, character, content, run);
                if (ConquestEntries != null)
                {
                    int incountDungeon = content switch
                    {
                        "moon-lake" => 100004137,
                        "apostate-castle" => 100003630,
                        "final-trial" => 100005214,
                        "azure-main" => 100004131,
                        "temple-of-death" => 100004134,
                        "grand-turtle-library" => 100005013,
                        "unshackled-nightmare" => 100004520,
                        _ => unchecked((int)state.Profile.Id)
                    };
                    if (ConquestEntries.Catalog.Find(incountDungeon) != null)
                    {
                        bool sharedRuntimeIncrement = content == "moon-lake";
                        await ConquestEntries.RecordClearAndRefreshAsync(connection, owner, content, incountDungeon, sharedRuntimeIncrement, ct);
                    }
                }
                if (NativeGuild is { } nativeGuild)
                {
                    await nativeGuild.RecordDungeonClearAsync(connection, owner, content, $"special:{content}:{run}", ct);
                }
                WeeklyActivity?.AdvanceCompletionProjectionR840(owner, content, run, 4);
            }
            WeeklyActivity?.CompleteCompletionProjectionR840(owner, content, run, 4);

            completed = true;
            _log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"{content} completion bridged: {receiptKey}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or IOException or SqliteException)
        {
            // Settlement is already durable.  Event presentation must never roll it
            // back or prevent the player from returning to town.
            _log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"{content} completion retained after event failure: {ex.Message}", connection.ConnectionId);
        }
        finally
        {
            // A durable outer receipt makes the independently receipted consumers
            // safe to resume on reconnect.  Without one, retain the process guard
            // rather than risk counting the unreceipted spec progress twice.
            if (!completed && durableReceipt)
                cn110ContentCompletions.TryRemove(receiptKey, out _);
        }
    }
}
