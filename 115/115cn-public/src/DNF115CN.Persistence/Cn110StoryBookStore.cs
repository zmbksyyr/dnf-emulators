#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record StoryBookUnlock(ushort Quest, uint Item);
public sealed record StoryBookState(ushort Quest, bool Completed);

// Reconstructed account ledger. Item consumption and reward delivery own the transaction.
public sealed class Cn110StoryBookStore(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS account_story_book(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
                source_item INTEGER NOT NULL CHECK(source_item BETWEEN 1 AND 4294967294),
                opened_at TEXT NOT NULL, completed_at TEXT,
                PRIMARY KEY(account_id,quest_id));
            """;
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<StoryBookState> Read(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = """
            SELECT b.quest_id,b.completed_at IS NOT NULL OR EXISTS(
                SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id)
                WHERE c.account_id=b.account_id AND f.quest_id=b.quest_id)
            FROM account_story_book b WHERE b.account_id=$a AND EXISTS(
                SELECT 1 FROM character WHERE account_id=$a AND character_id=$c) ORDER BY b.quest_id
            """;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        var result = new List<StoryBookState>(); using var reader = command.ExecuteReader();
        while (reader.Read()) result.Add(new(checked((ushort)reader.GetInt64(0)), reader.GetInt64(1) != 0));
        return result;
    }

    public bool HasCompleted(long account, long character, ushort quest)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c) AND
              (EXISTS(SELECT 1 FROM account_story_book WHERE account_id=$a AND quest_id=$q AND completed_at IS NOT NULL)
               OR EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id)
                         WHERE c.account_id=$a AND f.quest_id=$q))
            """;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$q", quest); return Convert.ToInt32(command.ExecuteScalar()) != 0;
    }

    // Include historical per-character completions throughout this account. The
    // game layer filters current-PVF story quests; no legacy saves are rewritten.
    public IReadOnlyList<StoryBookState> ReadView(long account, long character)
    {
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.CommandText = """
            SELECT quest_id,MAX(completed) FROM (
                SELECT quest_id,completed_at IS NOT NULL AS completed FROM account_story_book WHERE account_id=$a
                UNION ALL
                SELECT f.quest_id,1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$a
            ) WHERE quest_id BETWEEN 1 AND 65534 AND EXISTS(
                SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            GROUP BY quest_id ORDER BY quest_id
            """;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        var result = new List<StoryBookState>(); using var reader = command.ExecuteReader();
        while (reader.Read()) result.Add(new(checked((ushort)reader.GetInt64(0)), reader.GetInt64(1) != 0));
        return result;
    }

    // R19 could leave another character's copy occupying an active slot after account completion.
    // Probe only this character's active slots; healthy accounts never take the SQLite write lock.
    public void ReleaseCompletedSlots(long account, long character, IReadOnlySet<ushort> completedBooks)
    {
        if (completedBooks.Count == 0) return;
        using var db = factory.Open(); using var command = db.CreateCommand();
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        const string stale = """
            SELECT q.quest_id FROM character_quest q WHERE q.character_id=$c
              AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
              AND NOT EXISTS(SELECT 1 FROM character_finished_quest own
                             WHERE own.character_id=$c AND own.quest_id=q.quest_id)
              AND (EXISTS(SELECT 1 FROM account_story_book b WHERE b.account_id=$a
                          AND b.quest_id=q.quest_id AND b.completed_at IS NOT NULL)
                   OR EXISTS(SELECT 1 FROM character c JOIN character_finished_quest f USING(character_id)
                             WHERE c.account_id=$a AND f.quest_id=q.quest_id))
            """;
        command.CommandText = stale;
        var pending = new List<ushort>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                ushort quest = checked((ushort)reader.GetInt32(0));
                if (completedBooks.Contains(quest)) pending.Add(quest);
            }
        if (pending.Count == 0) return;
        using var tx = db.BeginTransaction(deferred: false); command.Transaction = tx;
        command.Parameters.AddWithValue("$q", 0);
        foreach (ushort quest in pending)
        {
            command.Parameters["$q"].Value = quest;
            command.CommandText = "DELETE FROM character_quest WHERE character_id=$c AND quest_id=$q AND $q IN (" + stale + " AND q.quest_id=$q)";
            if (command.ExecuteNonQuery() != 1) continue;
            command.CommandText = "DELETE FROM character_quest_answer WHERE character_id=$c AND quest_id=$q";
            command.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal static bool Unlock(SqliteConnection db, SqliteTransaction tx, long account, long character, StoryBookUnlock grant)
    {
        if (grant.Quest is 0 or ushort.MaxValue || grant.Item is 0 or uint.MaxValue)
            throw new InvalidDataException("Invalid story book unlock");
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            INSERT INTO account_story_book(account_id,quest_id,source_item,opened_at)
            SELECT $a,$q,$item,$now WHERE EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
              AND NOT EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id)
                             WHERE c.account_id=$a AND f.quest_id=$q)
            ON CONFLICT(account_id,quest_id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$q", grant.Quest); command.Parameters.AddWithValue("$item", (long)grant.Item);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return command.ExecuteNonQuery() == 1;
    }

    internal static bool Complete(SqliteConnection db, SqliteTransaction tx, long account, long character, ushort quest, bool required)
    {
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$q", quest);
        command.CommandText = "SELECT 1 FROM account_story_book WHERE account_id=$a AND quest_id=$q";
        if (command.ExecuteScalar() == null) return !required;
        command.CommandText = """
            UPDATE account_story_book SET completed_at=$now WHERE account_id=$a AND quest_id=$q AND completed_at IS NULL
              AND NOT EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id)
                             WHERE c.account_id=$a AND f.quest_id=$q)
            """;
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        if (command.ExecuteNonQuery() != 1) return false;

        // Only active sibling copies lose their unfinished choice and quest slot.
        // The winner keeps its own choice and receives the normal reward/receipt below this call.
        command.Parameters.AddWithValue("$c", character);
        command.CommandText = """
            DELETE FROM character_quest_answer WHERE quest_id=$q AND character_id IN (
                SELECT c.character_id FROM character c JOIN character_quest q USING(character_id)
                WHERE c.account_id=$a AND c.character_id<>$c AND q.quest_id=$q);
            DELETE FROM character_quest WHERE quest_id=$q AND character_id IN (
                SELECT character_id FROM character WHERE account_id=$a AND character_id<>$c);
            """;
        command.ExecuteNonQuery();
        return true;
    }
}
