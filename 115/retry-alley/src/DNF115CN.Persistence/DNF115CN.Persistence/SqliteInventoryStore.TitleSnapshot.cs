using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public TitleInventorySnapshot ReadTitleInventorySnapshot(long account, long character)
    {
        // This observation must never run the shared-material normalization/migration path.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = factory.DatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$character", character);
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1)
        {
            throw new InvalidOperationException("Title inventory character ownership mismatch");
        }

        var items = new List<InventoryItemRecord>();
        command.CommandText = "SELECT " + Columns + " FROM character_item WHERE character_id=$character AND space=0 ORDER BY slot,instance_id";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                items.Add(Read(reader));
            }
        }

        var shared = new Dictionary<uint, uint>();
        foreach (uint item in SqliteAccountMaterialStore.ItemIds)
        {
            shared.Add(item, 0);
        }
        var seen = new HashSet<uint>();
        command.CommandText = "SELECT item_id,count,typeof(item_id),typeof(count) FROM account_material WHERE account_id=$account";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetString(2) != "integer" || reader.GetString(3) != "integer")
                {
                    throw new InvalidDataException("Invalid title shared-material storage type");
                }
                long id = reader.GetInt64(0);
                long count = reader.GetInt64(1);
                if (id < 0 || id > uint.MaxValue || count < 0 || count > int.MaxValue
                    || !shared.ContainsKey((uint)id) || !seen.Add((uint)id))
                {
                    throw new InvalidDataException("Invalid title shared-material balance");
                }
                shared[(uint)id] = (uint)count;
            }
        }

        // A legacy row may or may not have been credited already. Report uncertainty, never sum it.
        var pending = new HashSet<uint>();
        command.CommandText = "SELECT DISTINCT i.item_id FROM character_item i JOIN character c ON c.character_id=i.character_id "
            + "WHERE c.account_id=$account AND i.space IN(0,36) AND i.item_id IN("
            + string.Join(',', SqliteAccountMaterialStore.ItemIds) + ")";
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                pending.Add(checked((uint)reader.GetInt64(0)));
            }
        }

        transaction.Commit();
        return new TitleInventorySnapshot(
            items.AsReadOnly(),
            new ReadOnlyDictionary<uint, uint>(shared),
            pending.ToFrozenSet());
    }
}
