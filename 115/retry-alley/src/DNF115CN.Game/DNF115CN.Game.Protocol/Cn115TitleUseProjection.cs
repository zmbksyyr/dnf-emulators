using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Read-only authority for explicitly enabled use rules; never applies client event values.</summary>
public sealed class Cn115TitleUseProjection
{
    private readonly string databasePath;
    private readonly Cn115TitleUseRuleset rules;

    public Cn115TitleUseProjection(SqliteConnectionFactory factory, Cn115TitleUseRuleset rules)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(rules);
        databasePath = factory.DatabasePath;
        this.rules = rules;
    }

    /// <summary>No migrations, normalization, fact creation, inventory changes, or inferred historical counts.</summary>
    public IReadOnlyList<TitleProgressCn115.State> Read(long account, long character)
    {
        if (account <= 0 || character <= 0)
            throw new ArgumentOutOfRangeException(nameof(character));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using (var setup = connection.CreateCommand())
        {
            setup.CommandText = "PRAGMA query_only=ON; PRAGMA busy_timeout=5000;";
            setup.ExecuteNonQuery();
        }
        // Deferred snapshot keeps completion, remaining and account identity in one read view.
        using var transaction = connection.BeginTransaction(deferred: true);
        var states = Read(connection, transaction, account, character);
        transaction.Commit();
        return states;
    }

    internal IReadOnlyList<TitleProgressCn115.State> Read(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
    {
        int level;
        using (var identity = Command(connection, transaction,
            "SELECT level,typeof(level) FROM character WHERE character_id=$c AND account_id=$a", account, character))
        using (var reader = identity.ExecuteReader())
        {
            if (!reader.Read() || reader.GetString(1) != "integer" || reader.GetInt64(0) is < 1 or > 150)
                throw new InvalidDataException("Title use projection actor mismatch");
            level = reader.GetInt32(0);
        }
        using (var schema = Command(connection, transaction,
            "SELECT COUNT(*) FROM title_use_schema WHERE revision=1", account, character))
            if (Convert.ToInt64(schema.ExecuteScalar()) != 1)
                throw new InvalidDataException("Title use projection schema is not installed");
        var states = new List<TitleProgressCn115.State>();
        foreach (var rule in rules.Rules)
        {
            bool complete;
            using (var command = Command(connection, transaction,
                "SELECT ruleset_hash,item_id,completing_operation_key FROM title_use_complete WHERE character_id=$c AND quest_id=$q",
                account, character, rule.QuestId))
            using (var reader = command.ExecuteReader())
            {
                complete = reader.Read();
                if (complete)
                {
                    if (reader.GetString(0) != rule.Hash || reader.GetInt64(1) != rule.RewardItem
                        || reader.IsDBNull(2) || string.IsNullOrWhiteSpace(reader.GetString(2)))
                        throw new InvalidDataException("Title use completion requires ruleset reconciliation");
                    string operation = reader.GetString(2);
                    reader.Close();
                    RequireCompletion(connection, transaction, account, character, rule, operation);
                }
            }
            int remaining = rule.Required;
            bool hasProgress = false;
            using (var command = Command(connection, transaction,
                "SELECT ruleset_hash,required,remaining,typeof(required),typeof(remaining) FROM title_use_progress WHERE character_id=$c AND quest_id=$q",
                account, character, rule.QuestId))
            using (var reader = command.ExecuteReader())
            {
                if (reader.Read())
                {
                    hasProgress = true;
                    if (complete || reader.GetString(0) != rule.Hash || reader.GetString(3) != "integer"
                        || reader.GetString(4) != "integer" || reader.GetInt64(1) != rule.Required
                        || reader.GetInt64(2) < 1 || reader.GetInt64(2) > rule.Required)
                        throw new InvalidDataException("Title use projection requires state or ruleset reconciliation");
                    remaining = reader.GetInt32(2);
                }
            }
            // Existing counts retain their truth if level changes; untouched locked rules are omitted.
            // A completion requires its committed fact and canonical reward; rule changes require reconciliation.
            if (complete || hasProgress || (level >= rule.MinimumLevel && level <= rule.MaximumLevel))
                states.Add(new TitleProgressCn115.State(checked((uint)rule.QuestId),
                    complete ? 0u : checked((uint)remaining), complete));
        }
        return states.AsReadOnly();
    }

    public TitleProgressCn115.State? Read(long account, long character, uint key)
        => Read(account, character).SingleOrDefault(state => state.Key == key);

    private void RequireCompletion(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, Cn115TitleUseRule rule, string operation)
    {
        using var proof = Command(connection, transaction, """
            SELECT f.request_hash,r.request_hash,f.fact_hash,f.ruleset_hash,f.item_id,
              i.state,i.slot,b.source
            FROM title_use_fact f
            JOIN character_item_use r USING(character_id,operation_key)
            JOIN character_item i ON i.character_id=f.character_id AND i.space=100 AND i.slot=$slot AND i.item_id=$reward
            JOIN cn115_character_title_book b ON b.character_id=i.character_id AND b.item_id=i.item_id
            WHERE f.character_id=$c AND f.operation_key=$operation
            """, account, character);
        proof.Parameters.AddWithValue("$slot", Cn115TitleMoveCandidateStore.BookSlot(rule.Category, rule.Index));
        proof.Parameters.AddWithValue("$reward", rule.RewardItem);
        proof.Parameters.AddWithValue("$operation", operation);
        using var reader = proof.ExecuteReader();
        if (!reader.Read() || reader.GetFieldValue<byte[]>(0).Length != 32
            || !reader.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(reader.GetFieldValue<byte[]>(1))
            || reader.GetFieldValue<byte[]>(2).Length != 32 || reader.GetString(3) != rules.Hash
            || !rule.Targets.Contains(checked((uint)reader.GetInt64(4))))
            throw new InvalidDataException("Title use completion has no matching committed reward authority");
        byte[] state = reader.GetFieldValue<byte[]>(5);
        if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != rule.RewardItem
            || BinaryPrimitives.ReadInt16LittleEndian(state) != reader.GetInt64(6) || reader.Read())
            throw new InvalidDataException("Title use completion has no complete canonical reward instance");
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction,
        string text, long account, long character, int? quest = null)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = text;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        if (quest.HasValue) command.Parameters.AddWithValue("$q", quest.Value);
        return command;
    }
}
