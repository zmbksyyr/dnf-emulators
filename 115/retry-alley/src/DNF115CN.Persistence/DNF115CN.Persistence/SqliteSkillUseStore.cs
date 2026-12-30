#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Atomic selected-character skill-use admission and durable cooldown state.</summary>
public sealed class SqliteSkillUseStore(SqliteConnectionFactory factory)
{
    public sealed record Rule(int LearnedLevel, int CooldownMilliseconds);
    public sealed record Result(string Outcome, long Uses, long ReadyAt);

    public const string Schema = """
CREATE TABLE IF NOT EXISTS character_skill_use(
 account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
 character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 skill_id INTEGER NOT NULL CHECK(skill_id BETWEEN 1 AND 65535),
 learned_level INTEGER NOT NULL CHECK(learned_level BETWEEN 1 AND 255),
 cooldown_ms INTEGER NOT NULL CHECK(cooldown_ms BETWEEN 0 AND 2147483647),
 uses INTEGER NOT NULL CHECK(uses BETWEEN 1 AND 9223372036854775807),
 last_request BLOB NOT NULL CHECK(length(last_request)=11),
 first_used_at INTEGER NOT NULL CHECK(first_used_at>=0),
 last_used_at INTEGER NOT NULL CHECK(last_used_at>=first_used_at),
 ready_at INTEGER NOT NULL CHECK(ready_at>=last_used_at),
 PRIMARY KEY(character_id,skill_id));
""";

    public Result Use(long account, long character, ushort skill, byte[] request, long now,
        Func<CharacterRecord, SkillPageRecord[]?, Rule> resolve)
    {
        if (account <= 0 || character <= 0 || skill == 0 || request.Length != 11
            || BinaryPrimitives.ReadUInt16LittleEndian(request.AsSpan(1)) != skill || now < 0)
            throw new InvalidDataException("C38 invalid owner/request/time");
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$skill", skill);
        command.CommandText = $"SELECT {SqliteCharacterStore.Columns} FROM character WHERE account_id=$account AND character_id=$character";
        CharacterRecord owned;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("C38 selected owner mismatch");
            owned = SqliteCharacterStore.Read(reader);
        }
        command.CommandText = "SELECT state FROM character_skill_state WHERE character_id=$character";
        var state = command.ExecuteScalar() as string;
        SkillPageRecord[]? pages = state == null ? null : JsonSerializer.Deserialize<SkillPageRecord[]>(state)
            ?? throw new InvalidDataException("C38 invalid saved skill state");
        Rule rule = resolve(owned, pages);
        if (rule.LearnedLevel is < 1 or > 255 || rule.CooldownMilliseconds < 0)
            throw new InvalidDataException("C38 invalid authoritative skill rule");

        long uses = 0;
        command.CommandText = "SELECT uses,last_request,last_used_at,ready_at FROM character_skill_use WHERE character_id=$character AND skill_id=$skill";
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                uses = reader.GetInt64(0);
                long lastUsedAt = reader.GetInt64(2);
                long readyAt = reader.GetInt64(3);
                // [SERVER_POLICY] Identical requests within one second are retries.
                // The native 15-bit random word has no proven global sequence meaning.
                if (now <= lastUsedAt + 1000 && request.AsSpan().SequenceEqual((byte[])reader[1]))
                    return new Result("replay", uses, readyAt);
                if (now < readyAt)
                    return new Result("cooldown", uses, readyAt);
            }
        }
        long nextReadyAt = checked(now + rule.CooldownMilliseconds);
        command.Parameters.AddWithValue("$level", rule.LearnedLevel);
        command.Parameters.AddWithValue("$cooldown", rule.CooldownMilliseconds);
        command.Parameters.AddWithValue("$uses", uses == long.MaxValue ? uses : uses + 1);
        command.Parameters.Add("$request", SqliteType.Blob).Value = request;
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$ready", nextReadyAt);
        command.CommandText = """
INSERT INTO character_skill_use(account_id,character_id,skill_id,learned_level,cooldown_ms,uses,last_request,first_used_at,last_used_at,ready_at)
VALUES($account,$character,$skill,$level,$cooldown,$uses,$request,$now,$now,$ready)
ON CONFLICT(character_id,skill_id) DO UPDATE SET
 learned_level=excluded.learned_level,cooldown_ms=excluded.cooldown_ms,
 uses=excluded.uses,last_request=excluded.last_request,
 last_used_at=excluded.last_used_at,ready_at=excluded.ready_at;
""";
        command.ExecuteNonQuery();
        transaction.Commit();
        return new Result("accepted", uses == long.MaxValue ? uses : uses + 1, nextReadyAt);
    }
}
