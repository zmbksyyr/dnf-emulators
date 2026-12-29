#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MaterialMarketR30
{
    public const string TradeReplayDdlR88 = """
        CREATE TABLE IF NOT EXISTS cn110_market_trade_receipt_r88(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          listing INTEGER NOT NULL CHECK(listing>0),
          operation TEXT NOT NULL CHECK(operation IN('buy','cancel')),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          refresh INTEGER NOT NULL CHECK(refresh IN(0,1)),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,character_id,listing,operation));
        """;

    private static bool TryReplayTradeR88(SqliteConnection db, SqliteTransaction tx,
        long account, long character, MaterialMarketOrderR30 order, out (string Text, bool Refresh) response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT response,refresh FROM cn110_market_trade_receipt_r88
            WHERE account_id=$account AND character_id=$character
              AND listing=$listing AND operation=$operation;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$listing", order.Id);
        q.Parameters.AddWithValue("$operation", order.Verb);
        using var row = q.ExecuteReader();
        if (row.Read())
        {
            response = (row.GetString(0), row.GetInt32(1) != 0);
            return true;
        }
        response = default;
        return false;
    }

    private static void SaveTradeReceiptR88(SqliteConnection db, SqliteTransaction tx,
        long account, long character, MaterialMarketOrderR30 order,
        (string Text, bool Refresh) response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_market_trade_receipt_r88(
              account_id,character_id,listing,operation,response,refresh,committed_at)
            VALUES($account,$character,$listing,$operation,$response,$refresh,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$listing", order.Id);
        q.Parameters.AddWithValue("$operation", order.Verb);
        q.Parameters.AddWithValue("$response", response.Text);
        q.Parameters.AddWithValue("$refresh", response.Refresh ? 1 : 0);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Material-market trade receipt was not persisted");
    }
}
