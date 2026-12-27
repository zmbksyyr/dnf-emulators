#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MineWeekStoreR33(SqliteConnectionFactory factory)
{
    public sealed record Entry(long Account, long Character, int Week, int Tier, int Stage, Guid Token);
    public sealed record RewardDelivery(string ClaimId, uint ItemId, string Source);

    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_mine_week_r33(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 3), week INTEGER NOT NULL,
            cleared INTEGER NOT NULL CHECK(cleared BETWEEN 0 AND 4),
            token TEXT NOT NULL, PRIMARY KEY(account_id,tier));
        """;
    public const string WeeklySnapshotDdl = """
        CREATE TABLE IF NOT EXISTS cn110_red_mine_weekly(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            week INTEGER NOT NULL,
            revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
            payload BLOB NOT NULL,
            PRIMARY KEY(account_id, week));
        """;
    public const string ClaimReceiptDdl = """
        CREATE TABLE IF NOT EXISTS cn110_red_mine_claim_receipt(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            week INTEGER NOT NULL,
            claim_id TEXT NOT NULL,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            source TEXT NOT NULL,
            item_id INTEGER NOT NULL,
            mail_request_id TEXT NOT NULL,
            committed_at INTEGER NOT NULL CHECK(committed_at >= 0),
            PRIMARY KEY(account_id, week, claim_id));
        """;

    public static string StageClaimId(int tier, int stage) => $"stage:t{tier}:s{stage}";

    public static Guid DeterministicMailRequestId(long account, int week, string claimId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"redmine:claim:{account}:{week}:{claimId}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public static void EnsureTables(SqliteConnection db)
    {
        using var q=db.CreateCommand();
        q.CommandText=Ddl + SettlementReplayDdlR86 + EntryReplayDdlR103 + WeeklySnapshotDdl + ClaimReceiptDdl;
        q.ExecuteNonQuery();
    }

    private static void EnsureWeeklyAndClaimTables(SqliteConnection db, SqliteTransaction? tx)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = WeeklySnapshotDdl + ClaimReceiptDdl;
        q.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, long account, long actor, int week, int tier)
    {
        if (tier is <1 or >3) throw new ArgumentOutOfRangeException(nameof(tier));
        var q=db.CreateCommand();
        q.Transaction=tx;
        q.Parameters.AddWithValue("$a",account);
        q.Parameters.AddWithValue("$c",actor);
        q.Parameters.AddWithValue("$w",week);
        q.Parameters.AddWithValue("$t",tier);
        return q;
    }

    public int Cleared(long account,long actor,int week,int tier)
    {
        using var db=factory.Open();
        using var q=Command(db,null,account,actor,week,tier);
        q.CommandText="""
            SELECT coalesce((SELECT cleared FROM cn110_mine_week_r33 WHERE account_id=$a AND tier=$t AND week=$w),0)
            FROM character WHERE account_id=$a AND character_id=$c
            """;
        return q.ExecuteScalar() is long result ? checked((int)result) : throw new InvalidDataException("角色已切换。");
    }

    public Entry Start(long account,long actor,int week,int tier,int cleared)
    {
        if (cleared is <0 or >=4) throw new InvalidDataException("本周本档已经通关。");
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false);
        using var q=Command(db,tx,account,actor,week,tier);
        q.CommandText="""
            INSERT INTO cn110_mine_week_r33(account_id,tier,week,cleared,token)
            SELECT $a,$t,$w,0,'' FROM character WHERE character_id=$c AND account_id=$a
            ON CONFLICT(account_id,tier) DO UPDATE SET week=$w,cleared=0,token='' WHERE week<$w
            """;
        q.ExecuteNonQuery();
        RejectForeignEntryR105(db,tx,account,actor,week,tier,cleared);
        if(TryReplayEntryR103(db,tx,account,actor,week,tier,cleared,out Guid replayToken))
        {
            tx.Commit();
            return new(account,actor,week,tier,cleared+1,replayToken);
        }
        Guid token=Guid.NewGuid();
        q.Parameters.AddWithValue("$n",cleared);
        q.Parameters.AddWithValue("$token",token.ToString("N"));
        q.CommandText="""
            UPDATE cn110_mine_week_r33 SET token=$token WHERE account_id=$a AND tier=$t AND week=$w AND cleared=$n
            AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        if (q.ExecuteNonQuery()!=1) throw new InvalidDataException("铁矿进度已更新，请重新进场。");
        SaveEntryReceiptR103(db,tx,account,actor,week,tier,cleared,token,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        tx.Commit();
        return new(account,actor,week,tier,cleared+1,token);
    }

    public bool Complete(Entry entry,int currentWeek,uint finalBag,long now)
    {
        if (entry.Stage is <1 or >4) return false;
        using var db=factory.Open(); using var tx=db.BeginTransaction(deferred:false);
        EnsureWeeklyAndClaimTables(db,tx);
        if (TryReplaySettlementR86(db,tx,entry,finalBag))
        {
            tx.Commit();
            return true;
        }
        if (entry.Week!=currentWeek || entry.Stage==4 && finalBag==0) return false;
        using var q=Command(db,tx,entry.Account,entry.Character,entry.Week,entry.Tier);
        q.Parameters.AddWithValue("$n",entry.Stage-1);
        q.Parameters.AddWithValue("$token",entry.Token.ToString("N"));
        q.CommandText="""
            UPDATE cn110_mine_week_r33 SET cleared=cleared+1,token='' WHERE account_id=$a AND tier=$t
            AND week=$w AND cleared=$n AND token=$token
            AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            """;
        if (q.ExecuteNonQuery()!=1) return false;
        if (entry.Stage==4)
        {
            string claimId = StageClaimId(entry.Tier, 4);
            using var chk = db.CreateCommand();
            chk.Transaction = tx;
            chk.Parameters.AddWithValue("$a", entry.Account);
            chk.Parameters.AddWithValue("$w", entry.Week);
            chk.Parameters.AddWithValue("$cid", claimId);
            chk.CommandText = "SELECT COUNT(*) FROM cn110_red_mine_claim_receipt WHERE account_id=$a AND week=$w AND claim_id=$cid";
            if (Convert.ToInt64(chk.ExecuteScalar()) == 0)
            {
                byte[] state=new byte[212];
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2),finalBag);
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),1);
                MailAttachment bag=new(finalBag,1,state,[],[]);
                if (!SqliteInventoryStore.QueueMail(db,tx,entry.Account,entry.Character,entry.Token,"赤红铁矿",[bag],now,checked(now+30L*86400)))
                    throw new InvalidDataException("奖励袋投递失败，请腾出邮箱位置再结算。");
                InsertClaimReceipt(db, tx, entry.Account, entry.Week, claimId, entry.Character, "auto-stage4", finalBag, entry.Token.ToString("N"), now);
            }
        }
        SaveSettlementReceiptR86(db,tx,entry,finalBag,now);
        tx.Commit();
        return true;
    }

    public HashSet<string> ListClaimedRewardIds(long account, int week)
    {
        using var db = factory.Open();
        EnsureWeeklyAndClaimTables(db, null);
        using var q = db.CreateCommand();
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$w", week);
        q.CommandText = "SELECT claim_id FROM cn110_red_mine_claim_receipt WHERE account_id=$a AND week=$w";
        HashSet<string> set = new(StringComparer.Ordinal);
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            set.Add(r.GetString(0));
        }
        return set;
    }

    /// <summary>
    /// Atomically persists the updated Red Mine weekly snapshot, inserts permanent claim receipts,
    /// and delivers deterministic mail attachments inside ONE SQLite IMMEDIATE transaction.
    /// If snapshot write fails, mailbox is full, or any claim_id was already claimed, the entire
    /// transaction rolls back so ZERO mail is delivered and NO state diverges.
    /// </summary>
    public bool ClaimWeeklyRewardsAtomically(
        long account,
        long character,
        int week,
        byte[] nextSnapshotPayload,
        IReadOnlyList<RewardDelivery> deliveries,
        long nowUnixSeconds,
        bool deliverMail)
    {
        ArgumentNullException.ThrowIfNull(nextSnapshotPayload);
        if (deliveries.Count == 0)
        {
            throw new ArgumentException("At least one reward delivery is required", nameof(deliveries));
        }

        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        EnsureWeeklyAndClaimTables(db, tx);

        // 1. Validate character ownership and persist weekly snapshot FIRST inside this transaction.
        using (var own = db.CreateCommand())
        {
            own.Transaction = tx;
            own.Parameters.AddWithValue("$a", account);
            own.Parameters.AddWithValue("$c", character);
            own.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
            if (Convert.ToInt64(own.ExecuteScalar()) != 1)
            {
                return false;
            }
        }

        using (var save = db.CreateCommand())
        {
            save.Transaction = tx;
            save.Parameters.AddWithValue("$a", account);
            save.Parameters.AddWithValue("$w", week);
            save.Parameters.AddWithValue("$p", nextSnapshotPayload);
            save.CommandText = """
                INSERT INTO cn110_red_mine_weekly(account_id, week, revision, payload)
                VALUES($a, $w, 1, $p)
                ON CONFLICT(account_id, week) DO UPDATE SET revision=revision+1, payload=$p
                """;
            save.ExecuteNonQuery();
        }

        // 2. Check durable claim receipts + queue deterministic mail atomically in the SAME transaction.
        foreach (RewardDelivery d in deliveries)
        {
            if (string.IsNullOrWhiteSpace(d.ClaimId) || d.ItemId == 0)
            {
                throw new InvalidDataException("无效的赤红铁矿领奖凭证。");
            }

            using (var chk = db.CreateCommand())
            {
                chk.Transaction = tx;
                chk.Parameters.AddWithValue("$a", account);
                chk.Parameters.AddWithValue("$w", week);
                chk.Parameters.AddWithValue("$cid", d.ClaimId);
                chk.CommandText = "SELECT COUNT(*) FROM cn110_red_mine_claim_receipt WHERE account_id=$a AND week=$w AND claim_id=$cid";
                if (Convert.ToInt64(chk.ExecuteScalar()) > 0)
                {
                    throw new InvalidDataException("该赤红铁矿奖励已领取，不可重复领取。");
                }
            }

            Guid mailRequestId = DeterministicMailRequestId(account, week, d.ClaimId);
            if (deliverMail)
            {
                byte[] st = new byte[212];
                BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(2), d.ItemId);
                BinaryPrimitives.WriteUInt32LittleEndian(st.AsSpan(6), 1u);
                MailAttachment att = new(d.ItemId, 1u, st, Array.Empty<byte>(), Array.Empty<byte>());
                if (!SqliteInventoryStore.QueueMail(db, tx, account, character, mailRequestId, "赤红铁矿", [att], nowUnixSeconds, checked(nowUnixSeconds + 30L * 86400)))
                {
                    return false;
                }
            }

            InsertClaimReceipt(db, tx, account, week, d.ClaimId, character, d.Source, d.ItemId, mailRequestId.ToString("N"), nowUnixSeconds);
        }

        tx.Commit();
        return true;
    }

    private static void InsertClaimReceipt(
        SqliteConnection db,
        SqliteTransaction tx,
        long account,
        int week,
        string claimId,
        long character,
        string source,
        uint itemId,
        string mailRequestId,
        long nowUnixSeconds)
    {
        using var ins = db.CreateCommand();
        ins.Transaction = tx;
        ins.Parameters.AddWithValue("$a", account);
        ins.Parameters.AddWithValue("$w", week);
        ins.Parameters.AddWithValue("$cid", claimId);
        ins.Parameters.AddWithValue("$c", character);
        ins.Parameters.AddWithValue("$src", source);
        ins.Parameters.AddWithValue("$item", itemId);
        ins.Parameters.AddWithValue("$mreq", mailRequestId);
        ins.Parameters.AddWithValue("$now", nowUnixSeconds);
        ins.CommandText = """
            INSERT INTO cn110_red_mine_claim_receipt(
                account_id, week, claim_id, character_id, source, item_id, mail_request_id, committed_at)
            VALUES($a, $w, $cid, $c, $src, $item, $mreq, $now)
            """;
        if (ins.ExecuteNonQuery() != 1)
        {
            throw new InvalidOperationException("Red Mine claim receipt was not persisted");
        }
    }

    public byte[]? LoadWeeklySnapshot(long account, int week)
    {
        using var db = factory.Open();
        EnsureWeeklyAndClaimTables(db, null);
        using var q = db.CreateCommand();
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$w", week);
        q.CommandText = "SELECT payload FROM cn110_red_mine_weekly WHERE account_id=$a AND week=$w";
        return q.ExecuteScalar() as byte[];
    }

    public void SaveWeeklySnapshot(long account, int week, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        EnsureWeeklyAndClaimTables(db, tx);
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$w", week);
        q.Parameters.AddWithValue("$p", payload);
        q.CommandText = """
            INSERT INTO cn110_red_mine_weekly(account_id, week, revision, payload)
            VALUES($a, $w, 1, $p)
            ON CONFLICT(account_id, week) DO UPDATE SET revision=revision+1, payload=$p
            """;
        q.ExecuteNonQuery();
        tx.Commit();
    }

    public void AbandonPendingEntry(long account, long actor, int week, int tier)
    {
        if (tier is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(tier));
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var q = Command(db, tx, account, actor, week, tier);
        q.CommandText = """
            UPDATE cn110_mine_week_r33 SET token='' WHERE account_id=$a AND tier=$t AND week=$w;
            DELETE FROM cn110_mine_entry_receipt_r103 WHERE account_id=$a AND tier=$t AND week=$w;
            """;
        q.ExecuteNonQuery();
        tx.Commit();
    }
}
