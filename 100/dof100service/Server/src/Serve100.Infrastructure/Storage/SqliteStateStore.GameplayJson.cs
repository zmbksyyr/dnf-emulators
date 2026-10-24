using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // The caller already owns this connection/transaction and has fenced the
    // character. Unknown root fields stay opaque in storage, not mutable session state.
    private static async Task<string> SerializeGameplayAsync(SqliteConnection db,SqliteTransaction transaction,
        ushort character,LocalGameplayProfile profile,CancellationToken token)
    {
        using var read=db.CreateCommand();read.Transaction=transaction;
        read.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
        read.Parameters.AddWithValue("$id",character);
        string saved=await read.ExecuteScalarAsync(token) as string??throw new LocalEntryLeaseException();
        using var original=JsonDocument.Parse(saved);
        if(original.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Saved gameplay must be an object");
        var known=JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalGameplayProfile)).Properties;
        var unknown=original.RootElement.EnumerateObject()
            .Where(field=>!known.Any(property=>property.Get is not null&&property.Name==field.Name)).ToArray();
        token.ThrowIfCancellationRequested();
        string serialized=JsonSerializer.Serialize(profile);
        if(unknown.Length==0)return serialized;
        using var current=JsonDocument.Parse(serialized);
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // Replace each known root wholesale. Recursively merging old dictionaries
            // could revive removed quests, claimed attachments or cleared optional state.
            foreach(var field in current.RootElement.EnumerateObject())field.WriteTo(writer);
            foreach(var field in unknown)field.WriteTo(writer);
            writer.WriteEndObject();
        }
        token.ThrowIfCancellationRequested();
        return Encoding.UTF8.GetString(buffer.GetBuffer(),0,checked((int)buffer.Length));
    }
}
