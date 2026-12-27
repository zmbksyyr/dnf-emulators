#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110ClubApprovalReplayR81
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_club_approval_receipt_r81(
          leader_account INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          leader_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          club_id INTEGER NOT NULL REFERENCES cn110_club_r26(club_id) ON DELETE CASCADE,
          target_character INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          recorded_at INTEGER NOT NULL CHECK(recorded_at>=0),
          PRIMARY KEY(leader_account,leader_character,club_id,target_character));
        """;

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx, long leaderAccount,
        long leaderCharacter, long club, long targetCharacter, out string response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response FROM cn110_club_approval_receipt_r81
            WHERE leader_account=$account AND leader_character=$character
              AND club_id=$club AND target_character=$target;
            """;
        q.Parameters.AddWithValue("$account", leaderAccount);
        q.Parameters.AddWithValue("$character", leaderCharacter);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$target", targetCharacter);
        if (q.ExecuteScalar() is string found)
        {
            response = found;
            return true;
        }
        response = string.Empty;
        return false;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long leaderAccount,
        long leaderCharacter, long club, long targetCharacter, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_club_approval_receipt_r81(
              leader_account,leader_character,club_id,target_character,response,recorded_at)
            VALUES($account,$character,$club,$target,$response,$now)
            ON CONFLICT(leader_account,leader_character,club_id,target_character) DO UPDATE SET
              response=excluded.response,recorded_at=excluded.recorded_at;
            """;
        q.Parameters.AddWithValue("$account", leaderAccount);
        q.Parameters.AddWithValue("$character", leaderCharacter);
        q.Parameters.AddWithValue("$club", club);
        q.Parameters.AddWithValue("$target", targetCharacter);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Club approval receipt was not persisted");
    }
}
