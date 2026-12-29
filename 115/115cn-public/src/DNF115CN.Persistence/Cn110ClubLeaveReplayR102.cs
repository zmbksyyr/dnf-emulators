#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubLeaveReplayR102
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_leave_receipt_r102(
          account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          club_id INTEGER NOT NULL CHECK(club_id>0),
          was_leader INTEGER NOT NULL CHECK(was_leader IN(0,1)),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 512),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx,
        long account, long character, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT r.response FROM cn110_club_leave_receipt_r102 r
            WHERE r.account_id=$account AND r.character_id=$character
              AND NOT EXISTS(SELECT 1 FROM cn110_club_member_r26 m
                             WHERE m.account_id=r.account_id);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        response = Convert.ToString(q.ExecuteScalar()) ?? string.Empty;
        return response.Length != 0;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long account,
        long character, long club, bool wasLeader, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_leave_receipt_r102(
              account_id,character_id,club_id,was_leader,response,committed_at)
            VALUES($account,$character,$club,$leader,$response,$now)
            ON CONFLICT(account_id) DO UPDATE SET
              character_id=excluded.character_id,club_id=excluded.club_id,
              was_leader=excluded.was_leader,response=excluded.response,
              committed_at=excluded.committed_at;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$leader", wasLeader ? 1 : 0);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club leave receipt was not persisted");
    }

    public static void Clear(SqliteConnection db, SqliteTransaction tx, long account)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "DELETE FROM cn110_club_leave_receipt_r102 WHERE account_id=$account";
        q.Parameters.AddWithValue("$account", account);
        q.ExecuteNonQuery();
    }
}
