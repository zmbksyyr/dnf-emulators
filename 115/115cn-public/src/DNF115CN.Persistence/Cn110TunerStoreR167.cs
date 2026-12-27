#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteAdventureStore
{
    public sealed record TunerCheckpointR167(SpecialDungeonOwner Owner, AdventureCheckpoint Checkpoint);
    public sealed record TunerSavedR167(long Account, long Character, SavedAdventure Saved);

    public bool CreateTunerR167(IReadOnlyList<TunerCheckpointR167> members)
    {
        if (members.Count is < 1 or > 4 ||
            members.Select(member => member.Owner).Distinct().Count() != members.Count ||
            members.Select(member => member.Checkpoint.RunId).Distinct().Count() != 1)
            throw new ArgumentException("Invalid R167 tuner roster");
        foreach (TunerCheckpointR167 member in members)
        {
            Validate(member.Checkpoint);
            if (member.Checkpoint.ExpectedRevision != -1 || member.Checkpoint.Closed)
                throw new ArgumentException("Invalid R167 tuner entry checkpoint");
        }

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        foreach (TunerCheckpointR167 member in members)
        {
            using SqliteCommand eligible = db.CreateCommand();
            eligible.Transaction = tx;
            eligible.CommandText = """
                SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)
                     - EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)
                """;
            eligible.Parameters.AddWithValue("$account", member.Owner.Account);
            eligible.Parameters.AddWithValue("$character", member.Owner.Character);
            if (Convert.ToInt32(eligible.ExecuteScalar()) != 1) return false;

            using SqliteCommand insert = db.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO character_adventure_state(character_id,run_id,revision,payload,closed)
                VALUES($character,$run,0,$payload,0)
                ON CONFLICT(character_id) DO UPDATE SET run_id=$run,revision=0,payload=$payload,closed=0
                WHERE character_adventure_state.closed=1 AND character_adventure_state.run_id<>$run
                """;
            insert.Parameters.AddWithValue("$character", member.Owner.Character);
            insert.Parameters.AddWithValue("$run", member.Checkpoint.RunId);
            insert.Parameters.AddWithValue("$payload", member.Checkpoint.Payload);
            if (insert.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    public IReadOnlyList<TunerSavedR167> FindTunerR167(string runId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand query = db.CreateCommand();
        query.CommandText = """
            SELECT c.account_id,s.character_id,s.revision,s.payload,s.closed
            FROM character_adventure_state s JOIN character c USING(character_id)
            WHERE s.run_id=$run ORDER BY s.character_id
            """;
        query.Parameters.AddWithValue("$run", runId);
        var result = new List<TunerSavedR167>();
        using SqliteDataReader reader = query.ExecuteReader();
        while (reader.Read())
            result.Add(new(reader.GetInt64(0), reader.GetInt64(1),
                new SavedAdventure(runId, reader.GetInt64(2), (byte[])reader[3], reader.GetBoolean(4))));
        return result;
    }

    public bool RejectTunerR167(string runId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand close = db.CreateCommand();
        close.CommandText = """
            UPDATE character_adventure_state SET revision=revision+1,closed=1
            WHERE run_id=$run AND closed=0
            """;
        close.Parameters.AddWithValue("$run", runId);
        return close.ExecuteNonQuery() > 0;
    }
}
