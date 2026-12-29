#nullable enable
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    public bool HatchInPlace(long account, long character, string key, byte[] request, InventoryItemRecord egg,
        uint output, uint experience)
    {
        if (egg.Address.Space != 7 || egg.Address.Slot is < 0 or > 319 || egg.Instance <= 0 ||
            output is 0 or > int.MaxValue || output == egg.Item || egg.State.Length != 212 ||
            BinaryPrimitives.ReadUInt32LittleEndian(egg.State.AsSpan(2)) != egg.Item ||
            egg.Sockets.Length != 0 || egg.Auxiliary.Length != 0 || egg.Fusion is { Length: > 0 })
            throw new ArgumentException("Invalid creature egg");
        using var db = factory.Open();
        using var tx = db.BeginTransaction(deferred: false);
        byte[] hash = SHA256.HashData(request);
        using var replay = SpecialStatement(db, tx, """
            SELECT u.request_hash FROM character_item_use u JOIN character c USING(character_id)
            WHERE c.account_id=$a AND u.character_id=$c AND u.operation_key=$k
            """, ("$a", account), ("$c", character), ("$k", key));
        if (replay.ExecuteScalar() is byte[] previous) return previous.AsSpan().SequenceEqual(hash);
        byte[] grown = (byte[])egg.State.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(2), output);
        using var replace = SpecialStatement(db, tx, """
            UPDATE character_item SET item_id=$out,state=$grown WHERE character_id=$c AND instance_id=$i
            AND space=7 AND slot=$slot AND item_id=$egg AND state=$old AND length(sockets)=0
            AND length(auxiliary)=0 AND COALESCE(length(fusion),0)=0
            AND EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)
            AND NOT EXISTS(SELECT 1 FROM item_creature WHERE instance_id=$i)
            AND NOT EXISTS(SELECT 1 FROM character_item_appearance WHERE base_instance=$i OR look_instance=$i)
            """, ("$c",character), ("$a",account), ("$i",egg.Instance), ("$slot",egg.Address.Slot),
            ("$egg",(long)egg.Item), ("$old",egg.State), ("$out",(long)output), ("$grown",grown));
        if (replace.ExecuteNonQuery() != 1) return false;
        using var pet = SpecialStatement(db, tx, """
            INSERT INTO item_creature(account_id,instance_id,item_id,experience) VALUES($a,$i,$out,$xp)
            """, ("$a",account), ("$i",egg.Instance), ("$out",(long)output), ("$xp",(long)experience));
        pet.ExecuteNonQuery();
        using var receipt = SpecialStatement(db, tx, """
            INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,X'01')
            """, ("$c",character), ("$k",key), ("$h",hash));
        receipt.ExecuteNonQuery();
        tx.Commit();
        return true;
    }
}
