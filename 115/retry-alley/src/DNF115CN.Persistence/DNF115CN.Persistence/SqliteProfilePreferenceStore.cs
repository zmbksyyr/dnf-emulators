#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record ProfilePreferenceSnapshot(long? HonorCharacterId, long? RepresentativeCharacterId, int? RepresentativePresetIndex);

/// <summary>Account preferences link only to a current character on the same account.</summary>
public sealed class SqliteProfilePreferenceStore(SqliteConnectionFactory factory)
{
    private static void Ensure(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS account_profile_preference(
                account_id INTEGER NOT NULL,
                kind TEXT NOT NULL CHECK(kind IN ('honor','representative')),
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                preset_index INTEGER CHECK(preset_index IS NULL OR (kind='representative' AND preset_index BETWEEN 0 AND 9)),
                PRIMARY KEY(account_id,kind)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public ProfilePreferenceSnapshot Read(long account)
    {
        using var db = factory.Open();
        using var check = db.CreateCommand();
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='account_profile_preference'";
        if (check.ExecuteScalar() is null) return new(null, null, null);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT p.kind, p.character_id, p.preset_index FROM account_profile_preference p
            JOIN character c ON c.character_id=p.character_id AND c.account_id=p.account_id
            WHERE p.account_id=$account
            """;
        cmd.Parameters.AddWithValue("$account", account);
        long? honor = null, representative = null; int? preset = null;
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            if (rows.GetString(0) == "honor") honor = rows.GetInt64(1);
            else { representative = rows.GetInt64(1); preset = rows.IsDBNull(2) ? null : rows.GetInt32(2); }
        }
        return new(honor, representative, preset);
    }

    public bool Save(long account, long character, bool honor, int? preset)
    {
        if (account <= 0 || character <= 0 || (honor && preset.HasValue) || preset is < 0 or > 9)
            throw new InvalidDataException("Invalid profile choice");
        using var db = factory.Open(); using var tx = db.BeginTransaction();
        using var verify = db.CreateCommand(); verify.Transaction = tx;
        verify.CommandText = "SELECT 1 FROM character WHERE account_id=$account AND character_id=$id AND tutorial_completed=1";
        verify.Parameters.AddWithValue("$account", account); verify.Parameters.AddWithValue("$id", character);
        if (verify.ExecuteScalar() is null) throw new InvalidDataException("Profile owner is unavailable");
        if (preset.HasValue)
        {
            verify.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_avatar_preset'";
            if (verify.ExecuteScalar() is null) throw new InvalidDataException("No saved appearance");
            verify.CommandText = """
                SELECT 1 FROM character_avatar_preset p
                LEFT JOIN character_item i ON i.character_id=p.character_id AND i.instance_id=p.instance_id
                    AND (i.space=1 OR (i.space=3 AND i.slot=p.part))
                WHERE p.character_id=$id AND p.preset_index=$preset
                GROUP BY p.character_id, p.preset_index HAVING count(*) BETWEEN 1 AND 12
                    AND count(DISTINCT i.instance_id)=count(*) AND min(p.part)>=0 AND max(p.part)<12
                """;
            verify.Parameters.AddWithValue("$preset", preset.Value);
            if (verify.ExecuteScalar() is null) throw new InvalidDataException("Appearance missing or no longer owned");
        }
        Ensure(db, tx);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO account_profile_preference(account_id,kind,character_id,preset_index)
            VALUES($account,$kind,$id,$preset)
            ON CONFLICT(account_id,kind) DO UPDATE SET character_id=excluded.character_id,preset_index=excluded.preset_index
            WHERE character_id<>excluded.character_id OR preset_index IS NOT excluded.preset_index
            """;
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$id", character);
        cmd.Parameters.AddWithValue("$kind", honor ? "honor" : "representative");
        cmd.Parameters.AddWithValue("$preset", (object?)preset ?? DBNull.Value);
        bool changed = cmd.ExecuteNonQuery() == 1;
        tx.Commit(); return changed;
    }
}
