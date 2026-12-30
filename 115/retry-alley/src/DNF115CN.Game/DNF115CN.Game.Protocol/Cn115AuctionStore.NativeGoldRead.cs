using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol;

// Source-external draft: compile in the same assembly/type as existing gold
// journals; private columns/readers/Open are shared through this partial.
public sealed partial class Cn115AuctionStore
{
    public IReadOnlyList<Cn115GoldSell> PendingNativeGoldSellsAfter(int limit, long created, string? key)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT " + SellColumns + " FROM gold_sell_journal WHERE stage=0 AND operation_key GLOB 'n183g:*' AND ($key IS NULL OR created_at>$created OR (created_at=$created AND operation_key>$key)) ORDER BY created_at,operation_key LIMIT $limit";
        q.Parameters.AddWithValue("$created", created); q.Parameters.AddWithValue("$key", (object?)key ?? DBNull.Value);
        q.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var r = q.ExecuteReader(); var result = new List<Cn115GoldSell>(); while (r.Read()) result.Add(ReadSell(r)); return result;
    }

    public IReadOnlyList<Cn115GoldPurchase> PendingNativeGoldPurchasesAfter(int limit, long created, string? key)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT " + PurchaseColumns + " FROM gold_purchase_journal WHERE stage BETWEEN 0 AND 2 AND operation_key GLOB 'n185g:*' AND ($key IS NULL OR created_at>$created OR (created_at=$created AND operation_key>$key)) ORDER BY created_at,operation_key LIMIT $limit";
        q.Parameters.AddWithValue("$created", created); q.Parameters.AddWithValue("$key", (object?)key ?? DBNull.Value);
        q.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var r = q.ExecuteReader(); var result = new List<Cn115GoldPurchase>(); while (r.Read()) result.Add(ReadPurchase(r)); return result;
    }
    public IReadOnlyList<Cn115GoldOrder> NativeGoldOrdersDueAfter(long now, int limit, long afterOrder)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT g.order_id,g.seller_account,g.seller_character,g.gold,g.price,g.created_at,g.expires_at,g.status FROM gold_consignment g JOIN gold_sell_journal s ON s.order_id=g.order_id WHERE s.stage=1 AND s.operation_key GLOB 'n183g:*' AND g.status=0 AND g.expires_at<=$now AND g.order_id>$after ORDER BY g.order_id LIMIT $limit";
        q.Parameters.AddWithValue("$now", now); q.Parameters.AddWithValue("$after", afterOrder);
        q.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var r = q.ExecuteReader(); var result = new List<Cn115GoldOrder>(); while (r.Read()) result.Add(ReadGoldOrder(r)); return result;
    }

}
