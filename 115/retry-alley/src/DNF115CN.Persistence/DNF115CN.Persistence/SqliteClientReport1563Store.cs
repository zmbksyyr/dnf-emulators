#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Bounded authenticated character-local advisory native key/value state.</summary>
public sealed class SqliteClientReport1563Store(SqliteConnectionFactory factory)
{
    public const uint MaximumKeys = 64;
    public readonly record struct Entry(uint Key, uint Value);
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_report_1563(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 metric_key INTEGER NOT NULL CHECK(metric_key BETWEEN 0 AND 4294967295),
 metric_value INTEGER NOT NULL CHECK(metric_value BETWEEN 1 AND 4294967295),
 min_value INTEGER NOT NULL CHECK(min_value BETWEEN 1 AND 4294967295),
 max_value INTEGER NOT NULL CHECK(max_value BETWEEN 1 AND 4294967295),
 samples INTEGER NOT NULL CHECK(samples BETWEEN 1 AND 2147483647),
 first_seen INTEGER NOT NULL, last_seen INTEGER NOT NULL,
 PRIMARY KEY(character_id,metric_key));
""";

    public int Record(long account, long character, IReadOnlyList<Entry> entries, long now)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (account <= 0 || character <= 0 || now < 0 || entries.Count is < 1 or > (int)MaximumKeys)
            throw new InvalidDataException("Invalid C1563 report owner/count/time");
        var keys = new HashSet<uint>();
        foreach (var entry in entries)
            if (!keys.Add(entry.Key) || entry.Value == 0)
                throw new InvalidDataException("Invalid C1563 duplicate/zero entry");

        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$c AND account_id=$a";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
            throw new InvalidDataException("C1563 owner mismatch");
        command.CommandText = "SELECT metric_key,account_id FROM client_report_1563 WHERE character_id=$c";
        var allKeys = new HashSet<uint>(keys);
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetInt64(1) != account) throw new InvalidDataException("C1563 stored owner mismatch");
                allKeys.Add(checked((uint)reader.GetInt64(0)));
            }
        }
        if (allKeys.Count > MaximumKeys) throw new InvalidDataException("C1563 durable key bound exceeded");
        command.Parameters.AddWithValue("$n", now);
        var keyParameter = command.Parameters.Add("$k", SqliteType.Integer);
        var valueParameter = command.Parameters.Add("$v", SqliteType.Integer);
        // [SERVER_POLICY] Identical replay is a no-op. Changes update bounded
        // aggregates only; untrusted advisory metrics never grant rewards,
        // currency, permissions or gameplay authority.
        command.CommandText = """
INSERT INTO client_report_1563(account_id,character_id,metric_key,metric_value,min_value,max_value,samples,first_seen,last_seen)
VALUES($a,$c,$k,$v,$v,$v,1,$n,$n)
ON CONFLICT(character_id,metric_key) DO UPDATE SET
 metric_value=excluded.metric_value,
 min_value=MIN(client_report_1563.min_value,excluded.metric_value),
 max_value=MAX(client_report_1563.max_value,excluded.metric_value),
 samples=MIN(client_report_1563.samples+1,2147483647),
 last_seen=MAX(client_report_1563.last_seen,excluded.last_seen)
WHERE client_report_1563.account_id=excluded.account_id
 AND client_report_1563.metric_value<>excluded.metric_value;
""";
        int changed = 0;
        foreach (var entry in entries)
        {
            keyParameter.Value = (long)entry.Key;
            valueParameter.Value = (long)entry.Value;
            changed += command.ExecuteNonQuery();
        }
        transaction.Commit();
        return changed;
    }
}
