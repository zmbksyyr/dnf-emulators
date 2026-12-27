#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class Cn110MaterialMarketR30
{
    public const string ListingReplayDdlR89 = """
        CREATE TABLE IF NOT EXISTS cn110_market_listing_receipt_r89(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          ticket INTEGER NOT NULL CHECK(ticket>0),
          listing INTEGER NOT NULL CHECK(listing>0),
          item INTEGER NOT NULL CHECK(item>1 AND item<=4294967295),
          quantity INTEGER NOT NULL CHECK(quantity>0),
          price INTEGER NOT NULL CHECK(price>0),
          hours INTEGER NOT NULL CHECK(hours IN(24,48)),
          response TEXT NOT NULL CHECK(length(response) BETWEEN 1 AND 1024),
          committed_at INTEGER NOT NULL CHECK(committed_at>=0),
          PRIMARY KEY(account_id,character_id,ticket));
        """;

    private static bool TryReplayListingR89(SqliteConnection db, SqliteTransaction tx,
        long account, long character, MaterialMarketOrderR30 order, out (string Text, bool Refresh) response)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT item,quantity,price,hours,response
            FROM cn110_market_listing_receipt_r89
            WHERE account_id=$account AND character_id=$character AND ticket=$ticket;
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$ticket", order.Ticket);
        using var row = q.ExecuteReader();
        if (!row.Read())
        {
            response = default;
            return false;
        }
        bool same = row.GetInt64(0) == order.Id && row.GetInt32(1) == order.Quantity &&
            row.GetInt32(2) == order.Price && row.GetInt32(3) == order.Hours;
        response = same ? (row.GetString(4), true) : ("该上架序号已用于不同参数的挂单。", false);
        return true;
    }

    private static void SaveListingReceiptR89(SqliteConnection db, SqliteTransaction tx,
        long account, long character, MaterialMarketOrderR30 order, long listing, string response, long now)
    {
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            INSERT INTO cn110_market_listing_receipt_r89(
              account_id,character_id,ticket,listing,item,quantity,price,hours,response,committed_at)
            VALUES($account,$character,$ticket,$listing,$item,$quantity,$price,$hours,$response,$now);
            """;
        q.Parameters.AddWithValue("$account", account);
        q.Parameters.AddWithValue("$character", character);
        q.Parameters.AddWithValue("$ticket", order.Ticket);
        q.Parameters.AddWithValue("$listing", listing);
        q.Parameters.AddWithValue("$item", order.Id);
        q.Parameters.AddWithValue("$quantity", order.Quantity);
        q.Parameters.AddWithValue("$price", order.Price);
        q.Parameters.AddWithValue("$hours", order.Hours);
        q.Parameters.AddWithValue("$response", response);
        q.Parameters.AddWithValue("$now", now);
        if (q.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Material-market listing receipt was not persisted");
    }
}
