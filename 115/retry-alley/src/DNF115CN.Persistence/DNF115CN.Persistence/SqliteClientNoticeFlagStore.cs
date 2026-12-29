#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Current C469 client notice set, distinct from C143 tutorial rewards.</summary>
public sealed class SqliteClientNoticeFlagStore(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS client_notice_flag(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 flag_index INTEGER NOT NULL CHECK(flag_index BETWEEN 0 AND 127),
 PRIMARY KEY(character_id,flag_index));
""";

    public bool Add(long account, long character, uint flag)
    {
        if (account <= 0 || character <= 0 || flag > 127)
            throw new InvalidDataException("C469 invalid owner or flag outside current client 0..127 range");
        using var c = factory.Open();
        using var t = c.BeginTransaction();
        using var cmd = c.CreateCommand(); cmd.Transaction = t;
        cmd.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1)
            throw new InvalidDataException("C469 selected owner mismatch");
        cmd.Parameters.AddWithValue("$f", (long)flag);
        // [SERVER_POLICY] All three native writers upload only a u32 set member;
        // no removal verb exists on the wire. Persist monotone membership,
        // idempotently, without granting tutorial rewards or changing C143 flags.
        cmd.CommandText = "INSERT OR IGNORE INTO client_notice_flag(account_id,character_id,flag_index) VALUES($a,$c,$f)";
        bool changed = cmd.ExecuteNonQuery() == 1; t.Commit(); return changed;
    }

    public IReadOnlyList<byte> Read(long account, long character)
    {
        using var c = factory.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT f.flag_index FROM client_notice_flag f JOIN character c USING(character_id) WHERE f.account_id=$a AND c.account_id=$a AND c.character_id=$c ORDER BY f.flag_index";
        cmd.Parameters.AddWithValue("$a", account); cmd.Parameters.AddWithValue("$c", character);
        using var reader = cmd.ExecuteReader(); var rows = new List<byte>();
        while (reader.Read()) rows.Add(checked((byte)reader.GetInt32(0)));
        return rows;
    }
}
