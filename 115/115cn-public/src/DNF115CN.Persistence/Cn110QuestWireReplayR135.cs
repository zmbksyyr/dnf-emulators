using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record QuestWireMutationR135(bool Success, bool Replay, uint Remaining);

public sealed partial class SqliteCharacterStore
{
    private const long QuestWireLifetimeR135 = 15 * 60;

    public QuestWireMutationR135? AcceptQuestR135(long account, long character, ushort quest, uint remaining, ushort sequence, byte[] fingerprint)
    {
        return QuestWireR135(account, character, quest, remaining, sequence, 31, fingerprint, accept: true);
    }

    public QuestWireMutationR135? AbandonQuestR135(long account, long character, ushort quest, ushort sequence, byte[] fingerprint)
    {
        return QuestWireR135(account, character, quest, 0, sequence, 32, fingerprint, accept: false);
    }

    public void ClearQuestWireReplayR135(long account, long character)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        ClearQuestWireReplayR135(connection, transaction, account, character);
        transaction.Commit();
    }

    internal static void ClearQuestWireReplayR135(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
    {
        using SqliteCommand check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_quest_wire_r135'";
        if (check.ExecuteScalar() == null)
        {
            return;
        }
        using SqliteCommand del = connection.CreateCommand();
        del.Transaction = transaction;
        del.CommandText = "DELETE FROM cn110_quest_wire_r135 WHERE account_id=$account AND character_id=$id";
        del.Parameters.AddWithValue("$account", account);
        del.Parameters.AddWithValue("$id", character);
        del.ExecuteNonQuery();
    }

    private QuestWireMutationR135? QuestWireR135(long account, long character, ushort quest, uint remaining, ushort sequence, int opcode, byte[] fingerprint, bool accept)
    {
        if (quest is 0 or ushort.MaxValue || fingerprint.Length != 32)
            return null;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS cn110_quest_wire_r135(
                account_id INTEGER NOT NULL,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                opcode INTEGER NOT NULL CHECK(opcode IN (31,32)),
                sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
                fingerprint BLOB NOT NULL,
                success INTEGER NOT NULL CHECK(success IN (0,1)),
                remaining INTEGER NOT NULL CHECK(remaining BETWEEN 0 AND 4294967295),
                expires_at INTEGER NOT NULL,
                PRIMARY KEY(account_id,character_id,opcode,sequence));
            """;
        command.ExecuteNonQuery();
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$id", character);
        command.Parameters.AddWithValue("$opcode", opcode);
        command.Parameters.AddWithValue("$sequence", sequence);
        command.CommandText = "SELECT fingerprint,success,remaining,expires_at FROM cn110_quest_wire_r135 WHERE account_id=$account AND character_id=$id AND opcode=$opcode AND sequence=$sequence";
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            if (reader.Read() && reader.GetInt64(3) > now)
            {
                byte[] saved = (byte[])reader[0];
                if (!CryptographicOperations.FixedTimeEquals(saved, fingerprint))
                    return null;
                return new QuestWireMutationR135(reader.GetInt64(1) != 0, Replay: true, checked((uint)reader.GetInt64(2)));
            }
        }

        command.CommandText = "DELETE FROM cn110_quest_wire_r135 WHERE account_id=$account AND character_id=$id AND opcode=$opcode AND sequence=$sequence";
        command.ExecuteNonQuery();

        bool success;
        uint savedRemaining = 0;
        command.Parameters.AddWithValue("$quest", quest);
        if (accept)
        {
            command.Parameters.AddWithValue("$remaining", remaining);
            command.CommandText = """
                INSERT INTO character_quest(character_id,quest_id,remaining)
                SELECT character_id,$quest,$remaining FROM character
                WHERE character_id=$id AND account_id=$account AND level>=2 AND tutorial_completed=1
                  AND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)
                  AND ($quest != 23146 OR NOT EXISTS(SELECT 1 FROM character_finished_quest f JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=23146))
                  AND NOT EXISTS(SELECT 1 FROM account_story_book b WHERE b.account_id=$account AND b.quest_id=$quest
                      AND (b.completed_at IS NOT NULL OR EXISTS(SELECT 1 FROM character_finished_quest f
                          JOIN character c USING(character_id) WHERE c.account_id=$account AND f.quest_id=$quest)))
                  AND ((SELECT count(*) FROM character_quest WHERE character_id=$id)<30
                       OR EXISTS(SELECT 1 FROM character_quest WHERE character_id=$id AND quest_id=$quest))
                ON CONFLICT(character_id,quest_id) DO UPDATE SET remaining=character_quest.remaining
                """;
            success = command.ExecuteNonQuery() == 1;
            if (success)
            {
                command.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$id AND quest_id=$quest";
                object? current = command.ExecuteScalar();
                success = current is long value && value >= 0 && value <= uint.MaxValue;
                if (success)
                    savedRemaining = checked((uint)(long)current!);
            }
        }
        else
        {
            command.CommandText = """
                DELETE FROM character_quest WHERE character_id=$id AND quest_id=$quest
                AND EXISTS(SELECT 1 FROM character WHERE character_id=$id AND account_id=$account)
                AND NOT EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$id AND quest_id=$quest)
                """;
            success = command.ExecuteNonQuery() == 1;
            if (success)
            {
                command.CommandText = "DELETE FROM character_quest_answer WHERE character_id=$id AND quest_id=$quest";
                command.ExecuteNonQuery();
            }
        }

        if (!success)
        {
            transaction.Rollback();
            return new QuestWireMutationR135(false, Replay: false, 0);
        }

        command.Parameters.AddWithValue("$fingerprint", fingerprint);
        command.Parameters.AddWithValue("$success", 1);
        command.Parameters.AddWithValue("$savedRemaining", (long)savedRemaining);
        command.Parameters.AddWithValue("$expires", checked(now + QuestWireLifetimeR135));
        command.CommandText = """
            INSERT INTO cn110_quest_wire_r135(account_id,character_id,opcode,sequence,fingerprint,success,remaining,expires_at)
            VALUES($account,$id,$opcode,$sequence,$fingerprint,$success,$savedRemaining,$expires)
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        return new QuestWireMutationR135(true, Replay: false, savedRemaining);
    }
}
