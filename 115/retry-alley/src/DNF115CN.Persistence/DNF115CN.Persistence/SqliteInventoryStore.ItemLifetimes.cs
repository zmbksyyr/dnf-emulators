using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    private static void EnsureExpirationArchive(SqliteCommand command)
    {
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS item_expiration_archive(
                archive_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id INTEGER NOT NULL, character_id INTEGER NOT NULL,
                source_table TEXT NOT NULL, original_instance_id INTEGER NOT NULL,
                grant_key TEXT NOT NULL, item_id INTEGER NOT NULL, space INTEGER NOT NULL,
                slot INTEGER NOT NULL, state BLOB NOT NULL, sockets BLOB NOT NULL,
                auxiliary BLOB NOT NULL, fusion BLOB NOT NULL, avatar_suffix INTEGER NOT NULL,
                expired_at TEXT NOT NULL, restored_at TEXT);
            """;
        command.ExecuteNonQuery();
    }

    private static string ExpirationTable(byte space) => space switch
    {
        0 or 2 or 7 => "character_item",
        44 => "account_inventory_item",
        45 => "account_common_item",
        _ => throw new ArgumentOutOfRangeException(nameof(space))
    };

    public bool ArchiveExpiredItems(long account, long character, IReadOnlyList<InventoryItemRecord> items, DateTimeOffset now)
    {
        if (items.Select(i => (i.Address.Space, i.Instance)).Distinct().Count() != items.Count ||
            items.Any(i => i.State.Length != 212 || i.Sockets.Length != 0 || i.Auxiliary.Length != 0 ||
                i.Fusion is { Length: > 0 } || i.AvatarSuffix != 0 || i.Address.Space is not (0 or 2 or 7 or 44 or 45) ||
                BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) != i.Item ||
                BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(56)) is 0 or uint.MaxValue ||
                BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(56)) > now.ToUnixTimeSeconds()))
            throw new ArgumentException("Invalid expiration candidates", nameof(items));
        if (items.Count == 0) return true;
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) return false;
        EnsureExpirationArchive(cmd);
        EnsureExpirationJournal(cmd);
        foreach (var item in items)
        {
            if (ExpirationOnHold(cmd, account, character, item)) continue;
            string table = ExpirationTable(item.Address.Space);
            bool shared = table != "character_item";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
            cmd.Parameters.AddWithValue("$instance", item.Instance); cmd.Parameters.AddWithValue("$item", item.Item);
            cmd.Parameters.AddWithValue("$slot", item.Address.Slot); cmd.Parameters.AddWithValue("$space", item.Address.Space);
            cmd.Parameters.AddWithValue("$state", item.State); cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            string filter = $"instance_id=$instance AND {(shared ? "account_id=$account" : "character_id=$character AND space=$space")} " +
                "AND item_id=$item AND slot=$slot AND state=$state AND length(sockets)=0 AND length(auxiliary)=0 AND length(fusion)=0" +
                (shared ? "" : " AND avatar_suffix=0");
            cmd.CommandText = $"""
                INSERT INTO item_expiration_archive(account_id,character_id,source_table,original_instance_id,
                    grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix,expired_at)
                SELECT $account,$character,'{table}',instance_id,{(shared ? "''" : "grant_key")},item_id,$space,slot,
                    state,sockets,auxiliary,fusion,0,$now FROM {table} WHERE {filter};
                """;
            if (cmd.ExecuteNonQuery() != 1) return false;
            cmd.CommandText = $"DELETE FROM {table} WHERE {filter}";
            if (cmd.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit(); return true;
    }

    // Operator recovery preserves the original deadline and rejects conflicting rows or slots.
    public bool RestoreExpiredItem(long account, long character, long archiveId, DateTimeOffset now)
    {
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        EnsureExpirationArchive(cmd);
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
        cmd.Parameters.AddWithValue("$archive", archiveId);
        cmd.CommandText = "SELECT space FROM item_expiration_archive a WHERE archive_id=$archive AND a.account_id=$account " +
            "AND a.character_id=$character AND restored_at IS NULL AND EXISTS(SELECT 1 FROM character c " +
            "WHERE c.character_id=$character AND c.account_id=$account)";
        var value = cmd.ExecuteScalar(); if (value == null) return false;
        byte space = checked((byte)Convert.ToInt32(value)); string table = ExpirationTable(space);
        bool shared = table != "character_item";
        string columns = shared ? "instance_id,account_id,item_id,slot,state,sockets,auxiliary,fusion" :
            "instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix";
        string projection = shared ? "original_instance_id,account_id,item_id,slot,state,sockets,auxiliary,fusion" :
            "original_instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix";
        cmd.CommandText = $"INSERT INTO {table}({columns}) SELECT {projection} FROM item_expiration_archive " +
            "WHERE archive_id=$archive AND restored_at IS NULL AND source_table=$table";
        cmd.Parameters.AddWithValue("$table", table);
        try { if (cmd.ExecuteNonQuery() != 1) return false; }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) { return false; }
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        cmd.CommandText = "UPDATE item_expiration_archive SET restored_at=$now WHERE archive_id=$archive AND restored_at IS NULL";
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit(); return true;
    }

    // [SERVER_POLICY] The login repair spans character and shared inventories. Keep the
    // actual old image (including nonzero authored cutoffs); never infer it from the PVF.
    private static void EnsureExpirationJournal(SqliteCommand cmd)
    {
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS item_expiration_batch(
                batch_id INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id INTEGER NOT NULL, character_id INTEGER NOT NULL,
                member_count INTEGER NOT NULL CHECK(member_count>0),
                applied_at TEXT NOT NULL, reverted_at TEXT, resumed_at TEXT,
                CHECK(resumed_at IS NULL OR reverted_at IS NOT NULL));
            CREATE TABLE IF NOT EXISTS item_expiration_change(
                batch_id INTEGER NOT NULL REFERENCES item_expiration_batch(batch_id),
                space INTEGER NOT NULL, slot INTEGER NOT NULL, instance_id INTEGER NOT NULL,
                item_id INTEGER NOT NULL, grant_key TEXT NOT NULL,
                before_state BLOB NOT NULL CHECK(length(before_state)=212),
                after_state BLOB NOT NULL CHECK(length(after_state)=212),
                sockets BLOB NOT NULL, auxiliary BLOB NOT NULL, fusion BLOB NOT NULL, avatar_suffix INTEGER NOT NULL,
                PRIMARY KEY(batch_id,space,instance_id));
            CREATE INDEX IF NOT EXISTS ix_expiration_change_instance ON item_expiration_change(space,instance_id);
            """;
        cmd.ExecuteNonQuery();
    }

    private static bool ExpirationOnHold(SqliteCommand cmd, long account, long character, InventoryItemRecord item)
    {
        // Shared inventory must also stay on hold when a different character signs in.
        cmd.Parameters.Clear();
        cmd.CommandText = """
            SELECT EXISTS(SELECT 1 FROM item_expiration_change d JOIN item_expiration_batch b USING(batch_id)
                WHERE d.space=$space AND d.instance_id=$instance AND b.account_id=$account
                AND (d.space IN (44,45) OR b.character_id=$character) AND d.slot=$slot AND d.item_id=$item
                AND d.before_state=$before AND b.reverted_at IS NOT NULL AND b.resumed_at IS NULL);
            """;
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
        cmd.Parameters.AddWithValue("$space", item.Address.Space); cmd.Parameters.AddWithValue("$slot", item.Address.Slot);
        cmd.Parameters.AddWithValue("$instance", item.Instance); cmd.Parameters.AddWithValue("$item", item.Item);
        cmd.Parameters.AddWithValue("$before", item.State);
        return Convert.ToInt32(cmd.ExecuteScalar()) == 1;
    }

    private static bool IsDeadlineOnlyChange(uint item, byte[] before, byte[] after) =>
        before.Length == 212 && after.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(before.AsSpan(2)) == item &&
        before.AsSpan(0, 56).SequenceEqual(after.AsSpan(0, 56)) && before.AsSpan(60).SequenceEqual(after.AsSpan(60)) &&
        !before.AsSpan(56, 4).SequenceEqual(after.AsSpan(56, 4));

    private static string LifetimeTable(byte space) => space == 3 ? "character_item" : ExpirationTable(space);

    private static bool WriteExpirationImage(SqliteCommand cmd, long account, long character, long batch,
        byte space, long instance, bool undo)
    {
        string table = LifetimeTable(space);
        bool shared = SqliteAccountCommonItemStore.IsAccountSpace(space);
        string owner = shared ? "i.account_id=$account" : "i.character_id=$character AND i.space=d.space AND i.grant_key=d.grant_key AND i.avatar_suffix=d.avatar_suffix";
        string expected = undo ? "after_state" : "before_state";
        string replacement = undo ? "before_state" : "after_state";
        cmd.Parameters.Clear();
        cmd.CommandText = $"""
            UPDATE {table} AS i SET state=d.{replacement} FROM item_expiration_change AS d
            WHERE d.batch_id=$batch AND d.space=$space AND d.instance_id=$instance AND {owner}
              AND i.instance_id=d.instance_id AND i.item_id=d.item_id AND i.slot=d.slot AND i.state=d.{expected}
              AND i.sockets=d.sockets AND i.auxiliary=d.auxiliary AND i.fusion=d.fusion;
            """;
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
        cmd.Parameters.AddWithValue("$batch", batch); cmd.Parameters.AddWithValue("$space", space);
        cmd.Parameters.AddWithValue("$instance", instance);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool RepairItemExpirations(long account, long character,
        IReadOnlyList<(InventoryItemRecord Row, byte[] Replacement)> changes, DateTimeOffset now)
    {
        if (changes.Count == 0) return true;
        if (changes.Any(x => x.Row.Instance <= 0 || x.Row.Address.Space is not (0 or 2 or 3 or 7 or 44 or 45) ||
                !IsDeadlineOnlyChange(x.Row.Item, x.Row.State, x.Replacement)) ||
            changes.Select(x => (LifetimeTable(x.Row.Address.Space), x.Row.Instance)).Distinct().Count() != changes.Count)
            throw new ArgumentException("Invalid expiration repair", nameof(changes));
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        EnsureExpirationJournal(cmd);
        var pending = changes.Where(x => !ExpirationOnHold(cmd, account, character, x.Row)).ToArray();
        cmd.Parameters.Clear();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
        cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) return false;
        if (pending.Length == 0) return true;
        cmd.CommandText = """
            INSERT INTO item_expiration_batch(account_id,character_id,member_count,applied_at)
            VALUES($account,$character,$count,$at); SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$count", pending.Length); cmd.Parameters.AddWithValue("$at", now.ToString("O"));
        long batch = Convert.ToInt64(cmd.ExecuteScalar());
        foreach (var (row, replacement) in pending)
        {
            byte space = row.Address.Space;
            string table = LifetimeTable(space);
            bool shared = SqliteAccountCommonItemStore.IsAccountSpace(space);
            cmd.Parameters.Clear();
            cmd.CommandText = $"""
                INSERT INTO item_expiration_change(batch_id,space,slot,instance_id,item_id,grant_key,before_state,
                      after_state,sockets,auxiliary,fusion,avatar_suffix)
                SELECT $batch,$space,slot,instance_id,item_id,{(shared ? "''" : "grant_key")},state,$after,
                      sockets,auxiliary,fusion,{(shared ? "0" : "avatar_suffix")} FROM {table}
                WHERE {(shared ? "account_id=$account" : "character_id=$character AND space=$space")} AND instance_id=$instance
                    AND slot=$slot AND item_id=$item AND state=$before;
                """;
            cmd.Parameters.AddWithValue("$account", account); cmd.Parameters.AddWithValue("$character", character);
            cmd.Parameters.AddWithValue("$batch", batch); cmd.Parameters.AddWithValue("$space", space);
            cmd.Parameters.AddWithValue("$slot", row.Address.Slot); cmd.Parameters.AddWithValue("$instance", row.Instance);
            cmd.Parameters.AddWithValue("$item", row.Item); cmd.Parameters.AddWithValue("$before", row.State);
            cmd.Parameters.AddWithValue("$after", replacement);
            if (cmd.ExecuteNonQuery() != 1 || !WriteExpirationImage(cmd, account, character, batch, space, row.Instance, false)) return false;
        }
        tx.Commit(); return true;
    }

    // Local operator only. Never called by a client handler. Resume reuses the original
    // deadline, not a fresh term; both transitions are single-use and all-or-nothing.
    public bool RollbackExpirationBatch(long account, long character, long batch, DateTimeOffset now) =>
        TransitionExpirationBatch(account, character, batch, now, undo: true);

    public bool ResumeExpirationBatch(long account, long character, long batch, DateTimeOffset now) =>
        TransitionExpirationBatch(account, character, batch, now, undo: false);

    private bool TransitionExpirationBatch(long account, long character, long batch, DateTimeOffset now, bool undo)
    {
        if (account <= 0 || character <= 0 || batch <= 0) return false;
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        EnsureExpirationJournal(cmd);
        string phase = undo ? "reverted_at IS NULL" : "reverted_at IS NOT NULL AND resumed_at IS NULL";
        cmd.CommandText = $"""
            SELECT member_count FROM item_expiration_batch WHERE batch_id=$batch AND account_id=$account
                AND character_id=$character AND {phase}
                AND EXISTS(SELECT 1 FROM character WHERE account_id=$account AND character_id=$character);
            """;
        cmd.Parameters.AddWithValue("$batch", batch); cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$character", character);
        int count = Convert.ToInt32(cmd.ExecuteScalar());
        if (count < 1) return false;
        cmd.CommandText = "SELECT space,instance_id,item_id,before_state,after_state FROM item_expiration_change WHERE batch_id=$batch ORDER BY space,instance_id";
        var rows = new List<(byte Space, long Instance)>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                long space = reader.GetInt64(0);
                if (space is not (0 or 2 or 3 or 7 or 44 or 45) || !IsDeadlineOnlyChange(checked((uint)reader.GetInt64(2)),
                        (byte[])reader[3], (byte[])reader[4])) return false;
                rows.Add(((byte)space, reader.GetInt64(1)));
            }
        }
        if (rows.Count != count) return false;
        foreach (var row in rows)
            if (!WriteExpirationImage(cmd, account, character, batch, row.Space, row.Instance, undo)) return false;
        cmd.CommandText = $"UPDATE item_expiration_batch SET {(undo ? "reverted_at" : "resumed_at")}=$now WHERE batch_id=$batch AND {phase}";
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit(); return true;
    }
}
