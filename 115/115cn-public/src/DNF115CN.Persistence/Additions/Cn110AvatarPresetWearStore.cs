#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record AvatarPresetWear(InventoryItemRecord[] Expected, EquipmentRelocation[] Moves,
    AvatarPresetBinding[] Bindings, IReadOnlyDictionary<long, long> ExpectedLinks);

public sealed partial class Cn110AvatarPresetStore
{
    public InventoryUseResult? Wear(long account, long character, string key, byte[] request, AvatarPresetState expected,
        byte page, AvatarPresetWear wear, byte[] response)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || request.Length is < 1 or > 65536 || response.Length is < 1 or > 65536 || page >= expected.Capacity ||
            wear.Expected.Select(row => row.Instance).Distinct().Count() != wear.Expected.Length || wear.Moves.Select(row => row.Before.Instance).Distinct().Count() != wear.Moves.Length ||
            wear.Moves.Select(row => row.Destination).Distinct().Count() != wear.Moves.Length || wear.Moves.Any(row => row.Destination.Slot < 0 || row.Destination.Space is not (1 or 3) || row.Destination.Space == 3 && row.Destination.Slot > 11))
            throw new InvalidDataException("Invalid preset wear plan");
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        var state = ReadState(db, tx, account, character, initialCount); if (state == null) return null;
        using var command = db.CreateCommand(); command.Transaction = tx; command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$k", key);
        byte[] hash = SHA256.HashData(request);
        command.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$k";
        using (var reader = command.ExecuteReader()) if (reader.Read()) return hash.AsSpan().SequenceEqual((byte[])reader[0]) ? new(true, (byte[])reader[1]) : null;
        if (state != expected) return null;
        command.Parameters.AddWithValue("$p", page);
        command.CommandText = "SELECT position,main_instance,appearance_instance FROM character_avatar_preset_item WHERE character_id=$c AND preset=$p ORDER BY position";
        var saved = new List<AvatarPresetBinding>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) saved.Add(new(checked((byte)reader.GetInt64(0)), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetInt64(2)));
        if (!saved.SequenceEqual(wear.Bindings.OrderBy(row => row.Position))) return null;
        command.CommandText = "SELECT a.base_instance,a.look_instance FROM character_item_appearance a JOIN character_item i ON i.instance_id=a.base_instance WHERE i.character_id=$c";
        var links = new Dictionary<long, long>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) links.Add(reader.GetInt64(0), reader.GetInt64(1));
        if (!links.OrderBy(row => row.Key).SequenceEqual(wear.ExpectedLinks.OrderBy(row => row.Key))) return null;
        // Also detect new bag/equipped instances which appeared after planning.
        command.CommandText = "SELECT count(*) FROM character_item WHERE character_id=$c AND (space=1 OR space=3 AND slot BETWEEN 0 AND 11)";
        if (Convert.ToInt32(command.ExecuteScalar()) != wear.Expected.Length) return null;
        foreach (var row in wear.Expected) if (!Unchanged(db, tx, character, row)) return null;
        var selected = wear.Expected.ToDictionary(row => row.Instance);
        if (wear.Moves.Any(row => !selected.ContainsKey(row.Before.Instance)) ||
            wear.Bindings.Any(row => !selected.ContainsKey(row.MainInstance) || row.AppearanceInstance is long look && !selected.ContainsKey(look))) return null;
        if (!SqliteInventoryStore.RelocateEquipment(db, tx, character, wear.Moves)) return null;
        foreach (var move in wear.Moves)
        {
            using var update = db.CreateCommand(); update.Transaction = tx;
            byte[] core = (byte[])move.Before.State.Clone(); BinaryPrimitives.WriteInt16LittleEndian(core, move.Destination.Slot);
            if (move.Destination.Space == 3 && core.Length > 96) core[96] = 0;
            update.CommandText = "UPDATE character_item SET state=$s WHERE character_id=$c AND instance_id=$id";
            update.Parameters.AddWithValue("$s", core); update.Parameters.AddWithValue("$c", character); update.Parameters.AddWithValue("$id", move.Before.Instance); update.ExecuteNonQuery();
        }
        var affected = wear.Expected.Where(row => row.Address.Space == 3).Select(row => row.Instance)
            .Concat(wear.Bindings.Select(row => row.MainInstance)).Distinct();
        foreach (long main in affected)
        {
            using var delete = db.CreateCommand(); delete.Transaction = tx;
            delete.CommandText = "DELETE FROM character_item_appearance WHERE base_instance=$id AND EXISTS(SELECT 1 FROM character_item WHERE instance_id=$id AND character_id=$c)";
            delete.Parameters.AddWithValue("$id", main); delete.Parameters.AddWithValue("$c", character); delete.ExecuteNonQuery();
        }
        foreach (var binding in wear.Bindings.Where(row => row.AppearanceInstance != null))
        {
            using var link = db.CreateCommand(); link.Transaction = tx;
            // A look already assigned to an unrelated bag clone is a conflict;
            // do not silently take that assignment away from another instance.
            link.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item_appearance WHERE look_instance=$look)";
            link.Parameters.AddWithValue("$look", binding.AppearanceInstance!.Value); if (Convert.ToInt32(link.ExecuteScalar()) != 0) return null;
            link.Parameters.AddWithValue("$main", binding.MainInstance); link.CommandText = "INSERT INTO character_item_appearance(base_instance,look_instance) VALUES($main,$look)"; link.ExecuteNonQuery();
        }
        WriteState(db, tx, character, state with { Active = page, Revision = checked(state.Revision + 1) });
        command.Parameters.AddWithValue("$h", hash); command.Parameters.AddWithValue("$r", response); command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,$r)";
        command.ExecuteNonQuery(); tx.Commit(); return new(false, (byte[])response.Clone());
    }

    static bool Unchanged(SqliteConnection db, SqliteTransaction tx, long character, InventoryItemRecord row)
    {
        using var check = db.CreateCommand(); check.Transaction = tx;
        check.CommandText = "SELECT 1 FROM character_item WHERE character_id=$c AND instance_id=$id AND item_id=$i AND space=$space AND slot=$slot AND state=$s AND sockets=$sockets AND auxiliary=$aux AND fusion=$f AND avatar_suffix=$suffix";
        check.Parameters.AddWithValue("$c", character); check.Parameters.AddWithValue("$id", row.Instance); check.Parameters.AddWithValue("$i", (long)row.Item);
        check.Parameters.AddWithValue("$space", row.Address.Space); check.Parameters.AddWithValue("$slot", row.Address.Slot); check.Parameters.AddWithValue("$s", row.State);
        check.Parameters.AddWithValue("$sockets", row.Sockets); check.Parameters.AddWithValue("$aux", row.Auxiliary); check.Parameters.AddWithValue("$f", row.Fusion ?? Array.Empty<byte>());
        check.Parameters.AddWithValue("$suffix", (long)row.AvatarSuffix); return check.ExecuteScalar() != null;
    }
}
