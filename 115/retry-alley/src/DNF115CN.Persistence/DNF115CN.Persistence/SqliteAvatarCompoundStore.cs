#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Per-character and per-part progress. Writes join the same inventory transaction as both inputs and the grant.</summary>
public sealed class SqliteAvatarCompoundStore(SqliteConnectionFactory db)
{
    public readonly record struct Progress(long Attempts, int Points);

    private static void EnsureTable(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS character_avatar_compound(
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                part TEXT NOT NULL,
                attempts INTEGER NOT NULL CHECK(attempts >= 1),
                points INTEGER NOT NULL CHECK(points >= 0),
                PRIMARY KEY (character_id,part));
            """;
        cmd.ExecuteNonQuery();
    }

    public Progress Read(long account, long character, string part)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='character_avatar_compound'";
        if (Convert.ToInt32(cmd.ExecuteScalar()) == 0) return default;
        cmd.CommandText = """
            SELECT attempts,points FROM character_avatar_compound p JOIN character c USING(character_id)
            WHERE c.account_id=$a AND p.character_id=$c AND p.part=$p
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$p", part);
        using var reader=cmd.ExecuteReader();
        return reader.Read() ? new Progress(reader.GetInt64(0),reader.GetInt32(1)) : default;
    }

    // CAS on both fields prevents an old draw being applied after a concurrent compound or a reset.
    public static bool Advance(SqliteConnection connection, SqliteTransaction tx, long account, long character,
        string part, Progress before, int nextPoints)
    {
        if(tx.Connection != connection || nextPoints < 0 || before.Attempts < 0 || before.Points < 0
            || (before.Attempts == 0 && before.Points != 0) || string.IsNullOrWhiteSpace(part))
            throw new InvalidDataException("Invalid compound progress");
        EnsureTable(connection, tx);
        using var cmd = connection.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText=before.Attempts==0 ? """
            INSERT INTO character_avatar_compound(character_id,part,attempts,points)
            SELECT character_id,$part,1,$next FROM character WHERE account_id=$account AND character_id=$character
            ON CONFLICT(character_id,part) DO NOTHING
            """ : """
            UPDATE character_avatar_compound SET attempts=attempts+1, points=$next
            WHERE character_id=$character AND part=$part AND attempts=$expected AND points=$points
            AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
            """;
        cmd.Parameters.AddWithValue("$character",character);
        cmd.Parameters.AddWithValue("$account",account);
        cmd.Parameters.AddWithValue("$part",part);
        cmd.Parameters.AddWithValue("$next",nextPoints);
        if (before.Attempts != 0)
        {
            cmd.Parameters.AddWithValue("$expected",before.Attempts);
            cmd.Parameters.AddWithValue("$points",before.Points);
        }
        return cmd.ExecuteNonQuery()==1;
    }
}