using System;
using System.IO;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Authored profession thresholds with an explicit committed-service experience award.</summary>
public static class Cn115ExpertServiceProgression
{
    public sealed record Change(byte LevelBefore, byte LevelAfter, uint ExperienceBefore,
        uint ExperienceAfter, uint Award);

    public const string Schema = """
        CREATE TABLE IF NOT EXISTS cn115_expert_service_progress(
          buyer_character INTEGER NOT NULL,operation_key TEXT NOT NULL,
          provider_account INTEGER NOT NULL,provider_character INTEGER NOT NULL,
          source_opcode INTEGER NOT NULL CHECK(source_opcode=593),job INTEGER NOT NULL CHECK(job=1),
          level_before INTEGER NOT NULL,level_after INTEGER NOT NULL,
          experience_before INTEGER NOT NULL,experience_after INTEGER NOT NULL,award INTEGER NOT NULL,
          created_at INTEGER NOT NULL,PRIMARY KEY(buyer_character,operation_key));
        """;

    public static Change Quote(PvfExpertUpgradeRules rules, byte level, long experience, byte characterLevel)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (level == 0 || experience < 0 || experience > uint.MaxValue || characterLevel == 0)
            throw new InvalidDataException("Invalid provider profession progress");
        // [SERVER_POLICY] One experience point per committed C593 service, saturated at u32.
        // The current EXJ threshold/character ceiling tables determine new levels.
        // Already unlocked levels are preserved. Machine level is independent.
        uint before = checked((uint)experience);
        uint after = before == uint.MaxValue ? before : before + 1;
        int allowed = rules.AllowedLevel(ExpertJobCn115.Enchant, after, characterLevel);
        if (allowed < 1 || allowed > byte.MaxValue)
            throw new InvalidDataException("Missing provider profession threshold");
        byte next = checked((byte)Math.Max(level, allowed));
        return new(level, next, before, after, after - before);
    }

    public static bool Commit(SqliteConnection database, SqliteTransaction transaction,
        PvfExpertUpgradeRules rules, long providerAccount, long providerCharacter,
        long buyerCharacter, string operationKey, long now)
    {
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT e.level,e.experience,c.level FROM character_expert_job e
            JOIN character c ON c.character_id=e.character_id
            WHERE c.account_id=$a AND e.character_id=$p AND e.job=1
            """;
        command.Parameters.AddWithValue("$a", providerAccount);
        command.Parameters.AddWithValue("$p", providerCharacter);
        Change change;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return false;
            change = Quote(rules, checked((byte)reader.GetInt64(0)), reader.GetInt64(1),
                checked((byte)reader.GetInt64(2)));
        }
        command.Parameters.AddWithValue("$lb", change.LevelBefore);
        command.Parameters.AddWithValue("$la", change.LevelAfter);
        command.Parameters.AddWithValue("$eb", (long)change.ExperienceBefore);
        command.Parameters.AddWithValue("$ea", (long)change.ExperienceAfter);
        command.Parameters.AddWithValue("$award", (long)change.Award);
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = """
            UPDATE character_expert_job SET level=$la,experience=$ea,updated_at=$now
            WHERE character_id=$p AND job=1 AND level=$lb AND experience=$eb
            """;
        if (command.ExecuteNonQuery() != 1) return false;
        command.Parameters.AddWithValue("$buyer", buyerCharacter);
        command.Parameters.AddWithValue("$key", operationKey);
        command.CommandText = """
            INSERT INTO cn115_expert_service_progress(buyer_character,operation_key,provider_account,
              provider_character,source_opcode,job,level_before,level_after,experience_before,
              experience_after,award,created_at)
            VALUES($buyer,$key,$a,$p,593,1,$lb,$la,$eb,$ea,$award,$now)
            """;
        return command.ExecuteNonQuery() == 1;
    }
}
