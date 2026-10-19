using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // One exact-byte memo per store; it is never owner or COMMIT evidence.
    private const int ReceiptJsonByteLimit=8*1024*1024;
    private const int ReceiptJsonBlockSize=64*1024;
    private const int ReceiptJsonSegmentLimit=128;
    private static readonly byte[] ReceiptJsonWhitespace=Encoding.ASCII.GetBytes(new string(' ',ReceiptJsonBlockSize));
    private sealed record ReceiptJson(ImmutableArray<ReadOnlyMemory<byte>> Segments,int Length,int End,int RetainedBytes,
        ImmutableDictionary<string,LocalRewardReceipt> Values);
    private sealed record ReceiptJsonWrite(byte[]? Utf8,int? PrefixLength=null);
    private ReceiptJson? _receiptJson;

    private async Task<SqliteConnection> OpenAssetsDatabase(CancellationToken token)
    {
        var db=await OpenLocal(token);
        try
        {
            // Bounded, read-only page mapping avoids repeatedly reading a large
            // receipt through SQLite's smaller page cache. Connection disposal
            // releases it; writes and synchronous COMMIT retain their settings.
            using var map=db.CreateCommand();map.CommandText="PRAGMA mmap_size=67108864";
            await map.ExecuteNonQueryAsync(token);return db;
        }
        catch{db.Dispose();throw;}
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(SqliteConnection db,SqliteTransaction transaction,
        long characterId,CancellationToken token)
    {
        var cached=Volatile.Read(ref _receiptJson);
        if(cached is not null)
        {
            // Incremental read also supports TEXT. Compare the durable UTF-8
            // without binding or copying the whole history into another value.
            using var blob=new SqliteBlob(db,"local_entry_characters","receipts_json",characterId,readOnly:true);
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
                    if(same)return(cached.Values,cached);
                }
                finally{ArrayPool<byte>.Shared.Return(buffer);}
            }
        }
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.CommandText="SELECT receipts_json FROM local_entry_characters WHERE id=$id";
        query.Parameters.AddWithValue("$id",characterId);
        token.ThrowIfCancellationRequested();
        return ReadReceiptJson((string)(query.ExecuteScalar()??throw new LocalEntryLeaseException()));
    }

    private (ImmutableDictionary<string,LocalRewardReceipt> Values,ReceiptJson? Memo) ReadReceiptJson(string text)
    {
        var values=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(text)
            ??throw new InvalidDataException("Saved reward receipts are absent");
        byte[] utf8=Encoding.UTF8.GetBytes(text);
        var memo=RememberReceiptJson(new([utf8],utf8.Length,Array.LastIndexOf(utf8,(byte)'}'),utf8.Length,values));return(values,memo);
    }

    private ReceiptJsonWrite WriteReceiptJson(ImmutableDictionary<string,LocalRewardReceipt> values,ReceiptJson? cached)
    {
        if(cached is not null && cached.Values.Count<=values.Count
            && cached.Values.All(pair=>values.TryGetValue(pair.Key,out var value)&&LocalItemRules.SameReceipt(pair.Value,value)))
        {
            if(cached.Values.Count==values.Count)return new(null);
            if(cached.Segments.Length<ReceiptJsonSegmentLimit)
            {
                var additions=values.Where(pair=>!cached.Values.ContainsKey(pair.Key)).ToDictionary();
                byte[] tail=JsonSerializer.SerializeToUtf8Bytes(additions);
                int start=cached.Values.Count==0?1:0;
                if(start==0)tail[0]=(byte)',';
                int end=checked(cached.End+tail.Length-start-1),length=PaddedReceiptLength(checked(end+1));
                byte[] suffix=new byte[length-cached.End];tail.AsSpan(start).CopyTo(suffix);
                suffix.AsSpan(tail.Length-start).Fill((byte)' ');
                var segments=ImmutableArray.CreateBuilder<ReadOnlyMemory<byte>>();int remaining=cached.End;
                foreach(var segment in cached.Segments)
                {
                    int count=Math.Min(remaining,segment.Length);if(count==0)break;
                    segments.Add(segment[..count]);remaining-=count;
                }
                segments.Add(tail.AsMemory(start));
                if(length>end+1)segments.Add(ReceiptJsonWhitespace.AsMemory(0,length-end-1));
                RememberReceiptJson(new(segments.ToImmutable(),length,end,checked(cached.RetainedBytes+tail.Length),values));
                // SQLite appends to the already revalidated bytes in this same
                // transaction. No full-history managed allocation or binding.
                return new(suffix,cached.End);
            }
        }
        byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(values);
        byte[] utf8=new byte[PaddedReceiptLength(encoded.Length)];encoded.CopyTo(utf8,0);
        utf8.AsSpan(encoded.Length).Fill((byte)' ');
        RememberReceiptJson(new([utf8],utf8.Length,encoded.Length-1,utf8.Length,values));return new(utf8);
    }

    private static int PaddedReceiptLength(int length)=>length<=ReceiptJsonByteLimit
        ?checked((length+ReceiptJsonBlockSize-1)/ReceiptJsonBlockSize*ReceiptJsonBlockSize):length;

    private ReceiptJson? RememberReceiptJson(ReceiptJson value)
    {
        var memo=value.RetainedBytes<=ReceiptJsonByteLimit && value.Length<=ReceiptJsonByteLimit?value:null;
        Volatile.Write(ref _receiptJson,memo);return memo;
    }
}
