using System.Buffers.Binary;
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
        // The caller's own instance gives up its expanded text; its content does not change.
        if(WriteObject(writer,JsonSerializer.SerializeToUtf8Bytes(value),false) is {} packed)value.Pack(packed,Unpack);
    }

    // Repack individual legacy values directly, including unknown fields.
    // Keep existing compressed records opaque on subsequent shutdowns.
    internal static byte[] Compact(string text,CancellationToken token)
    {
        using var document=JsonDocument.Parse(text);
        using var output=new MemoryStream();
        using(var writer=new Utf8JsonWriter(output))
        {
            writer.WriteStartObject();
            foreach(var property in document.RootElement.EnumerateObject())
            {
                token.ThrowIfCancellationRequested();
                var value=property.Value;
                if(value.ValueKind==JsonValueKind.Object&&RunHistory(property.Name)
                    &&value.TryGetProperty("Key",out var key)&&key.ValueKind==JsonValueKind.String&&key.ValueEquals(property.Name))
                {
                    writer.WritePropertyName(property.Name);
                    WriteObject(writer,System.Text.Encoding.UTF8.GetBytes(value.GetRawText()),true);
                }
                else property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        return output.ToArray();
    }

    private static byte[]? WriteObject(Utf8JsonWriter writer,byte[] raw,bool verify)
    {
        if(raw.Length is >=256 and <=Limit)
        {
            // Bound the attempted write so the base64 result always saves space.
            byte[] buffer=new byte[raw.Length*3/4];
            if(BrotliEncoder.TryCompress(raw,buffer.AsSpan(8),out int written,quality:2,window:18))
            {
                Header.CopyTo(buffer);
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4),raw.Length);
                if(verify&&!Decode(buffer[..(written+8)]).AsSpan().SequenceEqual(raw))
                    throw new InvalidDataException("Stored receipt verification failed");
                byte[] packed=buffer[..(written+8)];
                writer.WriteBase64StringValue(packed);
                return packed;
            }
        }
        writer.WriteRawValue(raw,skipInputValidation:true);
        return null;
    }
}
