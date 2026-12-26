using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Large histories belong to the live assets snapshot. The cache can reuse
    // them while online without keeping the decoded object graph alive on logout.
    private const int StrongReceiptPayloadLimit=32*1024*1024;
    private const int ReceiptJsonBlockSize=64*1024;
    private const int ReceiptJsonSegmentLimit=128;
    private sealed record ReceiptJson(ImmutableArray<ReadOnlyMemory<byte>> Segments,int Length,int End,int RetainedBytes,
        ImmutableDictionary<string,LocalRewardReceipt> Values,long PayloadBytes=0)
    {
        private static long _nextId;
        internal long Id {get;}=Interlocked.Increment(ref _nextId);
    }
    private sealed record ReceiptJsonWrite(byte[]? Utf8,int? PrefixLength=null,int? InPlaceLength=null,long MemoId=0);
    // One entry per character: a single shared entry was evicted by every other online player, forcing a full
    // parse of the whole history on each write. Entries are compared with the durable bytes before use.
    private const long ReceiptJsonCacheLimit=96L*1024*1024;
    private readonly object _receiptJsonGate=new();
    private sealed record ReceiptCacheEntry(long Character,ReceiptJson Memo,
        WeakReference<ImmutableDictionary<string,LocalRewardReceipt>>? LiveValues);
    private readonly Dictionary<long,LinkedListNode<ReceiptCacheEntry>> _receiptJson=[];
    private readonly LinkedList<ReceiptCacheEntry> _receiptJsonOrder=new();
    private long _receiptJsonBytes;

    private async Task<SqliteConnection> OpenAssetsDatabase(CancellationToken token,bool separate=false)
    {
        var db=await OpenLocal(token,separate);
        try
        {
            // Bounded, read-only page mapping avoids repeatedly reading a large
            // receipt through SQLite's smaller page cache. Connection disposal
            // releases it; writes and synchronous COMMIT retain their settings.
            // Pages still in the WAL cannot be mapped. The default 2 MB cache is smaller than one long-lived
            // character's history, so every save evicted and reread all of it.
            using var map=db.StoreCommand();map.CommandText="PRAGMA mmap_size=67108864;PRAGMA cache_size=-16384";
            await map.ExecuteNonQueryAsync(token);return db;
        }
        catch{db.Dispose();throw;}
    }

    // TEMP belongs to the physical SQLite connection. Its proof rolls back with the row.
    // data_version invalidates other connections' commits, the delta triggers invalidate
    // this connection's SQL, and the only incremental writer advances the proof itself.
    private static bool VerifiedReceipt(SqliteConnection db,SqliteTransaction tx,long character,long memo)
    {
        if(db is not NativeStorageSql.PlayersConnection {TrackingWrites:true})return false;
        using var check=db.CreateCommand();check.Transaction=tx;
        check.CommandText="SELECT 1 FROM temp.s9a1_verified_receipts WHERE id=$id AND memo=$memo AND version=(SELECT data_version FROM pragma_data_version)";
        check.Parameters.AddWithValue("$id",character);check.Parameters.AddWithValue("$memo",memo);
        return check.ExecuteScalar() is 1L;
    }

    private static void RecordReceipt(SqliteConnection db,SqliteTransaction tx,long character,long memo)
    {
        if(db is not NativeStorageSql.PlayersConnection {TrackingWrites:true})return;
        using var mark=db.CreateCommand();mark.Transaction=tx;
        mark.CommandText="INSERT OR REPLACE INTO temp.s9a1_verified_receipts SELECT $id,$memo,data_version FROM pragma_data_version";
        mark.Parameters.AddWithValue("$id",character);mark.Parameters.AddWithValue("$memo",memo);
        mark.ExecuteNonQuery();
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(SqliteConnection db,SqliteTransaction transaction,
        long characterId,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cached=FindReceiptJson(characterId);
        if(cached is not null)
        {
            if(VerifiedReceipt(db,transaction,characterId,cached.Id))return(cached.Values,cached);
            // Incremental read also supports TEXT. Compare the durable UTF-8
            // without binding or copying the whole history into another value.
            using var blob=new SqliteBlob(db,db.ReceiptTable(),"receipts_json",characterId,readOnly:true);
            if(blob.Length==cached.Length)
            {
                byte[] buffer=ArrayPool<byte>.Shared.Rent(ReceiptJsonBlockSize);
                try
                {
                    bool same=true;
                    foreach(var segment in cached.Segments)
                    {
                        int offset=0;
                        while(offset<segment.Length)
                        {
                            token.ThrowIfCancellationRequested();
                            int count=Math.Min(buffer.Length,segment.Length-offset);
                            blob.ReadExactly(buffer.AsSpan(0,count));
                            if(!buffer.AsSpan(0,count).SequenceEqual(segment.Span.Slice(offset,count))){same=false;break;}
                            offset+=count;
                        }
                        if(!same)break;
                    }
                    if(same)
                    {
                        RecordReceipt(db,transaction,characterId,cached.Id);
                        return(cached.Values,cached);
                    }
                }
                finally{ArrayPool<byte>.Shared.Return(buffer);}
            }
        }
        using var query=db.StoreCommand();query.Transaction=transaction;
        query.CommandText="SELECT CAST(receipts_json AS BLOB) FROM local_character_receipts WHERE character_id=$id";
        query.Parameters.AddWithValue("$id",characterId);
        token.ThrowIfCancellationRequested();
        var read=ReadReceiptJson(characterId,(byte[])(query.ExecuteScalar()??throw new LocalEntryLeaseException()));
        if(read.Memo is {} memo)RecordReceipt(db,transaction,characterId,memo.Id);
        return read;
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(long character,byte[] utf8)
    {
        var values=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(utf8,StoredReceiptConverter.Options)
            ??throw new InvalidDataException("Saved reward receipts are absent");
        // 超出强引用上限的旧明文历史不缓存：下一次写入整份压缩，再按压缩后的大小缓存。
        if(values.Values.Any(StoredReceiptConverter.Uncompressed)&&ReceiptPayloadBytes(values.Values)>StrongReceiptPayloadLimit)return(values,null);
        var memo=RememberReceiptJson(character,new([utf8],utf8.Length,Array.LastIndexOf(utf8,(byte)'}'),utf8.Length,values));return(values,memo);
    }

    private ReceiptJsonWrite WriteReceiptJson(long character,ImmutableDictionary<string,LocalRewardReceipt> values,ReceiptJson? cached,
        ImmutableArray<string> newKeys)
    {
        // Gameplay already proved the append set and matched its starting snapshot
        // to the bytes in this transaction. Raid settlement supplies no such plan.
        if(cached is not null && (!newKeys.IsDefault || cached.Values.Count<=values.Count
            && cached.Values.All(pair=>values.TryGetValue(pair.Key,out var value)&&LocalItemRules.SameReceipt(pair.Value,value))))
        {
            if(cached.Values.Count==values.Count)return new(null);
            var previousTail=cached.Segments[^1];
            if(cached.Segments.Length>=ReceiptJsonSegmentLimit)
            {
                // Coalesce only the appended fragments. The first segment can be
                // tens of MiB of already verified, compressed legacy receipts.
                var first=cached.Segments[0];
                var rest=GC.AllocateUninitializedArray<byte>(cached.End-first.Length);
                int offset=0;
                for(int i=1;offset<rest.Length;i++)
                {
                    var part=cached.Segments[i].Span;
                    int count=Math.Min(part.Length,rest.Length-offset);
                    part[..count].CopyTo(rest.AsSpan(offset));offset+=count;
                }
                cached=cached with {Segments=[first,rest]};
            }
            var additions=newKeys.IsDefault?values.Where(pair=>!cached.Values.ContainsKey(pair.Key)).ToDictionary()
                :newKeys.ToDictionary(key=>key,key=>values[key]);
            byte[] tail=JsonSerializer.SerializeToUtf8Bytes(additions,StoredReceiptConverter.Options);
            int start=cached.Values.Count==0?1:0;
            if(start==0)tail[0]=(byte)',';
            int end=checked(cached.End+tail.Length-start-1);
            bool inPlace=end<cached.Length;
            int length=inPlace?cached.Length:PaddedReceiptLength(checked(end+1));
            int padding=length-end-1;
            // When the row fits, overwrite only the closing brace and the new JSON.
            // The unmodified whitespace can include legacy tabs and newlines.
            byte[] suffix=start==0?tail:tail[start..];
            if(!inPlace&&padding>0)
            {
                var padded=new byte[length-cached.End];
                suffix.CopyTo(padded,0);
                padded.AsSpan(suffix.Length).Fill((byte)' ');
                suffix=padded;
            }
            var segments=ImmutableArray.CreateBuilder<ReadOnlyMemory<byte>>();int remaining=cached.End;
            foreach(var segment in cached.Segments)
            {
                int count=Math.Min(remaining,segment.Length);if(count==0)break;
                segments.Add(segment[..count]);remaining-=count;
            }
            segments.Add(suffix.AsMemory(0,tail.Length-start));
            if(padding>0)segments.Add(inPlace?previousTail[^padding..]:suffix.AsMemory(suffix.Length-padding));
            var memo=RememberReceiptJson(character,new(segments.ToImmutable(),length,end,checked(cached.RetainedBytes+suffix.Length),values,
                cached.PayloadBytes+ReceiptPayloadBytes(additions.Values)));
            // SQLite appends to the already revalidated bytes in this same
            // transaction. No full-history managed allocation or binding.
            return new(suffix,cached.End,inPlace?length:null,memo?.Id??0);
        }
        byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(values,StoredReceiptConverter.Options);
        byte[] utf8=new byte[PaddedReceiptLength(encoded.Length)];encoded.CopyTo(utf8,0);
        utf8.AsSpan(encoded.Length).Fill((byte)' ');
        RememberReceiptJson(character,new([utf8],utf8.Length,encoded.Length-1,utf8.Length,values));return new(utf8);
    }

    // A resize rewrites the whole row. Rounding a multi-MiB legacy row up to
    // the nearest block sometimes left only a few bytes for the next save.
    // Reuse all existing whitespace first, then grow by ~3% up to 1 MiB.
    private static int PaddedReceiptLength(int length)
    {
        if(length>ReceiptJsonCacheLimit)return length;
        int reserve=Math.Min(length/32,1024*1024);
        return (int)Math.Min(ReceiptJsonCacheLimit,
            (length+reserve+ReceiptJsonBlockSize-1)/ReceiptJsonBlockSize*ReceiptJsonBlockSize);
    }

    private static bool TryWriteReceiptSuffix(SqliteConnection db,SqliteTransaction transaction,long character,
        ReceiptJsonWrite value,CancellationToken token)
    {
        if(value.InPlaceLength is not {} length||value.Utf8 is null||value.PrefixLength is not {} prefix)return false;
        // Incremental writes have no UPDATE trigger semantics. Preserve every
        // custom observer/index by retaining the ordinary SQL path when present.
        using(var schema=db.StoreCommand())
        {
            schema.Transaction=transaction;
            schema.CommandText="""
                SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE tbl_name='local_character_receipts'
                    AND type IN ('trigger','index') AND sql IS NOT NULL)
                    OR EXISTS(SELECT 1 FROM sqlite_temp_schema WHERE tbl_name='local_character_receipts'
                    AND type IN ('trigger','index') AND sql IS NOT NULL
                    AND name NOT IN ('s9a1_invalidate_receipt_INSERT','s9a1_invalidate_receipt_UPDATE','s9a1_invalidate_receipt_DELETE'))
                """;
            token.ThrowIfCancellationRequested();
            if(Convert.ToInt64(schema.ExecuteScalar())!=0)return false;
        }
        // The complete old bytes were checked in this writer transaction. Do
        // not resize: a length boundary retains the normal SQL append path.
        using(var blob=new SqliteBlob(db,db.ReceiptTable(),"receipts_json",character,readOnly:false))
        {
            if(blob.Length!=length)throw new LocalEntryLeaseException();
            token.ThrowIfCancellationRequested();blob.Position=prefix;blob.Write(value.Utf8);
        }
        // Blob IO preserves the TEXT storage class but does not run SQL CHECK. The prefix is the already validated
        // history without its closing brace, so only the appended part needs the native JSON check. Checking the
        // whole text again made every kill slower as a character's history grew.
        using var valid=db.StoreCommand();valid.Transaction=transaction;
        valid.CommandText="SELECT (SELECT typeof(receipts_json) FROM local_character_receipts WHERE character_id=$id)='text' AND json_valid($json)";
        byte[] appended=value.Utf8;
        valid.Parameters.AddWithValue("$json",appended[0]==(byte)','?"{"+Encoding.UTF8.GetString(appended,1,appended.Length-1)
            :"{"+Encoding.UTF8.GetString(appended));
        valid.Parameters.AddWithValue("$id",character);token.ThrowIfCancellationRequested();
        if(valid.ExecuteScalar() is not 1L)throw new InvalidDataException("Stored receipt history is not valid JSON text");
        return true;
    }

    private void SaveReceiptJson(SqliteConnection db,SqliteTransaction tx,long character,
        ImmutableDictionary<string,LocalRewardReceipt> values,ReceiptJson? before,CancellationToken token,ImmutableArray<string> newKeys=default)
    {
        // Compress the proofs without discarding weekly counters, claim keys or quest dependencies.
        var write=WriteReceiptJson(character,values,before,newKeys);
        if(write.Utf8 is null)return;
        if(write.InPlaceLength.HasValue && db is NativeStorageSql.PlayersConnection {TrackingWrites:true}
            && !VerifiedReceipt(db,tx,character,before!.Id))throw new LocalEntryLeaseException();
        if(TryWriteReceiptSuffix(db,tx,character,write,token))
        {
            RecordReceipt(db,tx,character,write.MemoId);
            return;
        }
        using var update=db.StoreCommand();update.Transaction=tx;
        string payload=write.InPlaceLength.HasValue
            ?"CAST(substr(CAST(receipts_json AS BLOB),1,$prefix)||$json||substr(CAST(receipts_json AS BLOB),$prefix+length($json)+1) AS TEXT)"
            :write.PrefixLength.HasValue?"CAST(substr(CAST(receipts_json AS BLOB),1,$prefix)||$json AS TEXT)":"CAST($json AS TEXT)";
        update.CommandText=$"UPDATE local_character_receipts SET receipts_json={payload} WHERE character_id=$id";
        update.Parameters.AddWithValue("$id",character);update.Parameters.AddWithValue("$json",write.Utf8);
        if(write.PrefixLength is {} prefix)update.Parameters.AddWithValue("$prefix",prefix);
        token.ThrowIfCancellationRequested();if(update.ExecuteNonQuery()!=1)throw new LocalEntryLeaseException();
    }

    private static bool CompactStoredHistories(SqliteConnection db,CancellationToken token)
    {
        bool changed=false;
        using var tx=db.BeginTransaction();
        using var query=db.StoreCommand();query.Transaction=tx;
        query.CommandText="SELECT character_id FROM local_character_receipts WHERE length(CAST(receipts_json AS BLOB))>=65536";
        var ids=new List<long>();
        using(var rows=query.ExecuteReader())while(rows.Read())ids.Add(rows.GetInt64(0));
        foreach(long id in ids)
        {
            token.ThrowIfCancellationRequested();
            query.CommandText="SELECT CAST(receipts_json AS BLOB) FROM local_character_receipts WHERE character_id=$id";
            query.Parameters.Clear();query.Parameters.AddWithValue("$id",id);
            var raw=(byte[])query.ExecuteScalar()!;
            if(StoredReceiptConverter.Compact(raw,token) is not {} packed)continue;
            query.CommandText="UPDATE local_character_receipts SET receipts_json=CAST($json AS TEXT) WHERE character_id=$id";
            query.Parameters.AddWithValue("$json",packed);
            if(query.ExecuteNonQuery()!=1)throw new InvalidDataException("Receipt owner changed during compaction");
            changed=true;
        }
        token.ThrowIfCancellationRequested();tx.CommitWrite();return changed;
    }

    private static long ReceiptPayloadBytes(IEnumerable<LocalRewardReceipt> rows)
    {
        long bytes=0;
        foreach(var row in rows)
        {
            bytes+=row.RetainedBytes;
            if(bytes>StrongReceiptPayloadLimit)break;
        }
        return bytes;
    }

    private ReceiptJson? RememberReceiptJson(long character,ReceiptJson value)
    {
        // Compressed values stay compressed in memory and count as such; plain values count their strings.
        // Appends already checked the old values, so only the new ones are counted there.
        // Weak and strong entries require the same durable proof or byte comparison.
        // Limit what the LRU itself retains, even for one character.
        if(value.PayloadBytes==0)value=value with {PayloadBytes=ReceiptPayloadBytes(value.Values.Values)};
        var entry=value.PayloadBytes>StrongReceiptPayloadLimit
            ?new ReceiptCacheEntry(character,value with {Values=ImmutableDictionary<string,LocalRewardReceipt>.Empty},new(value.Values))
            :new ReceiptCacheEntry(character,value,null);
        long cost=ReceiptJsonCost(entry);
        lock(_receiptJsonGate)
        {
            RemoveReceiptJson(character);
            if(cost>ReceiptJsonCacheLimit)return null;
            _receiptJson[character]=_receiptJsonOrder.AddFirst(entry);_receiptJsonBytes+=cost;
            while(_receiptJsonBytes>ReceiptJsonCacheLimit)RemoveReceiptJson(_receiptJsonOrder.Last!.Value.Character);
        }
        return value;
    }
    private static long ReceiptJsonCost(ReceiptCacheEntry entry)=>Math.Max(entry.Memo.Length,entry.Memo.RetainedBytes)
        +(entry.LiveValues is null?entry.Memo.PayloadBytes:0);
    private ReceiptJson? FindReceiptJson(long character)
    {
        lock(_receiptJsonGate)
        {
            if(!_receiptJson.TryGetValue(character,out var node))return null;
            var memo=node.Value.Memo;
            if(node.Value.LiveValues is {} live)
            {
                if(!live.TryGetTarget(out var values)){RemoveReceiptJson(character);return null;}
                memo=memo with {Values=values};
            }
            _receiptJsonOrder.Remove(node);_receiptJsonOrder.AddFirst(node);return memo;
        }
    }
    private void ClearReceiptJson(){lock(_receiptJsonGate){_receiptJson.Clear();_receiptJsonOrder.Clear();_receiptJsonBytes=0;}}
    private void RemoveReceiptJson(long character)
    {
        if(!_receiptJson.Remove(character,out var node))return;
        _receiptJsonOrder.Remove(node);_receiptJsonBytes-=ReceiptJsonCost(node.Value);
    }
}
