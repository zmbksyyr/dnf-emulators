using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public static class Cn110DailyGiftSnapshotR109
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS cn110_daily_gift_response_r109(
          account_id INTEGER NOT NULL,
          purchase_day TEXT NOT NULL,
          request_key TEXT NOT NULL CHECK(length(request_key) BETWEEN 1 AND 256),
          fingerprint TEXT NOT NULL CHECK(length(fingerprint) BETWEEN 1 AND 128),
          gold_after INTEGER NOT NULL CHECK(gold_after>=0),
          cash_after INTEGER NOT NULL CHECK(cash_after>=0),
          PRIMARY KEY(account_id,purchase_day,request_key),
          FOREIGN KEY(account_id,purchase_day,request_key)
            REFERENCES cn110_daily_gift_request_r74(account_id,purchase_day,request_key)
            ON DELETE CASCADE);
        """;

    public static void Ensure(SqliteConnection db, SqliteTransaction tx)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = Ddl;
        q.ExecuteNonQuery();
    }

    public static bool TryReplay(SqliteConnection db, SqliteTransaction tx, long account,
        string day, string requestKey, string fingerprint, out Cn110DailyGiftR47.Receipt receipt)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT gold_after,cash_after FROM cn110_daily_gift_response_r109
            WHERE account_id=$account AND purchase_day=$day AND request_key=$request
              AND fingerprint=$fingerprint;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$request", requestKey);
        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        using var row = q.ExecuteReader();
        if (!row.Read())
        {
            receipt = default!;
            return false;
        }
        receipt = new(Cn110DailyGiftR47.PurchaseStatus.Replayed, day, row.GetInt64(0), row.GetInt64(1));
        return true;
    }

    public static void Save(SqliteConnection db, SqliteTransaction tx, long account,
        string day, string requestKey, string fingerprint, long goldAfter, long cashAfter)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_daily_gift_response_r109(
              account_id,purchase_day,request_key,fingerprint,gold_after,cash_after)
            VALUES($account,$day,$request,$fingerprint,$gold,$cash);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$day", day);
        q.Parameters.AddWithValue("$request", requestKey);
        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        q.Parameters.AddWithValue("$gold", goldAfter);
        q.Parameters.AddWithValue("$cash", cashAfter);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Daily gift replay snapshot was not persisted");
    }
}
