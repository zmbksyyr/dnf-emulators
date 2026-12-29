using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>Persistence-only stores for adventure-state records. Protocol encoding is handled separately.</summary>
public sealed class SqliteAdventureStateStore(SqliteConnectionFactory factory)
{
    public CrimsonMineRecord? FindCrimson(long account, string period)
    {
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand();
        q.CommandText = "SELECT revision,payload FROM account_crimson_mine WHERE account_id=$a AND period=$p"; q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$p", period);
        using SqliteDataReader r = q.ExecuteReader(); return r.Read() ? new CrimsonMineRecord(account, period, r.GetInt64(0), (byte[])r[1]) : null;
    }

    public bool SaveCrimson(CrimsonMineRecord record)
    {
        if (record.AccountId <= 0 || string.IsNullOrWhiteSpace(record.Period) || record.Period.Length > 128 || record.Revision < 0 || record.Payload is null || record.Payload.Length is < 1 or > 2097152) throw new ArgumentException("Invalid crimson mine state");
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand();
        q.CommandText = "INSERT INTO account_crimson_mine(account_id,period,revision,payload) VALUES($a,$p,$r,$b) ON CONFLICT(account_id,period) DO UPDATE SET revision=excluded.revision,payload=excluded.payload"; q.Parameters.AddWithValue("$a", record.AccountId); q.Parameters.AddWithValue("$p", record.Period); q.Parameters.AddWithValue("$r", record.Revision); q.Parameters.AddWithValue("$b", record.Payload); return q.ExecuteNonQuery() == 1;
    }

    public ParadoxStateRecord? FindParadox(long account)
    {
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand(); q.CommandText = "SELECT revision,rules_hash,region,payload FROM account_paradox_state WHERE account_id=$a"; q.Parameters.AddWithValue("$a", account); using SqliteDataReader r = q.ExecuteReader(); return r.Read() ? new ParadoxStateRecord(account, r.GetInt64(0), r.GetString(1), checked((byte)r.GetInt32(2)), (byte[])r[3]) : null;
    }

    public bool SaveParadox(ParadoxStateRecord record)
    {
        if (record.AccountId <= 0 || record.Revision < 0 || record.RulesHash is null || record.RulesHash.Length != 64 || record.Payload is null || record.Payload.Length is < 1 or > 2097152) throw new ArgumentException("Invalid paradox state");
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand(); q.CommandText = "INSERT INTO account_paradox_state(account_id,revision,rules_hash,region,payload) VALUES($a,$r,$h,$g,$b) ON CONFLICT(account_id) DO UPDATE SET revision=excluded.revision,rules_hash=excluded.rules_hash,region=excluded.region,payload=excluded.payload"; q.Parameters.AddWithValue("$a", record.AccountId); q.Parameters.AddWithValue("$r", record.Revision); q.Parameters.AddWithValue("$h", record.RulesHash); q.Parameters.AddWithValue("$g", record.Region); q.Parameters.AddWithValue("$b", record.Payload); return q.ExecuteNonQuery() == 1;
    }

    public CharacterProficiencyRecord? FindProficiency(long account, long character)
    {
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand(); q.CommandText = "SELECT p.character_id,p.level,p.experience FROM character_proficiency p JOIN character c USING(character_id) WHERE p.character_id=$c AND c.account_id=$a"; q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character); using SqliteDataReader r = q.ExecuteReader(); return r.Read() ? new CharacterProficiencyRecord(r.GetInt64(0), r.GetInt32(1), r.GetInt64(2)) : null;
    }

    public bool SaveProficiency(long account, CharacterProficiencyRecord record)
    {
        if (record.CharacterId <= 0 || record.Level < 0 || record.Experience < 0) throw new ArgumentException("Invalid proficiency");
        using SqliteConnection c = factory.Open(); using SqliteCommand q = c.CreateCommand(); q.CommandText = "INSERT INTO character_proficiency(character_id,level,experience) SELECT $c,$l,$e WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a) ON CONFLICT(character_id) DO UPDATE SET level=excluded.level,experience=excluded.experience"; q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", record.CharacterId); q.Parameters.AddWithValue("$l", record.Level); q.Parameters.AddWithValue("$e", record.Experience); return q.ExecuteNonQuery() == 1;
    }
}
