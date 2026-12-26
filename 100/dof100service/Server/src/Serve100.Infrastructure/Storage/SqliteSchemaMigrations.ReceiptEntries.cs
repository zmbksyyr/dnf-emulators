using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    // Both local-entry and the native players extension call this in their own
    // upgrade transaction. The catalog and version change together or not at all.
    internal static async Task UpgradeReceiptEntriesAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        using var sql=db.StoreCommand();sql.Transaction=tx;
        sql.CommandText="""
            SELECT name FROM sqlite_schema WHERE tbl_name='local_character_receipts'
                AND type IN ('trigger','index') AND sql IS NOT NULL LIMIT 1
            """;
        if(await sql.ExecuteScalarAsync(token) is string name)
            throw Invalid("custom receipt observer needs an explicit row migration: "+name);
        sql.CommandText="""
            SELECT 1 FROM local_entry_characters c LEFT JOIN local_character_receipts r ON r.character_id=c.id
                WHERE r.character_id IS NULL LIMIT 1
            """;
        if(await sql.ExecuteScalarAsync(token)!=null)throw Invalid("missing character receipt history");
        // Keep payloads in a rowid table. A WITHOUT ROWID index on 4 KiB pages
        // spills typical 1.3 KiB proofs to a separate overflow page per reward.
        sql.CommandText="""
            CREATE TABLE local_receipt_heads(
                character_id INTEGER PRIMARY KEY REFERENCES local_entry_characters(id),
                version INTEGER NOT NULL DEFAULT 0 CHECK(version>=0),
                stamp BLOB NOT NULL DEFAULT(randomblob(16)) CHECK(length(stamp)=16));
            CREATE TABLE local_receipt_entries(
                character_id INTEGER NOT NULL REFERENCES local_receipt_heads(character_id) ON DELETE CASCADE,
                receipt_key TEXT NOT NULL,
                receipt_json TEXT NOT NULL CHECK(typeof(receipt_json)='text' AND json_valid(receipt_json)),
                PRIMARY KEY(character_id,receipt_key));
            INSERT INTO local_receipt_heads(character_id) SELECT character_id FROM local_character_receipts;
            """;
        await sql.ExecuteNonQueryAsync(token);
        // Scan one owner's UTF-8 at a time. A duplicate key is an error, not last-writer-wins.
        sql.CommandText="SELECT character_id,CAST(receipts_json AS BLOB) FROM local_character_receipts";
        using(var rows=await sql.ExecuteReaderAsync(token))
        using(var insert=db.StoreCommand())
        {
            insert.Transaction=tx;
            insert.CommandText="INSERT INTO local_receipt_entries VALUES($id,$key,CAST($json AS TEXT))";
            insert.Parameters.Add("$id",SqliteType.Integer);
            insert.Parameters.Add("$key",SqliteType.Text);
            insert.Parameters.Add("$json",SqliteType.Blob);
            insert.Prepare();
            while(await rows.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();
                SplitHistory(insert,rows.GetInt64(0),(byte[])rows.GetValue(1),token);
            }
        }

        // Version counts all mutations, including nested trigger writes. The stamp
        // distinguishes a rolled back proposal from the next use of that version.
        // The aggregate view exists only for legacy exports and explicit imports.
        sql.CommandText="""
            DROP TRIGGER next_character_receipts_insert;
            DROP TABLE local_character_receipts;
            CREATE TRIGGER next_receipt_insert AFTER INSERT ON local_receipt_entries BEGIN
                UPDATE local_receipt_heads SET version=version+1,stamp=randomblob(16) WHERE character_id=NEW.character_id;
            END;
            CREATE TRIGGER next_receipt_update AFTER UPDATE ON local_receipt_entries BEGIN
                UPDATE local_receipt_heads SET version=version+1,stamp=randomblob(16)
                    WHERE character_id IN (NEW.character_id,OLD.character_id);
            END;
            CREATE TRIGGER next_receipt_delete AFTER DELETE ON local_receipt_entries BEGIN
                UPDATE local_receipt_heads SET version=version+1,stamp=randomblob(16) WHERE character_id=OLD.character_id;
            END;
            CREATE VIEW local_character_receipts AS
                SELECT h.character_id, (SELECT '{'||coalesce(group_concat(json_quote(receipt_key)||':'||receipt_json),'')||'}'
                    FROM local_receipt_entries e WHERE e.character_id=h.character_id) AS receipts_json
                FROM local_receipt_heads h;
            CREATE TRIGGER next_character_receipts_insert AFTER INSERT ON local_entry_characters BEGIN
                INSERT INTO local_receipt_heads(character_id) VALUES(NEW.id);
                SELECT RAISE(ABORT,'invalid initial receipt history') WHERE json_type(NEW.receipts_json)<>'object';
                INSERT INTO local_receipt_entries
                    SELECT NEW.id,key,CASE type WHEN 'text' THEN json_quote(value) ELSE value END
                    FROM json_each(NEW.receipts_json);
            END;
            CREATE TRIGGER next_receipt_replace INSTEAD OF UPDATE OF receipts_json ON local_character_receipts BEGIN
                SELECT RAISE(ABORT,'invalid receipt import') WHERE NEW.character_id IS NOT OLD.character_id
                    OR NEW.receipts_json IS NULL OR NOT json_valid(NEW.receipts_json) OR json_type(NEW.receipts_json)<>'object';
                DELETE FROM local_receipt_entries WHERE character_id=OLD.character_id;
                INSERT INTO local_receipt_entries
                    SELECT OLD.character_id,key,CASE type WHEN 'text' THEN json_quote(value) ELSE value END
                    FROM json_each(NEW.receipts_json);
            END;
            """;
        await sql.ExecuteNonQueryAsync(token);
    }

    private static void SplitHistory(SqliteCommand insert,long character,byte[] utf8,CancellationToken token)
    {
        var reader=new Utf8JsonReader(utf8);
        if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)throw Invalid("invalid character receipt history");
        insert.Parameters[0].Value=character;
        while(reader.Read()&&reader.TokenType!=JsonTokenType.EndObject)
        {
            token.ThrowIfCancellationRequested();
            var key=reader.GetString()!;
            reader.Read();
            int start=checked((int)reader.TokenStartIndex);
            reader.Skip();
            var raw=utf8.AsSpan(start,checked((int)reader.BytesConsumed-start));
            insert.Parameters[1].Value=key;
            insert.Parameters[2].Value=StoredReceiptConverter.EncodeLegacy(key,raw);
            if(insert.ExecuteNonQuery()!=1)throw Invalid("receipt migration failed to insert a permanent key");
        }
        if(reader.Read())throw Invalid("unexpected receipt history suffix");
    }
}
