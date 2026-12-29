#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record RepresentativeCharacterRecord(long AccountId, long CharacterId, byte Preset);

public sealed class Cn115RepresentativeCharacterStore(SqliteConnectionFactory factory)
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS account_representative_character(
            account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            preset INTEGER NOT NULL CHECK(preset BETWEEN 0 AND 255));
        """;

    public void EnsureSchema()
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = SchemaSql;
        command.ExecuteNonQuery();
    }

    public RepresentativeCharacterRecord? Read(long accountId)
    {
        if (accountId <= 0)
        {
            return null;
        }
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT r.account_id, r.character_id, r.preset
            FROM account_representative_character r
            JOIN character c ON c.character_id = r.character_id AND c.account_id = r.account_id
            WHERE r.account_id = $a
            """;
        command.Parameters.AddWithValue("$a", accountId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new RepresentativeCharacterRecord(
            reader.GetInt64(0),
            reader.GetInt64(1),
            checked((byte)reader.GetInt32(2)));
    }

    public bool Save(long accountId, long characterId, byte preset)
    {
        if (accountId <= 0 || characterId <= 0)
        {
            return false;
        }
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT 1 FROM character WHERE account_id = $a AND character_id = $c";
        check.Parameters.AddWithValue("$a", accountId);
        check.Parameters.AddWithValue("$c", characterId);
        if (check.ExecuteScalar() == null)
        {
            return false;
        }
        using var upsert = db.CreateCommand();
        upsert.Transaction = tx;
        upsert.CommandText = """
            INSERT INTO account_representative_character(account_id, character_id, preset)
            VALUES($a, $c, $p)
            ON CONFLICT(account_id) DO UPDATE SET
                character_id = excluded.character_id,
                preset = excluded.preset
            """;
        upsert.Parameters.AddWithValue("$a", accountId);
        upsert.Parameters.AddWithValue("$c", characterId);
        upsert.Parameters.AddWithValue("$p", (int)preset);
        upsert.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public (long AccountId, long CharacterId)? FindCharacterByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        string trimmed = name.Trim();
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT c.account_id, c.character_id
            FROM character c
            JOIN account a ON a.account_id = c.account_id
            WHERE a.disabled = 0 AND c.name = $n COLLATE NOCASE
            ORDER BY c.character_id
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$n", trimmed);
        using var reader = command.ExecuteReader();
        if (reader.Read())
        {
            return (reader.GetInt64(0), reader.GetInt64(1));
        }
        return null;
    }
}
