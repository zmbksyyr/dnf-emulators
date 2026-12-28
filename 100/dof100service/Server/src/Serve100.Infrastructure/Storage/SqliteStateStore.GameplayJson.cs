using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // Every snapshot walks the roster in order. A single memo evicts itself on
    // every row. Bound retention per store and keep collisions as cache misses.
    private const int GameplayJsonCharacterLimit=512*1024;
    private sealed record GameplayJsonMemo(ushort Character,string Json,ILocalItemTemplates? Templates,LocalGameplayProfile Profile,bool KnownOnly=false);
    // An account keeps up to eight or more characters here, so 128 slots thrashed from the 17th account on and every
    // save parsed the whole roster again. 512 covers about 64 full accounts.
    private readonly GameplayJsonMemo?[] _gameplayJson=new GameplayJsonMemo?[512];
    private LocalGameplayProfile ReadGameplayJson(ushort character,string json)
    {
        var templates=Volatile.Read(ref _weaponTemplates);
        var memo=Volatile.Read(ref _gameplayJson[character%_gameplayJson.Length]);
        // Character ID only picks a slot. Always compare the SQL value, even
        // after a rolled-back write or a same-length edit at the same revision.
        if(memo?.Character==character&&ReferenceEquals(memo.Templates,templates)&&memo.Json==json)return memo.Profile;
        var profile=json=="{}"?LocalGameplayProfile.Empty:JsonSerializer.Deserialize<LocalGameplayProfile>(json)
            ??throw new InvalidDataException("Gameplay aggregate is absent");
        return RememberGameplayJson(character,json,profile,templates);
    }
    private LocalGameplayProfile RememberGameplayJson(ushort character,string json,LocalGameplayProfile profile,ILocalItemTemplates? templates,
        bool knownOnly=false)
    {
        // Mapping an empty reservation set only cloned equal mailbox records.
        // Reuse the immutable profile itself when there is nothing to restore.
        var restored=profile.ReservedAssets().IsEmpty?profile:profile.MapReservedAssets(RestoreReservedWeapon);
        Volatile.Write(ref _gameplayJson[character%_gameplayJson.Length],
            json.Length<=GameplayJsonCharacterLimit?new(character,json,templates,restored,knownOnly):null);
        return restored;
    }

    // The caller already owns this connection/transaction and has fenced the
    // character. Unknown root fields stay opaque in storage, not mutable session state.
    private async Task<string> SerializeGameplayAsync(SqliteConnection db,SqliteTransaction transaction,
        ushort character,LocalGameplayProfile profile,CancellationToken token)
    {
        using var read=db.StoreCommand();read.Transaction=transaction;
        read.CommandText="SELECT gameplay_json FROM local_entry_characters WHERE id=$id";
        read.Parameters.AddWithValue("$id",character);
        string saved=await read.ExecuteScalarAsync(token) as string??throw new LocalEntryLeaseException();
        // This store wrote exactly this text itself without any unknown field, so there is nothing to carry over.
        if(Volatile.Read(ref _gameplayJson[character%_gameplayJson.Length]) is {KnownOnly:true} memo&&memo.Character==character&&memo.Json==saved)
            return Known(JsonSerializer.Serialize(profile));
        using var original=JsonDocument.Parse(saved);
        if(original.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Saved gameplay must be an object");
        var known=JsonSerializerOptions.Default.GetTypeInfo(typeof(LocalGameplayProfile)).Properties;
        var unknown=original.RootElement.EnumerateObject()
            .Where(field=>!known.Any(property=>property.Get is not null&&property.Name==field.Name)).ToArray();
        token.ThrowIfCancellationRequested();
        string serialized=JsonSerializer.Serialize(profile);
        if(unknown.Length==0)return Known(serialized);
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
        string result=Encoding.UTF8.GetString(buffer.GetBuffer(),0,checked((int)buffer.Length));
        RememberGameplayJson(character,result,profile,Volatile.Read(ref _weaponTemplates));
        if(db is NativeStorageSql.PlayersConnection)NativeSaveExport.RememberProfile(character,result,profile);
        return result;

        string Known(string json)
        {
            RememberGameplayJson(character,json,profile,Volatile.Read(ref _weaponTemplates),true);
            if(db is NativeStorageSql.PlayersConnection)NativeSaveExport.RememberProfile(character,json,profile);
            return json;
        }
    }
}
