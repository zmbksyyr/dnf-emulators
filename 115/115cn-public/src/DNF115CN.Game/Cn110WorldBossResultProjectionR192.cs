#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    public Cn110WorldBossResultStoreR192? WorldBossResultsR192 { get; set; }

    private async Task ProjectWorldBossResultR192Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (WorldBossResultsR192 == null ||
            !TrySpecialRuleSnapshotR143(run, out Cn110SpecialRuleSnapshotR143? snapshot) ||
            snapshot == null || snapshot.ChannelType != 113 || snapshot.Dungeon != run.Profile.Id ||
            !snapshot.Settled)
            return;

        DateTimeOffset originalDeadline = snapshot.Deadline;
        if (!run.Profile.IsPractice)
            originalDeadline = originalDeadline.AddSeconds(snapshot.Revives * 20L);
        DateTimeOffset started = originalDeadline.AddSeconds(-300);
        long elapsed = Math.Max(0, (long)(snapshot.FrozenAt - started).TotalMilliseconds);
        long remaining = Math.Max(0, (long)(snapshot.Deadline - snapshot.FrozenAt).TotalMilliseconds);
        int outcome = snapshot.Clear && !snapshot.Failed && !snapshot.TimedOut
            ? 0
            : snapshot.TimedOut ? 1 : snapshot.Failed ? 2 : 3;
        var result = new Cn110WorldBossResultStoreR192.Result(
            run.RunId,
            character.AccountId,
            character.Id,
            run.Profile.Id,
            snapshot.Mode,
            run.Profile.IsPractice,
            elapsed,
            remaining,
            snapshot.Revives,
            outcome,
            snapshot.FrozenAt.ToUnixTimeMilliseconds());
        try
        {
            WorldBossResultsR192.Save(result);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.Write(DNF115CN.Game.Diagnostics.ProtocolLogLevel.Warn, "WORLD_BOSS",
                "R192 result retained for retry: " + ex.Message, connection.ConnectionId);
            return;
        }
        if (connection.Session.AccountId == character.AccountId &&
            connection.Session.SelectedCharacterId == character.Id)
        {
            string text = WorldBossResultsR192.Describe(character.AccountId, character.Id)
                ?? "世界领主成绩已保存。";
            await Send(connection, 0, 488, Cn110RaidWave3.Notice(text), ct);
        }
    }
}
