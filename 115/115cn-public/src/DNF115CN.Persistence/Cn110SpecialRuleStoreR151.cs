#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteSpecialDungeonStore
{
    private const string Cn110RulePrefixR151 = "cn110-rule:";

    public long? CreateSpecialRuleR151(
        SpecialDungeonOwner owner,
        SpecialDungeonCheckpoint checkpoint)
    {
        ValidateSpecialRuleR151(checkpoint, create: true);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand eligible = db.CreateCommand())
        {
            eligible.Transaction = tx;
            eligible.CommandText = """
                SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
                     - EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)
                     - EXISTS(SELECT 1 FROM character_adventure_state WHERE character_id=$character AND closed=0)
                """;
            eligible.Parameters.AddWithValue("$character", owner.Character);
            eligible.Parameters.AddWithValue("$account", owner.Account);
            if (Convert.ToInt32(eligible.ExecuteScalar()) != 1) return null;
        }
        using (SqliteCommand insert = db.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO special_dungeon_run(run_id,content,rules_hash,revision,payload,closed)
                VALUES($run,$content,$hash,0,$payload,0);
                INSERT INTO special_dungeon_member(run_id,character_id,account_id,active)
                VALUES($run,$character,$account,1);
                """;
            insert.Parameters.AddWithValue("$run", checkpoint.RunId);
            insert.Parameters.AddWithValue("$content", checkpoint.Content);
            insert.Parameters.AddWithValue("$hash", checkpoint.RulesHash);
            insert.Parameters.AddWithValue("$payload", checkpoint.Payload);
            insert.Parameters.AddWithValue("$character", owner.Character);
            insert.Parameters.AddWithValue("$account", owner.Account);
            try { insert.ExecuteNonQuery(); }
            catch (SqliteException) { return null; }
        }
        tx.Commit();
        return 0;
    }

    public long? UpdateSpecialRuleR151(
        SpecialDungeonOwner owner,
        SpecialDungeonCheckpoint checkpoint)
    {
        ValidateSpecialRuleR151(checkpoint, create: false);
        using SqliteConnection db = factory.Open();
        using SqliteCommand update = db.CreateCommand();
        update.CommandText = """
            UPDATE special_dungeon_run SET revision=revision+1,payload=$payload
            WHERE run_id=$run AND content=$content AND rules_hash=$hash
              AND revision=$revision AND closed=0
              AND EXISTS(SELECT 1 FROM special_dungeon_member m
                WHERE m.run_id=$run AND m.character_id=$character
                  AND m.account_id=$account AND m.active=1)
            RETURNING revision
            """;
        update.Parameters.AddWithValue("$payload", checkpoint.Payload);
        update.Parameters.AddWithValue("$run", checkpoint.RunId);
        update.Parameters.AddWithValue("$content", checkpoint.Content);
        update.Parameters.AddWithValue("$hash", checkpoint.RulesHash);
        update.Parameters.AddWithValue("$revision", checkpoint.ExpectedRevision);
        update.Parameters.AddWithValue("$character", owner.Character);
        update.Parameters.AddWithValue("$account", owner.Account);
        object? result = update.ExecuteScalar();
        return result == null || result is DBNull ? null : Convert.ToInt64(result);
    }

    public bool CloseSpecialRuleR151(
        SpecialDungeonOwner owner,
        SpecialDungeonCheckpoint checkpoint)
    {
        ValidateSpecialRuleR151(checkpoint with { Closed = false }, create: false);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand close = db.CreateCommand();
        close.Transaction = tx;
        close.CommandText = """
            UPDATE special_dungeon_run SET revision=revision+1,payload=$payload,closed=1
            WHERE run_id=$run AND content=$content AND rules_hash=$hash
              AND revision=$revision AND closed=0
              AND EXISTS(SELECT 1 FROM special_dungeon_member m
                WHERE m.run_id=$run AND m.character_id=$character
                  AND m.account_id=$account AND m.active=1)
            """;
        close.Parameters.AddWithValue("$payload", checkpoint.Payload);
        close.Parameters.AddWithValue("$run", checkpoint.RunId);
        close.Parameters.AddWithValue("$content", checkpoint.Content);
        close.Parameters.AddWithValue("$hash", checkpoint.RulesHash);
        close.Parameters.AddWithValue("$revision", checkpoint.ExpectedRevision);
        close.Parameters.AddWithValue("$character", owner.Character);
        close.Parameters.AddWithValue("$account", owner.Account);
        if (close.ExecuteNonQuery() != 1) return false;
        using SqliteCommand release = db.CreateCommand();
        release.Transaction = tx;
        release.CommandText = """
            UPDATE special_dungeon_member SET active=0
            WHERE run_id=$run AND character_id=$character AND account_id=$account AND active=1
            """;
        release.Parameters.AddWithValue("$run", checkpoint.RunId);
        release.Parameters.AddWithValue("$character", owner.Character);
        release.Parameters.AddWithValue("$account", owner.Account);
        if (release.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public bool RejectSpecialRuleR151(SpecialDungeonOwner owner, string runId)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using SqliteCommand close = db.CreateCommand();
        close.Transaction = tx;
        close.CommandText = """
            UPDATE special_dungeon_run SET revision=revision+1,closed=1
            WHERE run_id=$run AND closed=0 AND content LIKE 'cn110-rule:%'
              AND EXISTS(SELECT 1 FROM special_dungeon_member m
                WHERE m.run_id=$run AND m.character_id=$character
                  AND m.account_id=$account AND m.active=1)
            """;
        close.Parameters.AddWithValue("$run", runId);
        close.Parameters.AddWithValue("$character", owner.Character);
        close.Parameters.AddWithValue("$account", owner.Account);
        if (close.ExecuteNonQuery() != 1) return false;
        using SqliteCommand release = db.CreateCommand();
        release.Transaction = tx;
        release.CommandText = """
            UPDATE special_dungeon_member SET active=0
            WHERE run_id=$run AND character_id=$character AND account_id=$account AND active=1
            """;
        release.Parameters.AddWithValue("$run", runId);
        release.Parameters.AddWithValue("$character", owner.Character);
        release.Parameters.AddWithValue("$account", owner.Account);
        if (release.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    private static void ValidateSpecialRuleR151(SpecialDungeonCheckpoint checkpoint, bool create)
    {
        if (!Guid.TryParseExact(checkpoint.RunId, "N", out Guid id) || id == Guid.Empty ||
            !checkpoint.Content.StartsWith(Cn110RulePrefixR151, StringComparison.Ordinal) ||
            checkpoint.Content.Length > 80 || checkpoint.RulesHash.Length != 64 ||
            checkpoint.Payload.Length is < 1 or > 2_097_152 || checkpoint.Closed ||
            checkpoint.ExpectedRevision != (create ? -1 : Math.Max(0, checkpoint.ExpectedRevision)))
        {
            throw new ArgumentException("Invalid CN110 special-rule checkpoint");
        }
    }
}
