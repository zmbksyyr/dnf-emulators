using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// Keep the validated index in its own pages. Opening a character must never
// walk the B-tree containing the compressed payloads for all past dungeons.
internal static class SqliteReceiptIndex
{
    internal static async Task UpgradeAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        using var ddl=db.StoreCommand();ddl.Transaction=tx;
        ddl.CommandText="""
            CREATE TABLE local_receipt_index(
                character_id INTEGER NOT NULL,
                receipt_key TEXT NOT NULL,
                revision INTEGER NOT NULL,
                digest BLOB NOT NULL CHECK(length(digest)=32),
                monster INTEGER,
                oculus INTEGER NOT NULL CHECK(oculus IN (0,1)),
                PRIMARY KEY(character_id,receipt_key),
                FOREIGN KEY(character_id,receipt_key) REFERENCES local_receipt_entries(character_id,receipt_key)
                    ON DELETE CASCADE) WITHOUT ROWID;
            CREATE TRIGGER next_receipt_unindex BEFORE UPDATE ON local_receipt_entries BEGIN
                DELETE FROM local_receipt_index WHERE character_id=OLD.character_id AND receipt_key=OLD.receipt_key;
            END;
            CREATE TRIGGER next_receipt_reinsert AFTER INSERT ON local_receipt_entries BEGIN
                DELETE FROM local_receipt_index WHERE character_id=NEW.character_id AND receipt_key=NEW.receipt_key;
            END;
            """;
        await ddl.ExecuteNonQueryAsync(token);
        Import(db,tx,null,token);
    }

    // A bulk import is validated once, in the transaction that owns it.
    internal static void Import(SqliteConnection db,SqliteTransaction tx,long? character,CancellationToken token)
    {
        using var query=db.StoreCommand();query.Transaction=tx;
        query.CommandText="SELECT character_id,receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries";
        if(character is {} id)
        {
            query.CommandText+=" WHERE character_id=$id";
            query.Parameters.AddWithValue("$id",id);
        }
        using var insert=Writer(db,tx);
        using var rows=query.ExecuteReader();
        while(rows.Read())
        {
            token.ThrowIfCancellationRequested();
            var raw=(byte[])rows.GetValue(2);
            var receipt=StoredReceiptConverter.ReadEntry(rows.GetString(1),raw);
            Add(insert,rows.GetInt64(0),receipt,raw,Inspect(receipt));
        }
    }

    internal static SqliteCommand Writer(SqliteConnection db,SqliteTransaction tx)
    {
        var insert=db.StoreCommand();insert.Transaction=tx;
        insert.CommandText="INSERT INTO local_receipt_index VALUES($id,$key,$revision,$digest,$monster,$oculus)";
        insert.Parameters.Add("$id",SqliteType.Integer);
        insert.Parameters.Add("$key",SqliteType.Text);
        insert.Parameters.Add("$revision",SqliteType.Integer);
        insert.Parameters.Add("$digest",SqliteType.Blob);
        insert.Parameters.Add("$monster",SqliteType.Integer);
        insert.Parameters.Add("$oculus",SqliteType.Integer);
        return insert;
    }

    internal static (uint? Monster,bool Boss) Inspect(LocalRewardReceipt receipt)
        =>(Monster(receipt),receipt.ResultContains("\"OculusBossPolicy\""));

    internal static void Add(SqliteCommand insert,long character,LocalRewardReceipt receipt,byte[] raw,(uint? Monster,bool Boss) facts)
    {
        var fields=insert.Parameters;
        fields[0].Value=character;
        fields[1].Value=receipt.Key;
        fields[2].Value=receipt.Revision;
        fields[3].Value=SHA256.HashData(raw);
        fields[4].Value=(object?)facts.Monster??DBNull.Value;
        fields[5].Value=facts.Boss;
        if(insert.ExecuteNonQuery()!=1)throw new InvalidDataException("Receipt index was not persisted");
    }

    private static uint? Monster(LocalRewardReceipt value)
    {
        if(!value.Key.StartsWith("dungeon-death:",StringComparison.Ordinal))return null;
        // Unknown legacy formats are always candidates. The first-hunt reader
        // then checks the original input and reports malformed dependencies.
        try{return JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(value.Input)?.Code;}
        catch(JsonException){return null;}
    }
}