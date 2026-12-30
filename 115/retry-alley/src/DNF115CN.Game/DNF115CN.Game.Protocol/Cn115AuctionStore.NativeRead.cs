using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115AuctionSearchPage(int Total, IReadOnlyList<Cn115AuctionListing> Rows);

public sealed record Cn115NativePurchaseRecoveryRow(long ListingId, object CreatedAt, string OperationKey,
    Cn115AuctionPurchase? Purchase, string? DecodeError);

public sealed partial class Cn115AuctionStore
{
    /// <summary>Native buyout recovery cannot activate unrelated legacy purchase journals.</summary>
    public IReadOnlyList<Cn115AuctionPurchase> PendingNativePurchases(long now, int limit)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE status=0 AND lease_until<=$now AND substr(operation_key,1,9)='buy:n185:' ORDER BY created_at,listing_id LIMIT $limit";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        List<Cn115AuctionPurchase> rows = new();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadItemPurchase(reader));
        return rows;
    }

    /// <summary>Preserve each raw SQLite ordering key even when that journal cannot be decoded.</summary>
    public IReadOnlyList<Cn115NativePurchaseRecoveryRow> PendingNativePurchaseRecoveryPage(long now, int limit, object? created, long listingId)
    {
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE status=0 AND lease_until<=$now AND substr(operation_key,1,9)='buy:n185:' AND ($after=0 OR created_at>$created OR (created_at=$created AND listing_id>$after)) ORDER BY created_at,listing_id LIMIT $limit";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$created", created ?? DBNull.Value);
        command.Parameters.AddWithValue("$after", listingId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        List<Cn115NativePurchaseRecoveryRow> rows = new();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0); // INTEGER PRIMARY KEY, always the durable tie breaker.
            object order = reader.GetValue(10);
            string key = reader.GetString(1);
            try
            {
                if (order is not long) throw new InvalidDataException("Invalid journal created_at storage type");
                rows.Add(new(id, order, key, ReadItemPurchase(reader), null));
            }
            catch (Exception ex) when (ex is InvalidCastException or OverflowException or FormatException or InvalidDataException)
            { rows.Add(new(id, order, key, null, $"{ex.GetType().Name}: {ex.Message}")); }
        }
        return rows;
    }

    /// <summary>Native own view contains only this owner's active listings; u8 count is checked by its serializer.</summary>
    public IReadOnlyList<Cn115AuctionListing> OwnNative(long account, long character, long now)
    {
        if (account <= 0 || character <= 0) throw new ArgumentOutOfRangeException(nameof(account));
        using SqliteConnection connection = factory.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE seller_account=$a AND seller_character=$c AND status=0 AND expires_at>$now ORDER BY listing_id DESC LIMIT 256";
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$now", now);
        List<Cn115AuctionListing> rows = new();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read()) rows.Add(ReadListing(reader));
        return rows;
    }

    /// <summary>COUNT and page share one read snapshot; only real active, unexpired rows match.</summary>
    public Cn115AuctionSearchPage SearchNative(IReadOnlyCollection<uint> itemIds,
        long minimumPrice, long maximumPrice, int offset, long now)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count > 100 || itemIds.Any(id => id == 0 || id == uint.MaxValue)
            || minimumPrice < 0 || maximumPrice < minimumPrice || offset < 0)
            throw new ArgumentOutOfRangeException(nameof(itemIds), "Invalid native auction search");
        uint[] ids = itemIds.Distinct().OrderBy(id => id).ToArray();
        string filter = "status=0 AND expires_at>$now AND unit_price BETWEEN $min AND $max";
        if (ids.Length != 0) filter += " AND item_id IN (" + string.Join(",", ids.Select((_, i) => "$i" + i)) + ")";
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$min", minimumPrice);
        command.Parameters.AddWithValue("$max", maximumPrice);
        for (int i = 0; i < ids.Length; i++) command.Parameters.AddWithValue("$i" + i, (long)ids[i]);
        command.CommandText = "SELECT COUNT(*) FROM auction_listing WHERE " + filter;
        long total = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (total > int.MaxValue) throw new InvalidDataException("Auction total exceeds client i32");
        command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE {filter} ORDER BY unit_price,listing_id LIMIT 60 OFFSET $offset";
        command.Parameters.AddWithValue("$offset", offset);
        List<Cn115AuctionListing> rows = new();
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read()) rows.Add(ReadListing(reader));
        transaction.Commit();
        return new Cn115AuctionSearchPage((int)total, rows);
    }
}
