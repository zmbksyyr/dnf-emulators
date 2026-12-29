#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubFoundingReplayR83
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_founding_receipt_r83(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
          club_name TEXT NOT NULL COLLATE NOCASE CHECK(length(club_name) BETWEEN 1 AND 16),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,character_id,club_id));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx, long account,
        long character, long club, string name, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_club_founding_receipt_r83
            WHERE account_id=$account AND character_id=$character
              AND club_id=$club AND club_name=$name COLLATE NOCASE;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$name", name);
        if (q.ExecuteScalar() is string found)
        {
            response = found;
            return true;
        }
        response = string.Empty;
        return false;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long account,
        long character, long club, string name, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_founding_receipt_r83(
              account_id,character_id,club_id,club_name,response,recorded_at)
            VALUES($account,$character,$club,$name,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$name", name);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club founding receipt was not persisted");
    }
}
