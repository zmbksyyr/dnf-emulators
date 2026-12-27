#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteAdventureStore
{
    public long? CreatePaidDungeonR159(long account, long character, AdventureCheckpoint checkpoint)
    {
        Validate(checkpoint);
        if (checkpoint.ExpectedRevision != -1 || checkpoint.Closed)
            throw new ArgumentException("Invalid R159 entry checkpoint");
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand eligible = db.CreateCommand();
        eligible.Transaction = tx;
        eligible.CommandText = """
            SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)
                 - EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)
            """;
        eligible.Parameters.AddWithValue("$account", account);
        eligible.Parameters.AddWithValue("$character", character);
        if (Convert.ToInt32(eligible.ExecuteScalar()) != 1) return null;
        using SqliteCommand insert = db.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO character_adventure_state(character_id,run_id,revision,payload,closed)
            VALUES($character,$run,0,$payload,0)
            ON CONFLICT(character_id) DO UPDATE SET run_id=$run,revision=0,payload=$payload,closed=0
            WHERE character_adventure_state.closed=1 AND character_adventure_state.run_id<>$run
            """;
        insert.Parameters.AddWithValue("$character", character);
        insert.Parameters.AddWithValue("$run", checkpoint.RunId);
        insert.Parameters.AddWithValue("$payload", checkpoint.Payload);
        if (insert.ExecuteNonQuery() != 1) return null;
        tx.Commit();
        return 0;
    }

    public bool RejectPaidDungeonR159(long account, long character, string runId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand close = db.CreateCommand();
        close.CommandText = """
            UPDATE character_adventure_state SET revision=revision+1,closed=1
            WHERE character_id=$character AND run_id=$run AND closed=0
              AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
            """;
        close.Parameters.AddWithValue("$account", account);
        close.Parameters.AddWithValue("$character", character);
        close.Parameters.AddWithValue("$run", runId);
        return close.ExecuteNonQuery() == 1;
    }
}
