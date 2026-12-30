using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private readonly record struct ReceiptHead(long Version,Guid Stamp)
    {
        public void CheckAppend(ReceiptHead before,int count)
        {
            if(Version!=checked(before.Version+count)||(Stamp==before.Stamp)!=(count==0))
                throw new InvalidDataException("Unexpected receipt mutation while committing rewards");
        }
    }

    private sealed record ReceiptAppend(ReceiptHead Before,int Count,ImmutableDictionary<string,LocalRewardReceipt> Values);

    private sealed record ReceiptSnapshot(ReceiptHead Head,WeakReference<ImmutableDictionary<string,LocalRewardReceipt>> Values);
    // A session already owns its immutable snapshot. This index neither owns payloads
    // nor depends on which SQLite connection last wrote some other player's save.
    private readonly ConcurrentDictionary<long,ReceiptSnapshot> _receiptSnapshots=new();

    public async ValueTask<bool> ReceiptsCurrentAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!assets.Current(account)||account.AssetRevision!=assets.AccountRevision
            ||!_receiptSnapshots.TryGetValue(assets.CharacterId,out var snapshot)
            ||!snapshot.Values.TryGetTarget(out var values)||!ReferenceEquals(values,assets.Receipts))return false;
        // Check the lease and the ledger in the same SQLite statement. A GM edit can
        // change the receipt stamp without changing the character's revision.
        try
        {
            using var db=await OpenLocal(token,readOnly:true);
            using var query=db.StoreCommand();
            query.CommandText="""
                SELECT h.version,h.stamp FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                JOIN local_receipt_heads h ON h.character_id=c.id
                WHERE a.account=$account AND a.owner=$owner AND a.epoch=$epoch AND a.phase=$phase
                  AND c.id=$id AND c.revision=$revision AND a.asset_revision=$shared
                  AND a.cera=$cera AND a.cargo_gold=$cargo
                """;
            BindAccount(query);LocalExpected(query,account);
            query.Parameters.AddWithValue("$id",assets.CharacterId);
            query.Parameters.AddWithValue("$revision",assets.Revision);
            query.Parameters.AddWithValue("$shared",account.AssetRevision);
            query.Parameters.AddWithValue("$cera",account.Cera);
            query.Parameters.AddWithValue("$cargo",account.AccountCargoGold);
            using var row=await query.ExecuteReaderAsync(token);
            if(!await row.ReadAsync(token))throw new LocalEntryLeaseException();
            return snapshot.Head==new ReceiptHead(row.GetInt64(0),new Guid((byte[])row.GetValue(1)));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("ReceiptHead",ex);}
    }

    private static ReceiptHead ReadHead(SqliteConnection db,SqliteTransaction tx,long character)
    {
        using var query=db.StoreCommand();query.Transaction=tx;
        query.CommandText="SELECT version,stamp FROM local_receipt_heads WHERE character_id=$id";
        query.Parameters.AddWithValue("$id",character);
        using var row=query.ExecuteReader();
        if(!row.Read())throw new LocalEntryLeaseException();
        return new(row.GetInt64(0),new Guid((byte[])row.GetValue(1)));
    }

    private ImmutableDictionary<string,LocalRewardReceipt> ReadReceipts(SqliteConnection db,SqliteTransaction tx,
        long character,ReceiptHead head,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(_receiptSnapshots.TryGetValue(character,out var live)&&live.Head==head&&live.Values.TryGetTarget(out var values))
            return values;
        using var query=db.StoreCommand();query.Transaction=tx;
        query.CommandText="""
            SELECT e.receipt_key,i.revision,i.digest,i.monster,i.oculus
              FROM local_receipt_entries e LEFT JOIN local_receipt_index i
                ON i.character_id=e.character_id AND i.receipt_key=e.receipt_key
             WHERE e.character_id=$id
            """;
        query.Parameters.AddWithValue("$id",character);
        var result=ImmutableDictionary.CreateBuilder<string,LocalRewardReceipt>(StringComparer.Ordinal);
        Func<string,byte[],LocalRewardReceipt> load=(key,digest)=>LoadIndexed(character,key,digest);
        int missing=0;
        using(var rows=query.ExecuteReader())
        while(rows.Read())
        {
            token.ThrowIfCancellationRequested();
            if(rows.IsDBNull(1)){missing++;continue;}
            string key=rows.GetString(0);
            result.Add(key,LocalRewardReceipt.Indexed(key,rows.GetInt64(1),(byte[])rows.GetValue(2),
                rows.IsDBNull(3)?null:checked((uint)rows.GetInt64(3)),rows.GetBoolean(4),load));
        }
        // Imports made through a legacy tool have no verified projection.
        // Validate all such records in one cursor on this same snapshot.
        if(missing!=0)
        {
            query.CommandText="""
                SELECT receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries
                WHERE character_id=$id AND receipt_key IN (
                    SELECT receipt_key FROM local_receipt_entries WHERE character_id=$id
                    EXCEPT SELECT receipt_key FROM local_receipt_index WHERE character_id=$id)
                """;
            ReadEntriesInto(query,token,result);
        }
        values=result.ToImmutable();
        _receiptSnapshots[character]=new(head,new(values));
        return values;
    }

    private const string ReadOne="SELECT CAST(receipt_json AS BLOB) FROM local_receipt_entries WHERE character_id=$id AND receipt_key=$key";

    // No connection, transaction or WAL reader survives the individual lookup.
    // A per-entry digest survives unrelated appends and rejects a newer value
    // substituted under the same business key since the snapshot was read.
    private LocalRewardReceipt LoadIndexed(long character,string key,byte[] digest)
    {
        using var db=NewStoreConnection();db.Open();
        using var query=db.StoreCommand();query.CommandText=ReadOne;
        query.Parameters.AddWithValue("$id",character);
        query.Parameters.AddWithValue("$key",key);
        if(query.ExecuteScalar() is not byte[] bytes||!SHA256.HashData(bytes).AsSpan().SequenceEqual(digest))
            throw new InvalidDataException("Stored reward receipt was removed or changed after selection");
        return StoredReceiptConverter.ReadEntry(key,bytes);
    }

    internal static ImmutableDictionary<string,LocalRewardReceipt> ReadEntries(SqliteCommand query,CancellationToken token)
    {
        var result=ImmutableDictionary.CreateBuilder<string,LocalRewardReceipt>(StringComparer.Ordinal);
        ReadEntriesInto(query,token,result);
        return result.ToImmutable();
    }

    private static void ReadEntriesInto(SqliteCommand query,CancellationToken token,
        ImmutableDictionary<string,LocalRewardReceipt>.Builder result)
    {
        using var rows=query.ExecuteReader();
        while(rows.Read())
        {
            token.ThrowIfCancellationRequested();
            string key=rows.GetString(0);
            // All history queries project CAST(receipt_json AS BLOB). Decode before
            // stepping the cursor, without allocating a second copy of every payload.
            var bytes=SQLitePCL.raw.sqlite3_column_blob(rows.Handle!,1);
            result.Add(key,StoredReceiptConverter.ReadEntry(key,bytes));
        }
    }

    private static (LocalRewardReceipt Receipt,byte[] Bytes,(uint? Monster,bool Boss) Facts) EncodeReceipt(LocalRewardReceipt receipt)
        =>(receipt,JsonSerializer.SerializeToUtf8Bytes(receipt,StoredReceiptConverter.Options),SqliteReceiptIndex.Inspect(receipt));

    private static void AppendReceipts(SqliteConnection db,SqliteTransaction tx,long character,
        ImmutableDictionary<string,LocalRewardReceipt> values,ImmutableArray<string> keys,CancellationToken token)
    {
        if(keys.IsEmpty)return;
        AppendEncodedReceipts(db,tx,character,keys.Select(key=>EncodeReceipt(values[key])),token);
    }
    private static void AppendEncodedReceipts(SqliteConnection db,SqliteTransaction tx,long character,
        IEnumerable<(LocalRewardReceipt Receipt,byte[] Bytes,(uint? Monster,bool Boss) Facts)> entries,CancellationToken token)
    {
        using var index=SqliteReceiptIndex.Writer(db,tx);
        using var insert=db.StoreCommand();insert.Transaction=tx;
        insert.CommandText="INSERT INTO local_receipt_entries VALUES($id,$key,CAST($value AS TEXT))";
        insert.Parameters.AddWithValue("$id",character);
        var key=insert.Parameters.Add("$key",SqliteType.Text);
        var json=insert.Parameters.Add("$value",SqliteType.Blob);
        foreach(var (receipt,bytes,facts) in entries)
        {
            token.ThrowIfCancellationRequested();
            key.Value=receipt.Key;
            json.Value=bytes;
            if(insert.ExecuteNonQuery()!=1)throw new InvalidDataException("Missing permanent reward receipt");
            SqliteReceiptIndex.Add(index,character,receipt,bytes,facts);
        }
    }
}
