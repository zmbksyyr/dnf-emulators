using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>One read-only database snapshot; only original PVF keys and proven authority are projected.</summary>
public sealed class Cn115TitleInitializationSnapshot(SqliteConnectionFactory factory, PvfGameContent content,
    PvfTitleCollectionCatalog catalog, Cn115TitleUseRuntime? runtime)
{
    public byte[] Build(long account, long character)
    {
        if (account <= 0 || character <= 0 || !ReferenceEquals(PvfGameContent.Current, content))
            throw new InvalidDataException("Title initialization identity or pinned PVF changed");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = factory.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using (var setup = connection.CreateCommand())
        { setup.CommandText = "PRAGMA query_only=ON; PRAGMA busy_timeout=5000;"; setup.ExecuteNonQuery(); }
        using var transaction = connection.BeginTransaction(deferred: true);
        using (var identity = connection.CreateCommand())
        {
            identity.Transaction = transaction;
            identity.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$c AND account_id=$a";
            identity.Parameters.AddWithValue("$c", character); identity.Parameters.AddWithValue("$a", account);
            if (Convert.ToInt64(identity.ExecuteScalar()) != 1) throw new InvalidDataException("Title initialization actor mismatch");
        }
        var states = new List<TitleProgressCn115.State>();
        var counterKeys = new HashSet<uint>();
        if (runtime is not null)
        {
            runtime.RequireReady();
            foreach (var rule in runtime.Ruleset.Rules) counterKeys.Add(checked((uint)rule.QuestId));
            states.AddRange(runtime.Projection.Read(connection, transaction, account, character));
            counterKeys.Add(Cn115TitleSharedMaterialUse.Quest);
            var shared = runtime.ReadShared(connection, transaction, account, character);
            if (shared is not null) states.Add(shared);
        }
        foreach (uint key in catalog.Entries.Where(e => e.QuestId > 0 && e.Category < PvfTitleCollectionCatalog.EventCategory)
            .Select(e => checked((uint)e.QuestId)).Distinct().Order())
        {
            if (counterKeys.Contains(key)) continue;
            var state = Cn115TitleGrantedProgress.Read(connection, transaction, content.Items, catalog, account, character, key);
            if (state is not null) states.Add(state);
        }
        // There is no proven persisted four-entry client history authority. Explicit empty history
        // does not infer completed quests, kills, or previous character state.
        byte[] body = TitleProgressCn115.BuildInitialization(states.OrderBy(s => s.Key).ToArray(), new byte[16]);
        transaction.Commit();
        return body;
    }
}
