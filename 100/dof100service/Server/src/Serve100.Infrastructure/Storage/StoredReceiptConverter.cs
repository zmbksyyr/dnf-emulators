using System.Buffers.Binary;
using System.Buffers.Text;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// Only the SQLite history uses this codec. Receipts embedded in proofs, native
// exports and protocol payloads keep the original canonical JSON representation.
internal sealed class StoredReceiptConverter : JsonConverter<LocalRewardReceipt>
{
    internal static readonly JsonSerializerOptions Options=new(){Converters={new StoredReceiptConverter()}};
    private const int Limit=2*1024*1024;
    private static ReadOnlySpan<byte> Header=>"SR01"u8;
    private static bool CanPack(int length)=>length is >=256 and <=Limit;
    private static int EncodedLength(int length)=>Base64.GetMaxEncodedToUtf8Length(length)+2; // JSON quotes
    private static bool RunHistory(string key)=>key.StartsWith("dungeon-",StringComparison.Ordinal)
        ||key.StartsWith("pet-",StringComparison.Ordinal)||key.StartsWith("ozma-",StringComparison.Ordinal)
        ||key.StartsWith("oculus-",StringComparison.Ordinal)||key.StartsWith("tournament-",StringComparison.Ordinal)
        ||key.StartsWith("abaddon-",StringComparison.Ordinal)||key.StartsWith("ruby-",StringComparison.Ordinal);

    internal static bool Uncompressed(LocalRewardReceipt row)=>row.Packed is null&&row.RetainedBytes>=1024&&RunHistory(row.Key);

    public override LocalRewardReceipt Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        if(reader.TokenType==JsonTokenType.StartObject)
            return JsonSerializer.Deserialize<LocalRewardReceipt>(ref reader)??throw new JsonException("Empty receipt");
        if(reader.TokenType!=JsonTokenType.String||!reader.TryGetBytesFromBase64(out var bytes)
            ||bytes.Length<=8||!bytes.AsSpan().StartsWith(Header))
            throw new JsonException("Invalid stored receipt header");
        // Every stored value is decoded once here, so damage is still reported on read, not on a later use.
        var receipt=JsonSerializer.Deserialize<LocalRewardReceipt>(Decode(bytes))??throw new JsonException("Empty stored receipt");
        receipt.Pack(bytes,Unpack);return receipt;
    }

    private static readonly Func<byte[],LocalRewardReceipt> Unpack=bytes=>
        JsonSerializer.Deserialize<LocalRewardReceipt>(Decode(bytes))??throw new JsonException("Empty stored receipt");

    private static byte[] Decode(byte[] bytes)
    {
        int size=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
        if(size is <1 or >Limit)throw new JsonException("Invalid stored receipt length");
        byte[] raw=new byte[size];
        using var decoder=new BrotliDecoder();
        if(decoder.Decompress(bytes.AsSpan(8),raw,out int consumed,out int written)!=System.Buffers.OperationStatus.Done
            ||written!=size||consumed!=bytes.Length-8)throw new JsonException("Invalid compressed receipt");
        return raw;
    }

    public override void Write(Utf8JsonWriter writer,LocalRewardReceipt value,JsonSerializerOptions options)
    {
        if(!RunHistory(value.Key)){JsonSerializer.Serialize(writer,value);return;}
        if(value.Packed is {} saved){writer.WriteBase64StringValue(saved);return;}
        var raw=JsonSerializer.SerializeToUtf8Bytes(value);
        if(Pack(raw,false) is not {} packed){writer.WriteRawValue(raw,skipInputValidation:true);return;}
        writer.WriteBase64StringValue(packed);
        // The caller's own instance gives up its expanded text; its content does not change.
        value.Pack(packed,Unpack);
    }

    // Scan packed strings and small values without materializing the history. Replace only
    // legacy objects that shrink, preserving all other bytes, including the append reserve.
    internal static byte[]? Compact(byte[] utf8,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var reader=new Utf8JsonReader(utf8);
        if(!reader.Read()||reader.TokenType!=JsonTokenType.StartObject)
            throw new InvalidOperationException("Stored receipt history must be an object");
        List<(int Start,int End,byte[] Packed)>? changes=null;
        int length=utf8.Length;
        while(reader.Read()&&reader.TokenType!=JsonTokenType.EndObject)
        {
            token.ThrowIfCancellationRequested();
            var property=reader;
            reader.Read();
            int start=checked((int)reader.TokenStartIndex);
            reader.Skip();
            int end=checked((int)reader.BytesConsumed);
            if(reader.TokenType!=JsonTokenType.EndObject||!CanPack(end-start))continue;
            string name=property.GetString()!;
            if(!RunHistory(name))continue;
            var raw=utf8.AsMemory(start,end-start);
            using var value=JsonDocument.Parse(raw);
            if(!value.RootElement.TryGetProperty("Key",out var key)||key.ValueKind!=JsonValueKind.String||!key.ValueEquals(name))continue;
            if(Pack(raw.Span,true) is not {} packed)continue;
            (changes??=[]).Add((start,end,packed));
            length-=raw.Length-EncodedLength(packed.Length);
        }
        // Read through the trailing whitespace so malformed suffixes still fail.
        if(reader.Read())throw new JsonException("Unexpected data after stored receipt history");
        token.ThrowIfCancellationRequested();
        if(changes is null)return null;
        byte[] result=new byte[length];
        int source=0,target=0;
        foreach(var (start,end,packed) in changes)
        {
            token.ThrowIfCancellationRequested();
            utf8.AsSpan(source,start-source).CopyTo(result.AsSpan(target));
            target+=start-source;
            result[target++]=(byte)'"';
            if(Base64.EncodeToUtf8(packed,result.AsSpan(target),out _,out int written)!=System.Buffers.OperationStatus.Done)
                throw new InvalidDataException("Stored receipt encoding failed");
            target+=written;
            result[target++]=(byte)'"';
            source=end;
        }
        utf8.AsSpan(source).CopyTo(result.AsSpan(target));
        return result;
    }

    private static byte[]? Pack(ReadOnlySpan<byte> raw,bool verify)
    {
        if(CanPack(raw.Length))
        {
            // Count the JSON quotes and base64 rounding before accepting a compressed value.
            byte[] buffer=new byte[raw.Length*3/4];
            if(BrotliEncoder.TryCompress(raw,buffer.AsSpan(8),out int written,quality:2,window:18)
                &&EncodedLength(written+8)<raw.Length)
            {
                Header.CopyTo(buffer);
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4),raw.Length);
                byte[] packed=buffer[..(written+8)];
                if(verify&&!Decode(packed).AsSpan().SequenceEqual(raw))
                    throw new InvalidDataException("Stored receipt verification failed");
                return packed;
            }
        }
        return null;
    }
}
