using System;
using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Realm IDs are configuration keys, never dropdown indexes. Reads the real
/// character schema; unknown realms have no fallback to the local realm.</summary>
public sealed class Cn115GuildCreateCharacters : IGuildCreateCharacters
{
    private readonly IReadOnlyDictionary<byte, SqliteConnectionFactory> realms;
    public Cn115GuildCreateCharacters(IReadOnlyDictionary<byte, SqliteConnectionFactory> realms)
    {
        var copy = new Dictionary<byte, SqliteConnectionFactory>();
        foreach (var pair in realms)
        {
            if (pair.Key is 0 or > 249 || pair.Value is null) throw new ArgumentException("Invalid configured guild realm", nameof(realms));
            copy.Add(pair.Key, pair.Value);
        }
        this.realms = copy;
    }
    public bool Supports(byte realm) => realms.ContainsKey(realm);
    public CharacterRecord? Find(byte realm, long account, long character) =>
        realms.TryGetValue(realm, out var factory) ? new SqliteCharacterStore(factory).Find(account, character) : null;
    public IReadOnlyList<CharacterRecord> FindExact(byte realm, string normalizedName)
    {
        var result = new List<CharacterRecord>();
        if (!realms.TryGetValue(realm, out var factory)) return result;
        using var connection = factory.Open();
        using var command = connection.CreateCommand();
        // LIMIT 2 preserves ambiguity rejection even if an imported schema lacks
        // the normal name uniqueness constraint. User text remains a parameter.
        command.CommandText = "SELECT account_id, character_id FROM character WHERE name=$name COLLATE BINARY LIMIT 2;";
        command.Parameters.AddWithValue("$name", normalizedName);
        var identities = new List<(long Account, long Character)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) identities.Add((reader.GetInt64(0), reader.GetInt64(1)));
        var store = new SqliteCharacterStore(factory);
        foreach (var identity in identities)
            if (store.Find(identity.Account, identity.Character) is { } row) result.Add(row);
        return result;
    }
}
