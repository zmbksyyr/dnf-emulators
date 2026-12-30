#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;

/// <summary>Character-owned C1394 boolean. Its user-facing option name remains unproven.</summary>
public sealed class SqliteRawOption1394Store(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS character_raw_option_1394(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
 enabled INTEGER NOT NULL CHECK(enabled IN(0,1)),
 updated_ms INTEGER NOT NULL);
""";
    public bool Save(long account, long character, bool enabled, long nowMs)
        => Save(account, character, enabled, nowMs, null);

    public bool Save(long account, long character, bool enabled, long nowMs, Action? ensureCurrentSelection)
    {
        if (account <= 0 || character <= 0) throw new InvalidDataException("C1394 owner required");
        using var db = factory.Open(); using var tx = db.BeginTransaction();
        ensureCurrentSelection?.Invoke();
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) throw new InvalidDataException("C1394 selected owner mismatch");
        cmd.CommandText = "INSERT INTO character_raw_option_1394(account_id,character_id,enabled,updated_ms) VALUES($a,$c,$v,$t) ON CONFLICT(character_id) DO UPDATE SET account_id=excluded.account_id,enabled=excluded.enabled,updated_ms=excluded.updated_ms WHERE character_raw_option_1394.enabled<>excluded.enabled";
        cmd.Parameters.AddWithValue("$v", enabled ? 1 : 0); cmd.Parameters.AddWithValue("$t", nowMs);
        bool changed = cmd.ExecuteNonQuery() == 1;
        ensureCurrentSelection?.Invoke();
        tx.Commit();
        return changed;
    }
    public bool? Read(long account, long character)
    {
        using var db = factory.Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT o.enabled FROM character_raw_option_1394 o JOIN character c USING(character_id) WHERE o.account_id=$a AND c.account_id=$a AND c.character_id=$c";
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        object? value = cmd.ExecuteScalar(); return value is null ? null : Convert.ToInt32(value) == 1;
    }
}
