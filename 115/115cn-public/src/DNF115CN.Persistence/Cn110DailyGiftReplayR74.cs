using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110DailyGiftR47
{
    public Receipt PurchaseReplaySafe(long account, long character, string requestKey, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(requestKey) || requestKey.Length > 256 ||
            string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length > 128)
            throw new ArgumentException("Invalid daily gift request identity");

        string day = Today();
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$d", day);
        q.Parameters.AddWithValue("$request", requestKey);
        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS cn110_daily_gift_r47(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                purchase_day TEXT NOT NULL,
                character_id INTEGER NOT NULL,
                gold_delta INTEGER NOT NULL,
                cash_delta INTEGER NOT NULL,
                PRIMARY KEY(account_id,purchase_day));
            CREATE TABLE IF NOT EXISTS cn110_daily_gift_request_r74(
                account_id INTEGER NOT NULL,
                purchase_day TEXT NOT NULL,
                request_key TEXT NOT NULL CHECK(length(request_key) BETWEEN 1 AND 256),
                fingerprint TEXT NOT NULL CHECK(length(fingerprint) BETWEEN 1 AND 128),
                PRIMARY KEY(account_id,purchase_day,request_key),
                FOREIGN KEY(account_id,purchase_day)
                    REFERENCES cn110_daily_gift_r47(account_id,purchase_day) ON DELETE CASCADE);
            """;
        q.ExecuteNonQuery();
        Cn110DailyGiftSnapshotR109.Ensure(db, tx);

        q.CommandText = "SELECT gold FROM character_wallet WHERE character_id=$c AND EXISTS (SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        if (q.ExecuteScalar() is not long gold)
            return new(PurchaseStatus.AccountMissing, day, 0, 0);
        q.CommandText = "SELECT COALESCE((SELECT balance FROM account_cash WHERE account_id=$a),0)";
        long cash = Convert.ToInt64(q.ExecuteScalar());
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_daily_gift_r47 WHERE account_id=$a AND purchase_day=$d)";
        if (Convert.ToInt32(q.ExecuteScalar()) != 0)
        {
            q.CommandText = """
                SELECT fingerprint FROM cn110_daily_gift_request_r74
                WHERE account_id=$a AND purchase_day=$d AND request_key=$request
                """;
            if (q.ExecuteScalar() is string stored && stored == fingerprint)
                return Cn110DailyGiftSnapshotR109.TryReplay(db,tx,account,day,requestKey,fingerprint,out var replayed)
                    ? replayed : new(PurchaseStatus.Replayed, day, gold, cash);
            return new(PurchaseStatus.AlreadyBought, day, gold, cash);
        }
        if (gold < Price) return new(PurchaseStatus.InsufficientGold, day, gold, cash);
        if (gold > uint.MaxValue - (GoldReward - Price)) return new(PurchaseStatus.GoldOverflow, day, gold, cash);
        if (cash > int.MaxValue - CashReward) return new(PurchaseStatus.CashOverflow, day, gold, cash);

        q.Parameters.AddWithValue("$net", GoldReward - Price);
        q.Parameters.AddWithValue("$gold", gold);
        q.CommandText = "UPDATE character_wallet SET gold=gold+$net WHERE character_id=$c AND gold=$gold";
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Daily gift wallet changed during purchase");

        q.Parameters.AddWithValue("$newcash", cash + CashReward);
        q.CommandText = """
            INSERT INTO account_cash(account_id,balance) VALUES($a,$newcash)
            ON CONFLICT(account_id) DO UPDATE SET balance=excluded.balance
            """;
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Daily gift cash credit failed");

        q.Parameters.AddWithValue("$key", "r47-daily-gift:" + day);
        q.Parameters.AddWithValue("$cashreward", CashReward);
        q.CommandText = """
            INSERT INTO account_cash_receipt(account_id,operation_key,fingerprint,delta,balance_after,created_at)
            VALUES($a,$key,'r47:daily-gift:gold-price-1:gold-10000000:cash-100000',$cashreward,$newcash,
                strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            INSERT INTO cn110_daily_gift_r47(account_id,purchase_day,character_id,gold_delta,cash_delta)
            VALUES($a,$d,$c,$net,$cashreward);
            INSERT INTO cn110_daily_gift_request_r74(account_id,purchase_day,request_key,fingerprint)
            VALUES($a,$d,$request,$fingerprint);
            """;
        q.ExecuteNonQuery();
        Cn110DailyGiftSnapshotR109.Save(db,tx,account,day,requestKey,fingerprint,
            gold + GoldReward - Price,cash + CashReward);
        tx.Commit();
        return new(PurchaseStatus.Applied, day, gold + GoldReward - Price, cash + CashReward);
    }
}
