using System;
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Trusted adapter coverage is explicit per item; an empty list accepts no use facts.</summary>
public sealed record Cn115TitleUseAdapter(string Name, int Revision, IReadOnlyCollection<uint> SourceItems);

/// <summary>Opt-in use progress. Call InstallSchema at startup before installing this participant.</summary>
public sealed class Cn115TitleUseProgress : IInventoryUseCommitParticipant
{
    public const int SchemaRevision = 1;
    private readonly string databasePath;
    private readonly Cn115TitleMoveCandidateStore titles;
    private readonly Cn115TitleUseRuleset rules;
    private readonly FrozenDictionary<(string Name, int Revision), FrozenSet<uint>> adapters;
    private readonly TimeProvider clock;

    public Cn115TitleUseProgress(SqliteConnectionFactory factory, Cn115TitleMoveCandidateStore titles,
        Cn115TitleUseRuleset rules, IEnumerable<Cn115TitleUseAdapter>? approvedAdapters = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(factory); ArgumentNullException.ThrowIfNull(titles); ArgumentNullException.ThrowIfNull(rules);
        databasePath = factory.DatabasePath; this.titles = titles; this.rules = rules; clock = time ?? TimeProvider.System;
        var entries = new Dictionary<(string, int), FrozenSet<uint>>();
        foreach (var adapter in approvedAdapters ?? Array.Empty<Cn115TitleUseAdapter>())
        {
            if (string.IsNullOrWhiteSpace(adapter.Name) || adapter.Name.Length > 128 || adapter.Revision <= 0
                || adapter.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or ':'))
                || adapter.SourceItems is null || adapter.SourceItems.Any(i => i is 0 or uint.MaxValue)
                || !entries.TryAdd((adapter.Name, adapter.Revision), adapter.SourceItems.ToFrozenSet()))
                throw new ArgumentException("Invalid or duplicate title use adapter");
        }
        adapters = entries.ToFrozenDictionary();
    }

    /// <summary>Explicit schema transaction, never called from Apply or a request handler.</summary>
    public static void InstallSchema(SqliteConnectionFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS title_use_schema(revision INTEGER PRIMARY KEY CHECK(revision=1));
            CREATE TABLE IF NOT EXISTS title_use_fact(
              character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
              operation_key TEXT NOT NULL,request_hash BLOB NOT NULL CHECK(length(request_hash)=32),
              fact_hash BLOB NOT NULL CHECK(length(fact_hash)=32),adapter TEXT NOT NULL,
              adapter_revision INTEGER NOT NULL CHECK(adapter_revision>0),item_id INTEGER NOT NULL CHECK(item_id>0),
              source_instance INTEGER NOT NULL CHECK(source_instance>0),actor_level INTEGER NOT NULL,
              actor_town_state INTEGER NOT NULL,invocations INTEGER NOT NULL CHECK(invocations=1),
              ruleset_hash TEXT NOT NULL,created_at INTEGER NOT NULL,
              PRIMARY KEY(character_id,operation_key),
              FOREIGN KEY(character_id,operation_key) REFERENCES character_item_use(character_id,operation_key) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS title_use_progress(
              character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
              quest_id INTEGER NOT NULL CHECK(quest_id>0),ruleset_hash TEXT NOT NULL,
              required INTEGER NOT NULL CHECK(typeof(required)='integer' AND required BETWEEN 1 AND 65535),
              remaining INTEGER NOT NULL CHECK(typeof(remaining)='integer' AND remaining BETWEEN 1 AND required),
              PRIMARY KEY(character_id,quest_id));
            CREATE TABLE IF NOT EXISTS title_use_complete(
              character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
              quest_id INTEGER NOT NULL CHECK(quest_id>0),ruleset_hash TEXT NOT NULL,
              item_id INTEGER NOT NULL CHECK(item_id>0),completing_operation_key TEXT NOT NULL,completed_at INTEGER NOT NULL,
              PRIMARY KEY(character_id,quest_id),
              FOREIGN KEY(character_id,completing_operation_key) REFERENCES title_use_fact(character_id,operation_key) ON DELETE RESTRICT);
            INSERT INTO title_use_schema(revision) VALUES(1) ON CONFLICT(revision) DO NOTHING;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void Apply(SqliteConnection connection, SqliteTransaction transaction, InventoryUseCommitFact fact)
    {
        ArgumentNullException.ThrowIfNull(connection); ArgumentNullException.ThrowIfNull(transaction); ArgumentNullException.ThrowIfNull(fact);
        if (connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection)
            || !string.Equals(Path.GetFullPath(connection.DataSource), databasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Title use requires its authoritative database transaction");
        if (fact.Account <= 0 || fact.Character <= 0 || string.IsNullOrWhiteSpace(fact.OperationKey)
            || fact.RequestHash is not { Length: 32 } || fact.VerifiedSource is null || fact.OptIn is null
            || fact.VerifiedSource.Instance <= 0 || fact.VerifiedSource.State is not { Length: 212 }
            || fact.VerifiedSource.Sockets is null || fact.VerifiedSource.Auxiliary is null
            || fact.VerifiedSource.Address.Slot < 0 || fact.VerifiedSource.Item is 0 or uint.MaxValue
            || BinaryPrimitives.ReadUInt32LittleEndian(fact.VerifiedSource.State.AsSpan(2)) != fact.VerifiedSource.Item
            || BinaryPrimitives.ReadUInt32LittleEndian(fact.VerifiedSource.State.AsSpan(6)) == 0
            || fact.ActorLevelBeforeEffect is < 1 or > 150
            || !adapters.TryGetValue((fact.OptIn.Adapter, fact.OptIn.Revision), out var covered)
            || !covered.Contains(fact.VerifiedSource.Item))
            throw new InvalidDataException("Unapproved or invalid title use fact");
        using (var verify = Command(connection, transaction,
            "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a),"
            + "(SELECT request_hash FROM character_item_use WHERE character_id=$c AND operation_key=$k),"
            + "(SELECT COUNT(*) FROM title_use_schema WHERE revision=1)", fact))
        using (var reader = verify.ExecuteReader())
            if (!reader.Read() || reader.GetInt64(0) != 1 || reader.IsDBNull(1)
                || !reader.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(fact.RequestHash) || reader.GetInt64(2) != 1)
                throw new InvalidDataException("Title use fact lacks its verified original receipt or schema");
        byte[] fingerprint = Fingerprint(fact);
        using (var duplicate = Command(connection, transaction,
            "SELECT fact_hash,ruleset_hash FROM title_use_fact WHERE character_id=$c AND operation_key=$k", fact))
        using (var reader = duplicate.ExecuteReader())
        {
            if (reader.Read())
            {
                if (!reader.GetFieldValue<byte[]>(0).AsSpan().SequenceEqual(fingerprint) || reader.GetString(1) != rules.Hash)
                    throw new InvalidDataException("Conflicting immutable title use fact");
                return;
            }
        }
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        using (var insert = Command(connection, transaction, """
            INSERT INTO title_use_fact(character_id,operation_key,request_hash,fact_hash,adapter,adapter_revision,
            item_id,source_instance,actor_level,actor_town_state,invocations,ruleset_hash,created_at)
            VALUES($c,$k,$h,$f,$adapter,$revision,$item,$instance,$level,$town,1,$rules,$now)
            """, fact))
        {
            insert.Parameters.AddWithValue("$h", fact.RequestHash); insert.Parameters.AddWithValue("$f", fingerprint);
            insert.Parameters.AddWithValue("$adapter", fact.OptIn.Adapter); insert.Parameters.AddWithValue("$revision", fact.OptIn.Revision);
            insert.Parameters.AddWithValue("$item", fact.VerifiedSource.Item); insert.Parameters.AddWithValue("$instance", fact.VerifiedSource.Instance);
            insert.Parameters.AddWithValue("$level", fact.ActorLevelBeforeEffect); insert.Parameters.AddWithValue("$town", fact.ActorTownStateBeforeEffect);
            insert.Parameters.AddWithValue("$rules", rules.Hash); insert.Parameters.AddWithValue("$now", now); insert.ExecuteNonQuery();
        }
        foreach (var rule in rules.Rules.Where(r => r.Matches(fact)))
        {
            using (var complete = QuestCommand(connection, transaction,
                "SELECT 1 FROM title_use_complete WHERE character_id=$c AND quest_id=$q", fact, rule))
                if (complete.ExecuteScalar() is not null) continue;
            int remaining = rule.Required;
            using (var progress = QuestCommand(connection, transaction,
                "SELECT ruleset_hash,required,remaining FROM title_use_progress WHERE character_id=$c AND quest_id=$q", fact, rule))
            using (var reader = progress.ExecuteReader())
                if (reader.Read())
                {
                    if (reader.GetString(0) != rule.Hash || reader.GetInt64(1) != rule.Required
                        || reader.GetInt64(2) is < 1 || reader.GetInt64(2) > rule.Required)
                        throw new InvalidDataException("Title use progress requires an explicit ruleset migration");
                    remaining = reader.GetInt32(2);
                }
            remaining--;
            if (remaining > 0)
            {
                using var progress = QuestCommand(connection, transaction, """
                    INSERT INTO title_use_progress(character_id,quest_id,ruleset_hash,required,remaining) VALUES($c,$q,$rule,$required,$remaining)
                    ON CONFLICT(character_id,quest_id) DO UPDATE SET remaining=excluded.remaining
                    """, fact, rule);
                progress.Parameters.AddWithValue("$rule", rule.Hash); progress.Parameters.AddWithValue("$required", rule.Required);
                progress.Parameters.AddWithValue("$remaining", remaining); progress.ExecuteNonQuery();
            }
            else
            {
                using (var finish = QuestCommand(connection, transaction, """
                    INSERT INTO title_use_complete(character_id,quest_id,ruleset_hash,item_id,completing_operation_key,completed_at)
                    VALUES($c,$q,$rule,$item,$k,$now);
                    DELETE FROM title_use_progress WHERE character_id=$c AND quest_id=$q;
                    """, fact, rule))
                {
                    finish.Parameters.AddWithValue("$rule", rule.Hash); finish.Parameters.AddWithValue("$item", rule.RewardItem);
                    finish.Parameters.AddWithValue("$now", now); finish.ExecuteNonQuery();
                }
                var outcome = titles.GrantInTransaction(connection, transaction, fact.Account, fact.Character,
                    rule.RewardItem, rule.Category, rule.Index, Cn115TitleAchievements.SourceOf(rule.QuestId), now);
                if (!outcome.Applied) throw new InvalidDataException("Title use reward rejected: " + outcome.Reason);
            }
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, InventoryUseCommitFact fact)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        command.Parameters.AddWithValue("$c", fact.Character); command.Parameters.AddWithValue("$a", fact.Account);
        command.Parameters.AddWithValue("$k", fact.OperationKey); return command;
    }
    private static SqliteCommand QuestCommand(SqliteConnection connection, SqliteTransaction transaction, string sql,
        InventoryUseCommitFact fact, Cn115TitleUseRule rule)
    {
        var command = Command(connection, transaction, sql, fact); command.Parameters.AddWithValue("$q", rule.QuestId); return command;
    }
    private static byte[] Fingerprint(InventoryUseCommitFact fact)
    {
        using var buffer = new MemoryStream(); using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(fact.Account); writer.Write(fact.Character); writer.Write(fact.OperationKey); writer.Write(fact.RequestHash);
        writer.Write(fact.OptIn.Adapter); writer.Write(fact.OptIn.Revision); writer.Write(fact.ActorLevelBeforeEffect);
        writer.Write(fact.ActorTownStateBeforeEffect); writer.Write(fact.VerifiedSource.Instance); writer.Write(fact.VerifiedSource.Item);
        writer.Write(fact.VerifiedSource.Address.Space); writer.Write(fact.VerifiedSource.Address.Slot);
        foreach (var bytes in new[] { fact.VerifiedSource.State, fact.VerifiedSource.Sockets, fact.VerifiedSource.Auxiliary, fact.VerifiedSource.Fusion ?? Array.Empty<byte>() })
        { writer.Write(bytes.Length); writer.Write(bytes); }
        writer.Write(fact.VerifiedSource.AvatarSuffix); writer.Flush(); return SHA256.HashData(buffer.ToArray());
    }
}
