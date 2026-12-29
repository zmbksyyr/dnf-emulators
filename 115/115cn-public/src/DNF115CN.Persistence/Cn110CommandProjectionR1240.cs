#nullable enable
using System;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110CommandProjectionStateR1240(bool Accepted, int Stage);

public static class Cn110CommandProjectionR1240
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn110_command_projection_r1240(
            operation_key TEXT PRIMARY KEY,
            family TEXT NOT NULL,
            account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
            stage INTEGER NOT NULL DEFAULT 0 CHECK(stage BETWEEN 0 AND 8),
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS cn110_command_projection_owner_r1240
            ON cn110_command_projection_r1240(account_id,character_id,family,updated_at DESC);
        """;

    public static void EnsureTables(SqliteConnection db)
    {
        using SqliteCommand q = db.CreateCommand();
        q.CommandText = Schema;
        q.ExecuteNonQuery();
    }

    public static Cn110CommandProjectionStateR1240 Prepare(SqliteConnectionFactory factory,
        string operationKey, string family, long account, long character, ReadOnlySpan<byte> request, long now)
    {
        if (string.IsNullOrWhiteSpace(operationKey) || string.IsNullOrWhiteSpace(family) || request.Length == 0)
            return new(false, 0);
        byte[] fingerprint = SHA256.HashData(request);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$family", family);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$fingerprint", fingerprint);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            SELECT family,account_id,character_id,fingerprint,stage
            FROM cn110_command_projection_r1240 WHERE operation_key=$key
            """;
        using (SqliteDataReader row = q.ExecuteReader())
        {
            if (row.Read())
            {
                bool exact = string.Equals(row.GetString(0), family, StringComparison.Ordinal) &&
                    row.GetInt64(1) == account && row.GetInt64(2) == character &&
                    CryptographicOperations.FixedTimeEquals((byte[])row[3], fingerprint);
                int stage = row.GetInt32(4);
                row.Close();
                tx.Commit();
                return new(exact, exact ? stage : 0);
            }
        }
        q.CommandText = """
            INSERT INTO cn110_command_projection_r1240(
                operation_key,family,account_id,character_id,fingerprint,stage,created_at,updated_at)
            VALUES($key,$family,$a,$c,$fingerprint,0,$now,$now)
            """;
        q.ExecuteNonQuery();
        tx.Commit();
        return new(true, 0);
    }

    public static int Advance(SqliteConnectionFactory factory, string operationKey,
        long account, long character, int stage, long now)
    {
        if (stage is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(stage));
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand q = db.CreateCommand();
        q.Transaction = tx;
        q.Parameters.AddWithValue("$key", operationKey);
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$stage", stage);
        q.Parameters.AddWithValue("$now", now);
        q.CommandText = """
            UPDATE cn110_command_projection_r1240 SET stage=max(stage,$stage),updated_at=$now
            WHERE operation_key=$key AND account_id=$a AND character_id=$c
            """;
        q.ExecuteNonQuery();
        q.CommandText = "SELECT stage FROM cn110_command_projection_r1240 WHERE operation_key=$key AND account_id=$a AND character_id=$c";
        int current = Convert.ToInt32(q.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
        tx.Commit();
        return current;
    }
}

public sealed partial class Cn110MailReplayStoreR126
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1240(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "mail-command", account, character, request, now);
    public int AdvanceProjectionR1240(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110MarketBagListingR127
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1240(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "market-bag", account, character, request, now);
    public int AdvanceProjectionR1240(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110MaterialMarketR30
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1240(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "material-market", account, character, request, now);
    public int AdvanceProjectionR1240(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110GuildWarehouseR152
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1240(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "guild-warehouse", account, character, request, now);
    public int AdvanceProjectionR1240(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

