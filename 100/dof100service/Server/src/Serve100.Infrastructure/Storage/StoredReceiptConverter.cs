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

    public override LocalRewardReceipt Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
    {
        if(reader.TokenType==JsonTokenType.StartObject)
            return JsonSerializer.Deserialize<LocalRewardReceipt>(ref reader)??throw new JsonException("Empty receipt");
        if(reader.TokenType!=JsonTokenType.String||!reader.TryGetBytesFromBase64(out var bytes)
            ||bytes.Length<=8||!bytes.AsSpan().StartsWith(Header))
            throw new JsonException("Invalid stored receipt header");
        // Every stored value is decoded once here, so damage is still reported on read, not on a later use.
        var receipt=JsonSerializer.Deserialize<LocalRewardReceipt>(Decode(bytes))??throw new JsonException("Empty stored receipt");
        if(receipt.Input is null||receipt.Result is null||receipt.Grants.IsDefault)throw new JsonException("Incomplete stored receipt");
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

    // Preserve unknown fields. Compress the original UTF-8, never a re-serialization
    // of the subset of properties understood by this server.
    internal static byte[] EncodeLegacy(string key,ReadOnlySpan<byte> raw)
    {
        _=ReadEntry(key,raw);
        if(raw[0]==(byte)'{'&&RunHistory(key)&&Pack(raw,true) is {} packed)
            return JsonSerializer.SerializeToUtf8Bytes(packed);
        return raw.ToArray();
    }

    internal static LocalRewardReceipt ReadEntry(string key,ReadOnlySpan<byte> raw)
    {
        var value=JsonSerializer.Deserialize<LocalRewardReceipt>(raw,Options);
        if(value is null||value.Key!=key||value.Packed is null&&(value.Input is null||value.Result is null||value.Grants.IsDefault))
            throw new InvalidDataException("Stored reward receipt differs from its business key or lacks a payload");
        return value;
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
