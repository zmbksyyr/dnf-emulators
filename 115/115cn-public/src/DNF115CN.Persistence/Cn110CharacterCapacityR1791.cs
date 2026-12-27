using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record CharacterCapacityGrant(ushort Expected, ushort Target, ushort Baseline);

/// <summary>
/// Account-scoped character-slot expansion recovered from the CN 1.1.0 save schema.
/// The configured roster capacity remains the baseline; this store supplies the
/// persisted additional slots without changing accounts which have no expansion.
/// </summary>
public sealed class Cn110CharacterCapacityR1791(SqliteConnectionFactory factory)
{
    public const int MaximumEffectiveCapacity = 1024;

    public void EnsureSchema()
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS account_character_capacity(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                additional INTEGER NOT NULL CHECK(additional BETWEEN 0 AND 1024));
            CREATE TABLE IF NOT EXISTS account_character_capacity_notice(
                account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                additional INTEGER NOT NULL CHECK(additional BETWEEN 0 AND 1024));
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Repairs imported saves where character rows survived but the account-scoped
    /// capacity row did not. This only raises capacity to cover the highest owned
    /// slot; it never shrinks an explicit expansion and never fabricates empty slots
    /// beyond what the existing roster proves.
    /// </summary>
    public int ReconcileExistingRosters(int baseline)
    {
        if (baseline is < 1 or > MaximumEffectiveCapacity)
            throw new ArgumentOutOfRangeException(nameof(baseline));
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            WITH required(account_id,additional) AS (
                SELECT account_id,MIN($limit,MAX(slot)+1-$baseline)
                FROM character
                GROUP BY account_id
                HAVING MAX(slot)+1>$baseline)
            INSERT INTO account_character_capacity(account_id,additional)
            SELECT account_id,additional FROM required WHERE additional>0
            ON CONFLICT(account_id) DO UPDATE SET
                additional=MAX(account_character_capacity.additional,excluded.additional);
            """;
        command.Parameters.AddWithValue("$baseline", baseline);
        command.Parameters.AddWithValue("$limit", MaximumEffectiveCapacity - baseline);
        return command.ExecuteNonQuery();
    }

    public int Additional(long account)
    {
        if (account <= 0) throw new ArgumentOutOfRangeException(nameof(account));
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT additional FROM account_character_capacity WHERE account_id=$account;";
        command.Parameters.AddWithValue("$account", account);
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? 0 : Math.Clamp(Convert.ToInt32(value), 0, MaximumEffectiveCapacity);
    }

    public int Effective(long account, int baseline)
    {
        if (baseline is < 1 or > MaximumEffectiveCapacity)
            throw new ArgumentOutOfRangeException(nameof(baseline));
        return Math.Min(MaximumEffectiveCapacity, checked(baseline + Additional(account)));
    }

    public int AcknowledgedAdditional(long account)
    {
        if (account <= 0) throw new ArgumentOutOfRangeException(nameof(account));
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = "SELECT additional FROM account_character_capacity_notice WHERE account_id=$account;";
        command.Parameters.AddWithValue("$account", account);
        object? value = command.ExecuteScalar();
        return value is null or DBNull ? 0 : Math.Clamp(Convert.ToInt32(value), 0, MaximumEffectiveCapacity);
    }

    public bool HasPendingNotice(long account) => Additional(account) > AcknowledgedAdditional(account);

    // Kept atomic for a later, evidence-backed slot-ticket handler. It is also useful
    // for save conversion without inventing a client request opcode in this batch.
    public int SetAdditional(long account, int additional)
    {
        if (account <= 0) throw new ArgumentOutOfRangeException(nameof(account));
        if (additional is < 0 or > MaximumEffectiveCapacity)
            throw new ArgumentOutOfRangeException(nameof(additional));
        using SqliteConnection db = factory.Open();
        using SqliteTransaction transaction = db.BeginTransaction();
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO account_character_capacity(account_id,additional) VALUES($account,$additional)
            ON CONFLICT(account_id) DO UPDATE SET additional=excluded.additional;
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$additional", additional);
        command.ExecuteNonQuery();
        transaction.Commit();
        return additional;
    }

    public void AcknowledgeNotice(long account, int additional)
    {
        if (account <= 0) throw new ArgumentOutOfRangeException(nameof(account));
        if (additional is < 0 or > MaximumEffectiveCapacity)
            throw new ArgumentOutOfRangeException(nameof(additional));
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO account_character_capacity_notice(account_id,additional) VALUES($account,$additional)
            ON CONFLICT(account_id) DO UPDATE SET additional=excluded.additional;
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$additional", additional);
        command.ExecuteNonQuery();
    }

    // Used from SqliteInventoryStore's existing item-use transaction. The
    // compare-and-swap prevents two concurrent ticket requests from both
    // consuming an item while applying only one capacity increment.
    internal static bool Apply(SqliteConnection db, SqliteTransaction transaction, long account,
        CharacterCapacityGrant grant)
    {
        if (account <= 0 || grant.Target <= grant.Expected ||
            grant.Baseline < 1 || grant.Baseline > MaximumEffectiveCapacity ||
            grant.Baseline + grant.Target > MaximumEffectiveCapacity)
            throw new ArgumentException("Invalid character capacity grant");
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO account_character_capacity(account_id,additional)
            SELECT $account,$target
            WHERE COALESCE((SELECT additional FROM account_character_capacity WHERE account_id=$account),0)=$expected
            ON CONFLICT(account_id) DO UPDATE SET additional=excluded.additional
            WHERE account_character_capacity.additional=$expected;
            """;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$expected", grant.Expected);
        command.Parameters.AddWithValue("$target", grant.Target);
        return command.ExecuteNonQuery() == 1;
    }
}
