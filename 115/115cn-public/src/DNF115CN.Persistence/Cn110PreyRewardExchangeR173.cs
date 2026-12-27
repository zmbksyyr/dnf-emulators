#nullable enable
using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record CashPurchaseWireReceiptR173(byte[] Request, byte[] Response);

public sealed partial class SqliteCashShopStore
{
    public byte[]? FindPreyRewardExchangeR173(
        long account, long character, string operation, ReadOnlySpan<byte> request)
    {
        if (string.IsNullOrWhiteSpace(operation) || operation.Length > 128 || request.Length is < 1 or > 65536)
            throw new ArgumentException("Invalid Prey reward exchange receipt identity");
        byte[] hash = SHA256.HashData(request);
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT u.request_hash,u.response
            FROM character_item_use u
            JOIN character c USING(character_id)
            WHERE c.account_id=$account AND c.character_id=$character AND u.operation_key=$operation
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$operation", operation);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        if (!CryptographicOperations.FixedTimeEquals((byte[])reader[0], hash))
            throw new InvalidOperationException("Prey reward exchange operation belongs to another request");
        return (byte[])((byte[])reader[1]).Clone();
    }

    private static void SavePreyRewardExchangeR173(
        SqliteConnection db, SqliteTransaction tx, long character, string operation,
        CashPurchaseWireReceiptR173? receipt)
    {
        if (receipt is null) return;
        if (receipt.Request.Length is < 1 or > 65536 || receipt.Response.Length is < 1 or > 65536)
            throw new ArgumentException("Invalid Prey reward exchange wire receipt");
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO character_item_use(character_id,operation_key,request_hash,response)
            VALUES($character,$operation,$hash,$response)
            """;
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$operation", operation);
        command.Parameters.AddWithValue("$hash", SHA256.HashData(receipt.Request));
        command.Parameters.AddWithValue("$response", receipt.Response);
        command.ExecuteNonQuery();
    }
}
