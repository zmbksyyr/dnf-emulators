// Cash shop store (商城): cera (点券) balances and purchase records.
// S4 only, step 1: balance + atomic deduction + purchase history.
//
// Cera lives on the ACCOUNT (one balance per person, shared by all
// their characters -- the real client shows one cera number per
// account, and noti 53 is sent per session, not per character).
// The column is added by migration here, not in AccountStore: the
// accounts table is created by AccountStore.EnsureSchema, and CREATE
// TABLE IF NOT EXISTS does not add columns to an existing table, so
// this store checks PRAGMA table_info and ALTERs when the column is
// missing (same pattern as AccountStore's own exp migration).
// Fresh accounts start at 0 cera: cera is real-money currency, the
// server never grants it on its own. Tests fund an account with a
// direct sqlite3 UPDATE; a GM/admin grant is a later step.

using DnfServer.Game.Shop;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class CashShopStore
{
    private readonly string _connectionString;

    public CashShopStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
        EnsureSchema();
    }

    public void EnsureSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS cash_purchases (
                purchase_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id INTEGER NOT NULL REFERENCES accounts(account_id),
                character_id INTEGER NOT NULL REFERENCES characters(character_id),
                item_id INTEGER NOT NULL,
                count INTEGER NOT NULL DEFAULT 1,
                price_cera INTEGER NOT NULL DEFAULT 0,
                purchased_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            """;
        cmd.ExecuteNonQuery();
        // accounts.cera migration (see header): existing DBs created
        // before this store existed have no cera column.
        bool hasCera;
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA table_info(accounts);";
            hasCera = false;
            using var reader = pragma.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(1) == "cera")
                {
                    hasCera = true;
                    break;
                }
            }
        }
        if (!hasCera)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE accounts ADD COLUMN cera INTEGER NOT NULL DEFAULT 0;";
            alter.ExecuteNonQuery();
        }
    }

    public uint GetCera(int accountId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT cera FROM accounts WHERE account_id = @id;";
        cmd.Parameters.AddWithValue("@id", accountId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : (uint)(long)value;
    }

    // Add cera (admin / test funding only -- no packet calls this yet).
    public void AddCera(int accountId, uint amount)
    {
        if (amount == 0)
            return;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE accounts SET cera = cera + @amount WHERE account_id = @id;";
        cmd.Parameters.AddWithValue("@amount", (long)amount);
        cmd.Parameters.AddWithValue("@id", accountId);
        cmd.ExecuteNonQuery();
    }

    // Deduct cera atomically: one UPDATE that only succeeds when the
    // balance covers the amount. Returns false (no change) when the
    // balance is short -- the caller replies with the unchanged balance.
    public bool TryDeductCera(int accountId, uint amount)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE accounts SET cera = cera - @amount WHERE account_id = @id AND cera >= @amount;";
        cmd.Parameters.AddWithValue("@amount", (long)amount);
        cmd.Parameters.AddWithValue("@id", accountId);
        return cmd.ExecuteNonQuery() == 1;
    }

    public void RecordPurchase(int accountId, int characterId, uint itemId, uint count, uint priceCera)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO cash_purchases (account_id, character_id, item_id, count, price_cera) VALUES (@aid, @cid, @item, @n, @price);";
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        cmd.Parameters.AddWithValue("@n", (long)count);
        cmd.Parameters.AddWithValue("@price", (long)priceCera);
        cmd.ExecuteNonQuery();
    }

    // Total units of one item bought by one character (step 2 limit
    // checks). cash_purchases records one row per buy with its count.
    public int GetPurchasedCount(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(SUM(count), 0) FROM cash_purchases WHERE character_id = @cid AND item_id = @item;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : (int)(long)value;
    }

    // Purchase history for the account, newest last (noti 316 order).
    public IReadOnlyList<CashPurchase> ListPurchases(int accountId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT item_id, count, price_cera, purchased_at FROM cash_purchases WHERE account_id = @aid ORDER BY purchase_id;";
        cmd.Parameters.AddWithValue("@aid", accountId);
        var result = new List<CashPurchase>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new CashPurchase(
                (uint)reader.GetInt64(0),
                (uint)reader.GetInt64(1),
                (uint)reader.GetInt64(2),
                reader.GetString(3)));
        }
        return result;
    }
}
