using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115AuctionMarketPreview(int AveragePrice, int[] UnitPrices, int[] Quantities);

public sealed partial class Cn115AuctionStore
{
    /// <summary>
    /// Local market policy, not a claim about the official grouping algorithm:
    /// match the real owned item's full persistent attributes except bag slot
    /// and (only for stackables) stack count; preserve equipment quality.
    /// Group active, unexpired listings by unit price, take
    /// the six cheapest bands, and weight the mean by all matching quantities.
    /// No market rows returns an actual zero/empty market, never an NPC price.
    /// </summary>
    public Cn115AuctionMarketPreview PreviewNative(InventoryItemRecord source, long now, bool equipment = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.State.Length != 212) throw new InvalidDataException("Invalid auction source state");
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT unit_price,quantity FROM auction_listing
            WHERE status=0 AND expires_at>$now AND item_id=$item
              AND unit_price BETWEEN 1 AND 2147483647 AND quantity BETWEEN 1 AND 2147483647
              AND length(state)=212 AND substr(state,3,4)=$identity AND substr(state,11)=$attributes
              AND ($equipment=0 OR (quantity=1 AND substr(state,7,4)=$scalar))
              AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=$fusion AND avatar_suffix=$avatar
            ORDER BY unit_price,listing_id
            """;
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$item", (long)source.Item);
        command.Parameters.AddWithValue("$identity", source.State.AsSpan(2, 4).ToArray());
        command.Parameters.AddWithValue("$attributes", source.State.AsSpan(10).ToArray());
        command.Parameters.AddWithValue("$equipment", equipment ? 1 : 0);
        command.Parameters.AddWithValue("$scalar", source.State.AsSpan(6, 4).ToArray());
        command.Parameters.AddWithValue("$sockets", source.Sockets);
        command.Parameters.AddWithValue("$auxiliary", source.Auxiliary);
        command.Parameters.AddWithValue("$fusion", source.Fusion ?? Array.Empty<byte>());
        command.Parameters.AddWithValue("$avatar", (long)source.AvatarSuffix);
        SortedDictionary<int, decimal> bands = new();
        decimal quantitySum = 0, priceSum = 0;
        using (SqliteDataReader reader = command.ExecuteReader())
            while (reader.Read())
            {
                int price = checked((int)reader.GetInt64(0));
                int quantity = checked((int)reader.GetInt64(1));
                bands.TryGetValue(price, out decimal previous);
                bands[price] = checked(previous + quantity);
                quantitySum = checked(quantitySum + quantity);
                priceSum = checked(priceSum + (decimal)price * quantity);
            }
        transaction.Commit();
        int[] prices = new int[AuctionPrepareResponseCn115.PriceBandCount];
        int[] quantities = new int[prices.Length];
        int index = 0;
        foreach ((int price, decimal quantity) in bands)
        {
            if (index == prices.Length) break;
            if (quantity > int.MaxValue) throw new InvalidDataException("Auction price-band quantity exceeds client i32");
            prices[index] = price;
            quantities[index++] = (int)quantity;
        }
        int average = quantitySum == 0 ? 0
            : checked((int)decimal.Round(priceSum / quantitySum, 0, MidpointRounding.AwayFromZero));
        return new Cn115AuctionMarketPreview(average, prices, quantities);
    }
}
