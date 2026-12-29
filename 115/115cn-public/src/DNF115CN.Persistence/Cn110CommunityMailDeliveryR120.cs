using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110CommunityMailDeliveryR120
{
    public const string Ddl = """
CREATE TABLE IF NOT EXISTS cn110_community_mail_delivery_r120(
  account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  reward_kind TEXT NOT NULL,
  reward_stage INTEGER NOT NULL,
  character_id INTEGER NOT NULL,
  request_id TEXT NOT NULL UNIQUE,
  queued_at INTEGER NOT NULL,
  confirmed_at INTEGER,
  PRIMARY KEY(account_id,reward_kind,reward_stage));
""";

    public static Guid Request(long account, string kind, int stage)
        => new(SHA256.HashData(Encoding.UTF8.GetBytes($"community|{account}|{kind}|{stage}"))[..16]);

    public static bool IsQueued(SqliteConnection db, SqliteTransaction tx, long account,
        string kind, int stage, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
SELECT d.request_id FROM cn110_community_mail_delivery_r120 d
JOIN gm_mail_request r ON r.request_id=d.request_id
WHERE d.account_id=$a AND d.reward_kind=$kind AND d.reward_stage=$stage
""";
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$kind", kind);
        q.Parameters.AddWithValue("$stage", stage);
        if (q.ExecuteScalar() is not string) return false;
        q.CommandText = """
UPDATE cn110_community_mail_delivery_r120 SET confirmed_at=coalesce(confirmed_at,$now)
WHERE account_id=$a AND reward_kind=$kind AND reward_stage=$stage
""";
        q.Parameters.AddWithValue("$now", now);
        q.ExecuteNonQuery();
        return true;
    }

    public static void SaveQueued(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string kind, int stage, Guid request, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
INSERT INTO cn110_community_mail_delivery_r120
 (account_id,reward_kind,reward_stage,character_id,request_id,queued_at,confirmed_at)
VALUES($a,$kind,$stage,$c,$request,$now,NULL)
ON CONFLICT(account_id,reward_kind,reward_stage) DO NOTHING
""";
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$kind", kind);
        q.Parameters.AddWithValue("$stage", stage);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$request", request.ToString("N"));
        q.Parameters.AddWithValue("$now", now);
        q.ExecuteNonQuery();
    }

    public static void ConfirmQueued(SqliteConnection db, SqliteTransaction tx, long account, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
UPDATE cn110_community_mail_delivery_r120 SET confirmed_at=coalesce(confirmed_at,$now)
WHERE account_id=$a AND EXISTS(
  SELECT 1 FROM gm_mail_request r
  WHERE r.request_id=cn110_community_mail_delivery_r120.request_id)
""";
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$now", now);
        q.ExecuteNonQuery();
    }
}

public sealed partial class SqliteActivityEventStore
{
    internal static void PruneExpiredProjectionR120(SqliteConnection connection, SqliteTransaction transaction,
        long account, int eventId, string edition, long now)
    {
        using var q = connection.CreateCommand();
        q.Transaction = transaction;
        q.CommandText = """
DELETE FROM cn110_activity_projection_outbox_r119
WHERE account_id=$account AND event_id=$event AND edition<>$edition
""";
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$event", eventId);
        q.Parameters.AddWithValue("$edition", edition);
        q.ExecuteNonQuery();
    }
}
