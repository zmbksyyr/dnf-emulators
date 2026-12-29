#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubSignReplayR79
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_sign_receipt_r79(
          club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
          day TEXT NOT NULL,
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(club_id,day,account_id));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx, long club,
        string day, long account, long character, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_club_sign_receipt_r79
            WHERE club_id=$club AND day=$day AND account_id=$account AND character_id=$character;
            """;
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        if (q.ExecuteScalar() is string found)
        {
            response = found;
            return true;
        }
        response = string.Empty;
        return false;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long club,
        string day, long account, long character, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_sign_receipt_r79(
              club_id,day,account_id,character_id,response,recorded_at)
            VALUES($club,$day,$account,$character,$response,$now);
            """;
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club sign receipt was not persisted");
    }
}
