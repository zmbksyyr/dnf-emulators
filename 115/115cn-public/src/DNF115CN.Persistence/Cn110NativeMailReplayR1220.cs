#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110NativeMailReplayStateR1220(
    bool Accepted,
    bool Committed,
    int Stage,
    string Notice);

public sealed partial class SqliteInventoryStore
{
    public const string NativeMailReplaySchemaR1220 = """
        CREATE TABLE IF NOT EXISTS cn110_native_mail_replay_r1220(
            operation_key TEXT PRIMARY KEY,
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
            mail_ids TEXT NOT NULL,
            state TEXT NOT NULL CHECK(state IN ('prepared','committed')),
            stage INTEGER NOT NULL DEFAULT 0 CHECK(stage BETWEEN 0 AND 4),
            prepared_at INTEGER NOT NULL,
            committed_at INTEGER,
            updated_at INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS cn110_native_mail_item_r1220(
            mail_id INTEGER PRIMARY KEY REFERENCES character_mail(mail_id) ON DELETE CASCADE,
            operation_key TEXT NOT NULL REFERENCES cn110_native_mail_replay_r1220(operation_key) ON DELETE CASCADE);
        """;

    public const long NativeMailPreparedLeaseSecondsR1220 = 60;

    public static void EnsureNativeMailReplayTablesR1220(SqliteConnection db)
    {
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = NativeMailReplaySchemaR1220;
        q.ExecuteNonQuery();
        // Startup recovery: promote any stale 'prepared' replay whose items are all claimed,
        // and purge remaining interrupted 'prepared' locks so unclaimed mail is never permanently stuck.
        using SqliteCommand recover = db.CreateCommand();
        recover.CommandText = """
            UPDATE cn110_native_mail_replay_r1220
            SET state='committed',committed_at=coalesce(committed_at,updated_at)
            WHERE state='prepared'
              AND length(mail_ids)>0
              AND (SELECT count(*) FROM cn110_native_mail_item_r1220 r WHERE r.operation_key=cn110_native_mail_replay_r1220.operation_key) = (length(mail_ids) - length(replace(mail_ids, ',', '')) + 1)
              AND NOT EXISTS(
                SELECT 1 FROM cn110_native_mail_item_r1220 r
                LEFT JOIN character_mail m ON m.mail_id=r.mail_id AND m.character_id=cn110_native_mail_replay_r1220.character_id
                WHERE r.operation_key=cn110_native_mail_replay_r1220.operation_key AND (m.mail_id IS NULL OR m.status<>1));
            DELETE FROM cn110_native_mail_item_r1220
            WHERE operation_key IN (SELECT operation_key FROM cn110_native_mail_replay_r1220 WHERE state='prepared');
            DELETE FROM cn110_native_mail_replay_r1220 WHERE state='prepared';
            """;
        recover.ExecuteNonQuery();
    }

    public Cn110NativeMailReplayStateR1220 PrepareNativeMailReplayR1220(
        string operationKey,
        long account,
        long character,
        IReadOnlyList<long> ids,
        ReadOnlySpan<byte> request,
        long now)
    {
        if (string.IsNullOrWhiteSpace(operationKey) || ids.Count is < 1 or > 100 ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count || request.Length == 0)
            return new(false, false, 0, "邮件请求无效。");
        byte[] fingerprint = SHA256.HashData(request);
        string mailIds = string.Join(",", ids.OrderBy(id => id));
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        q.Parameters.AddWithValue("$ids", mailIds);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            SELECT account_id,character_id,fingerprint,mail_ids,state,stage
            FROM cn110_native_mail_replay_r1220 WHERE operation_key=$key
            """;
        using (SqliteDataReader replay = q.ExecuteReader())
        {
            if (replay.Read())
            {
                bool exact = replay.GetInt64(0) == account && replay.GetInt64(1) == character &&
                    CryptographicOperations.FixedTimeEquals((byte[])replay[2], fingerprint) &&
                    string.Equals(replay.GetString(3), mailIds, StringComparison.Ordinal);
                string state = replay.GetString(4);
                int stage = replay.GetInt32(5);
                replay.Close();
                if (!exact) return new(false, false, 0, "邮件请求序号已绑定其他正文。");
                if (state == "committed")
                {
                    tx.Commit();
                    return new(true, true, stage, "邮件附件已领取。");
                }
                if (AllReservedMailClaimedR1220(q, ids))
                {
                    q.CommandText = """
                        UPDATE cn110_native_mail_replay_r1220
                        SET state='committed',committed_at=coalesce(committed_at,$now),updated_at=$now
                        WHERE operation_key=$key AND state='prepared'
                        """;
                    q.ExecuteNonQuery();
                    tx.Commit();
                    return new(true, true, stage, "邮件附件已领取。");
                }
                q.Parameters.AddWithValue("$id", 0L);
                foreach (long id in ids)
                {
                    if (!TryReclaimStaleItemLockR1220(db, tx, id, operationKey, now))
                    {
                        return new(false, false, 0, "邮件正在由另一领取请求处理。");
                    }
                    q.Parameters["$id"].Value = id;
                    q.CommandText = """
                        SELECT count(*) FROM character_mail
                        WHERE mail_id=$id AND character_id=$c AND status=0
                          AND deleted_at IS NULL AND expires_at>$now
                        """;
                    if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
                    {
                        q.CommandText = "INSERT OR IGNORE INTO cn110_native_mail_item_r1220(mail_id,operation_key) VALUES($id,$key)";
                        q.ExecuteNonQuery();
                    }
                }
                q.CommandText = """
                    UPDATE cn110_native_mail_replay_r1220
                    SET updated_at=$now
                    WHERE operation_key=$key AND state='prepared'
                    """;
                q.ExecuteNonQuery();
                tx.Commit();
                return new(true, false, stage, "邮件领取请求已准备。");
            }
        }
        q.CommandText = "SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c";
        if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            return new(false, false, 0, "当前角色已切换。");
        q.Parameters.AddWithValue("$id", 0L);
        foreach (long id in ids)
        {
            q.Parameters["$id"].Value = id;
            q.CommandText = """
                SELECT count(*) FROM character_mail
                WHERE mail_id=$id AND character_id=$c AND status=0
                  AND deleted_at IS NULL AND expires_at>$now
                """;
            if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                return new(false, false, 0, "邮件不存在、已领取、已删除或已过期。");
            if (!TryReclaimStaleItemLockR1220(db, tx, id, operationKey, now))
                return new(false, false, 0, "邮件正在由另一领取请求处理。");
        }
        q.CommandText = """
            INSERT INTO cn110_native_mail_replay_r1220(
                operation_key,account_id,character_id,fingerprint,mail_ids,state,stage,prepared_at,updated_at)
            VALUES($key,$a,$c,$fingerprint,$ids,'prepared',0,$now,$now)
            """;
        q.ExecuteNonQuery();
        foreach (long id in ids)
        {
            q.Parameters["$id"].Value = id;
            q.CommandText = "INSERT INTO cn110_native_mail_item_r1220(mail_id,operation_key) VALUES($id,$key)";
            q.ExecuteNonQuery();
        }
        tx.Commit();
        return new(true, false, 0, "邮件领取请求已准备。");
    }

    public bool CompleteNativeMailReplayR1220(string operationKey, long account, long character, long now)
    {
        if (string.IsNullOrWhiteSpace(operationKey)) return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            SELECT mail_ids FROM cn110_native_mail_replay_r1220
            WHERE operation_key=$key AND account_id=$a AND character_id=$c AND state='prepared'
            """;
        if (q.ExecuteScalar() is not string mailIdsRaw)
        {
            tx.Commit();
            return false;
        }
        long[] ids = ParseMailIdsR1220(mailIdsRaw);
        if (ids.Length == 0 || !AllReservedMailClaimedR1220(q, ids))
        {
            tx.Commit();
            return false;
        }
        q.CommandText = """
            UPDATE cn110_native_mail_replay_r1220
            SET state='committed',committed_at=coalesce(committed_at,$now),updated_at=$now
            WHERE operation_key=$key AND account_id=$a AND character_id=$c AND state='prepared'
            """;
        bool changed = q.ExecuteNonQuery() == 1;
        tx.Commit();
        return changed;
    }

    public bool ReleaseNativeMailReplayR1220(string operationKey, long account, long character)
    {
        if (string.IsNullOrWhiteSpace(operationKey)) return false;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        // Strip item locks for any mail that is still unclaimed (status<>1), breaking partial-claim deadlocks
        // while preserving locks on mails that already transitioned to status=1.
        q.CommandText = """
            DELETE FROM cn110_native_mail_item_r1220
            WHERE operation_key=$key
              AND EXISTS(
                SELECT 1 FROM cn110_native_mail_replay_r1220 p
                WHERE p.operation_key=$key AND p.account_id=$a AND p.character_id=$c AND p.state='prepared')
              AND NOT EXISTS(
                SELECT 1 FROM character_mail m
                WHERE m.mail_id=cn110_native_mail_item_r1220.mail_id AND m.character_id=$c AND m.status=1)
            """;
        int releasedItems = q.ExecuteNonQuery();
        q.CommandText = """
            DELETE FROM cn110_native_mail_replay_r1220
            WHERE operation_key=$key AND account_id=$a AND character_id=$c AND state='prepared'
              AND NOT EXISTS(
                SELECT 1 FROM cn110_native_mail_item_r1220 r
                JOIN character_mail m ON m.mail_id=r.mail_id
                WHERE r.operation_key=$key AND m.character_id=$c AND m.status=1)
            """;
        bool released = q.ExecuteNonQuery() == 1;
        if (released)
        {
            q.CommandText = "DELETE FROM cn110_native_mail_item_r1220 WHERE operation_key=$key";
            q.ExecuteNonQuery();
        }
        tx.Commit();
        return released || releasedItems > 0;
    }

    public int AdvanceNativeMailReplayR1220(string operationKey, long account, long character, int stage, long now)
    {
        if (stage is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$stage", stage);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            UPDATE cn110_native_mail_replay_r1220
            SET stage=max(stage,$stage),updated_at=$now
            WHERE operation_key=$key AND account_id=$a AND character_id=$c AND state='committed'
            """;
        q.ExecuteNonQuery();
        q.CommandText = "SELECT stage FROM cn110_native_mail_replay_r1220 WHERE operation_key=$key AND account_id=$a AND character_id=$c";
        int current = Convert.ToInt32(q.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        tx.Commit();
        return current;
    }

    private static bool TryReclaimStaleItemLockR1220(
        SqliteConnection db,
        SqliteTransaction tx,
        long mailId,
        string currentOperationKey,
        long now)
    {
        string? owner;
        string? state = null;
        long preparedAt = 0;
        long updatedAt = 0;
        using (SqliteCommand inspect = db.CreateCommand())
        {
            inspect.Transaction = tx;
            inspect.Parameters.AddWithValue("$id", mailId);
            inspect.CommandText = """
                SELECT r.operation_key, p.state, p.prepared_at, p.updated_at
                FROM cn110_native_mail_item_r1220 r
                LEFT JOIN cn110_native_mail_replay_r1220 p ON p.operation_key=r.operation_key
                WHERE r.mail_id=$id
                """;
            using SqliteDataReader reader = inspect.ExecuteReader();
            if (!reader.Read())
            {
                return true;
            }
            owner = reader.GetString(0);
            if (string.Equals(owner, currentOperationKey, StringComparison.Ordinal))
            {
                return true;
            }
            if (!reader.IsDBNull(1))
            {
                state = reader.GetString(1);
                preparedAt = reader.GetInt64(2);
                updatedAt = reader.GetInt64(3);
            }
        }
        if (state == null)
        {
            using SqliteCommand delOrphan = db.CreateCommand();
            delOrphan.Transaction = tx;
            delOrphan.Parameters.AddWithValue("$id", mailId);
            delOrphan.CommandText = "DELETE FROM cn110_native_mail_item_r1220 WHERE mail_id=$id";
            delOrphan.ExecuteNonQuery();
            return true;
        }
        if (state != "prepared")
        {
            return false;
        }
        long lastActivity = Math.Max(preparedAt, updatedAt);
        if (now < lastActivity || (now - lastActivity) < NativeMailPreparedLeaseSecondsR1220)
        {
            return false;
        }
        using (SqliteCommand strip = db.CreateCommand())
        {
            strip.Transaction = tx;
            strip.Parameters.AddWithValue("$owner", owner);
            strip.CommandText = """
                DELETE FROM cn110_native_mail_item_r1220
                WHERE operation_key=$owner
                  AND NOT EXISTS(
                    SELECT 1 FROM character_mail m
                    WHERE m.mail_id=cn110_native_mail_item_r1220.mail_id AND m.status=1)
                """;
            strip.ExecuteNonQuery();
        }
        using (SqliteCommand cleanup = db.CreateCommand())
        {
            cleanup.Transaction = tx;
            cleanup.Parameters.AddWithValue("$owner", owner);
            cleanup.CommandText = """
                DELETE FROM cn110_native_mail_replay_r1220
                WHERE operation_key=$owner AND state='prepared'
                  AND NOT EXISTS(
                    SELECT 1 FROM cn110_native_mail_item_r1220 r
                    WHERE r.operation_key=$owner)
                """;
            cleanup.ExecuteNonQuery();
        }
        using (SqliteCommand check = db.CreateCommand())
        {
            check.Transaction = tx;
            check.Parameters.AddWithValue("$id", mailId);
            check.CommandText = "SELECT count(*) FROM cn110_native_mail_item_r1220 WHERE mail_id=$id";
            return Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
        }
    }

    private static long[] ParseMailIdsR1220(string mailIds)
    {
        if (string.IsNullOrWhiteSpace(mailIds)) return Array.Empty<long>();
        string[] parts = mailIds.Split(',', StringSplitOptions.RemoveEmptyEntries);
        long[] ids = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            {
                return Array.Empty<long>();
            }
            ids[i] = id;
        }
        return ids;
    }

    private static bool AllReservedMailClaimedR1220(SqliteCommand q, IReadOnlyList<long> ids)
    {
        if (!q.Parameters.Contains("$idCheck"))
        {
            q.Parameters.AddWithValue("$idCheck", 0L);
        }
        foreach (long id in ids)
        {
            q.Parameters["$idCheck"].Value = id;
            q.CommandText = """
                SELECT count(*) FROM cn110_native_mail_item_r1220 r
                JOIN character_mail m ON m.mail_id=r.mail_id
                WHERE r.operation_key=$key AND r.mail_id=$idCheck
                  AND m.character_id=$c AND m.status=1
                """;
            if (Convert.ToInt64(q.ExecuteScalar(), CultureInfo.InvariantCulture) != 1) return false;
        }
        return true;
    }
}
