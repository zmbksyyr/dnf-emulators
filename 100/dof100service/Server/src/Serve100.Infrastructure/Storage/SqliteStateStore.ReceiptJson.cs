using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // One immutable, exact-byte memo per store: <=8 MiB UTF-8 plus decoded
    // receipts. SQL compares the actual stored bytes inside every transaction;
    // this is never evidence of owner identity or of a successful COMMIT.
    private const int ReceiptJsonByteLimit=8*1024*1024;
    private const int ReceiptJsonBlockSize=64*1024;
    private sealed record ReceiptJson(byte[] Utf8,int End,ImmutableDictionary<string,LocalRewardReceipt> Values);
    private ReceiptJson? _receiptJson;

    private ImmutableDictionary<string,LocalRewardReceipt> ReadReceiptJson(string text)
    {
        var values=JsonSerializer.Deserialize<ImmutableDictionary<string,LocalRewardReceipt>>(text)
            ??throw new InvalidDataException("Saved reward receipts are absent");
        byte[] utf8=Encoding.UTF8.GetBytes(text);
        RememberReceiptJson(utf8,Array.LastIndexOf(utf8,(byte)'}'),values);return values;
    }

    private byte[] WriteReceiptJson(ImmutableDictionary<string,LocalRewardReceipt> values)
    {
        var cached=Volatile.Read(ref _receiptJson);
        byte[] utf8;int end;
        if(cached is not null && cached.Values.Count<=values.Count
            && cached.Values.All(pair=>values.TryGetValue(pair.Key,out var value)&&LocalItemRules.SameReceipt(pair.Value,value)))
        {
            if(cached.Values.Count==values.Count)return cached.Utf8;
            // Serialize only appended permanent facts, preserving the old bytes.
            var additions=values.Where(pair=>!cached.Values.ContainsKey(pair.Key)).ToDictionary();
            byte[] tail=JsonSerializer.SerializeToUtf8Bytes(additions);
            int separator=cached.Values.Count==0?0:1;
            int length=checked(cached.End+separator+tail.Length-1);
            utf8=AllocateReceiptJson(length);cached.Utf8.AsSpan(0,cached.End).CopyTo(utf8);
            if(separator!=0)utf8[cached.End]=(byte)',';
            tail.AsSpan(1).CopyTo(utf8.AsSpan(cached.End+separator));end=length-1;
        }
        else
        {
            byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(values);
            utf8=AllocateReceiptJson(encoded.Length);encoded.CopyTo(utf8,0);end=encoded.Length-1;
        }
        RememberReceiptJson(utf8,end,values);return utf8;
    }

    private static byte[] AllocateReceiptJson(int length)
    {
        // Legal trailing JSON whitespace keeps nearby append-only writes the
        // same size, allowing SQLite to retain unchanged overflow pages. Less
        // than one block of padding; no history is truncated or discarded.
        int capacity=length<=ReceiptJsonByteLimit?checked((length+ReceiptJsonBlockSize-1)/ReceiptJsonBlockSize*ReceiptJsonBlockSize):length;
        var bytes=new byte[capacity];bytes.AsSpan(length).Fill((byte)' ');return bytes;
    }

    private void RememberReceiptJson(byte[] utf8,int end,ImmutableDictionary<string,LocalRewardReceipt> values)
        =>Volatile.Write(ref _receiptJson,utf8.Length<=ReceiptJsonByteLimit?new(utf8,end,values):null);
}
