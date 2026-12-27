using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>R47: account-wide daily gift. One gold paid, 10,000,000 gold and 100,000 cash credited atomically.</summary>
public sealed partial class Cn110DailyGiftR47(SqliteConnectionFactory factory, TimeProvider? clock = null, TimeSpan? utcOffset = null)
{
    public enum PurchaseStatus { Applied, Replayed, AlreadyBought, AccountMissing, InsufficientGold, GoldOverflow, CashOverflow }
    public sealed record Receipt(PurchaseStatus Status, string Day, long Gold, long Cash);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly TimeSpan offset = utcOffset ?? TimeSpan.FromHours(8);
    public const long Price = 1;
    public const long GoldReward = 10_000_000;
    public const long CashReward = 100_000;

    public string Today() => time.GetUtcNow().ToOffset(offset).ToString("yyyy-MM-dd");

    public Receipt Purchase(long account, long character)
    {
        var day = Today();
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false); // serializes simultaneous characters on one account
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$d", day);
        q.CommandText = @"CREATE TABLE IF NOT EXISTS cn110_daily_gift_r47(
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            purchase_day TEXT NOT NULL,
            character_id INTEGER NOT NULL,
            gold_delta INTEGER NOT NULL,
            cash_delta INTEGER NOT NULL,
            PRIMARY KEY(account_id,purchase_day));";
        q.ExecuteNonQuery();
        q.CommandText = "SELECT gold FROM character_wallet WHERE character_id=$c AND EXISTS (SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        var before = q.ExecuteScalar();
        if (before is not long gold) return new(PurchaseStatus.AccountMissing, day, 0, 0);
        q.CommandText = "SELECT COALESCE((SELECT balance FROM account_cash WHERE account_id=$a),0)";
        long cash = Convert.ToInt64(q.ExecuteScalar());
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_daily_gift_r47 WHERE account_id=$a AND purchase_day=$d)";
        if (Convert.ToInt32(q.ExecuteScalar()) != 0)
            return new(PurchaseStatus.AlreadyBought, day, gold, cash);
        if (gold < Price) return new(PurchaseStatus.InsufficientGold, day, gold, cash);
        if (gold > uint.MaxValue - (GoldReward - Price))
            return new(PurchaseStatus.GoldOverflow, day, gold, cash);
        if (cash > int.MaxValue - CashReward)
            return new(PurchaseStatus.CashOverflow, day, gold, cash);

        q.CommandText = "UPDATE character_wallet SET gold=gold+$net WHERE character_id=$c AND gold=$gold";
        q.Parameters.AddWithValue("$net", GoldReward - Price);
        q.Parameters.AddWithValue("$gold", gold);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Daily gift wallet changed during purchase");
        q.CommandText = @"INSERT INTO account_cash(account_id,balance) VALUES($a,$newcash)
            ON CONFLICT(account_id) DO UPDATE SET balance=excluded.balance";
        q.Parameters.AddWithValue("$newcash", cash + CashReward);
        if (q.ExecuteNonQuery() != 1) throw new InvalidOperationException("Daily gift cash credit failed");
        q.CommandText = @"INSERT INTO account_cash_receipt(account_id,operation_key,fingerprint,delta,balance_after,created_at)
            VALUES($a,$key,$fingerprint,$cashreward,$newcash,strftime('%Y-%m-%dT%H:%M:%fZ','now'))";
        q.Parameters.AddWithValue("$key", "r47-daily-gift:" + day);
        q.Parameters.AddWithValue("$fingerprint", "r47:daily-gift:gold-price-1:gold-10000000:cash-100000");
        q.Parameters.AddWithValue("$cashreward", CashReward);
        q.ExecuteNonQuery();
        q.CommandText = "INSERT INTO cn110_daily_gift_r47(account_id,purchase_day,character_id,gold_delta,cash_delta) VALUES($a,$d,$c,$net,$cashreward)";
        q.ExecuteNonQuery();
        tx.Commit();
        return new(PurchaseStatus.Applied, day, gold + GoldReward - Price, cash + CashReward);
    }

    public bool BoughtToday(long account)
    {
        using var db = factory.Open();
        using var q = db.CreateCommand();
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='cn110_daily_gift_r47')";
        if (Convert.ToInt32(q.ExecuteScalar()) == 0) return false;
        q.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_daily_gift_r47 WHERE account_id=$a AND purchase_day=$d)";
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$d", Today());
        return Convert.ToInt32(q.ExecuteScalar()) != 0;
    }
}
