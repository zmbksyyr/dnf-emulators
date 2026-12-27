#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    // Reconstruction adaptation: keep appearance links and the C19 replay receipt
    // in one transaction, using the existing schema and owner-scoped item rows.
    public bool SetAvatarAppearanceOnce(long account, long character, long baseInstance, long lookInstance, bool clear,
        Func<InventoryItemRecord, InventoryItemRecord, bool> validate, string? key, byte[] identity, byte[] response)
    {
        ArgumentNullException.ThrowIfNull(validate);
        if (key != null && (string.IsNullOrWhiteSpace(key) || key.Length > 128 || identity.Length is < 1 or > 65536 || response.Length is < 1 or > 65536))
            throw new ArgumentException("Invalid appearance movement identity");
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
        if (Convert.ToInt32(command.ExecuteScalar()) != 1) return false;
        byte[] hash = SHA256.HashData(identity);
        if (key != null)
        {
            command.Parameters.AddWithValue("$k", key);
            command.CommandText = "SELECT request_hash FROM character_item_use WHERE character_id=$c AND operation_key=$k";
            if (command.ExecuteScalar() is byte[] old)
            {
                if (!hash.AsSpan().SequenceEqual(old)) throw new InvalidDataException("Appearance movement replay conflict");
                return true;
            }
        }
        command.Parameters.AddWithValue("$base", baseInstance); command.Parameters.AddWithValue("$look", lookInstance);
        command.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c AND instance_id IN ($base,$look)";
        var rows = new List<InventoryItemRecord>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) rows.Add(Read(reader));
        var original = rows.SingleOrDefault(row => row.Instance == baseInstance); var look = rows.SingleOrDefault(row => row.Instance == lookInstance);
        if (rows.Count != 2 || original == null || look == null || !validate(original, look)) return false;
        if (clear)
        {
            command.CommandText = "DELETE FROM character_item_appearance WHERE base_instance=$base AND look_instance=$look";
            if (command.ExecuteNonQuery() != 1) return false;
        }
        else
        {
            command.CommandText = "SELECT base_instance FROM character_item_appearance WHERE look_instance=$look";
            if (command.ExecuteScalar() is long other && other != baseInstance) return false;
            command.CommandText = "INSERT INTO character_item_appearance(base_instance,look_instance) VALUES($base,$look) ON CONFLICT(base_instance) DO UPDATE SET look_instance=$look";
            command.ExecuteNonQuery();
        }
        if (key != null)
        {
            command.Parameters.AddWithValue("$hash", hash); command.Parameters.AddWithValue("$response", response);
            command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$hash,$response)";
            command.ExecuteNonQuery();
        }
        tx.Commit(); return true;
    }
}
