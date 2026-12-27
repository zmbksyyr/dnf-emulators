#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubAcceptReplayR80
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_accept_receipt_r80(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(account_id,character_id,club_id));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx, long account,
        long character, long club, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_club_accept_receipt_r80
            WHERE account_id=$account AND character_id=$character AND club_id=$club;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        if (q.ExecuteScalar() is string found)
        {
            response = found;
            return true;
        }
        response = string.Empty;
        return false;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long account,
        long character, long club, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_accept_receipt_r80(
              account_id,character_id,club_id,response,recorded_at)
            VALUES($account,$character,$club,$response,$now)
            ON CONFLICT(account_id,character_id,club_id) DO UPDATE SET
              response=excluded.response,recorded_at=excluded.recorded_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club invitation acceptance receipt was not persisted");
    }
}
