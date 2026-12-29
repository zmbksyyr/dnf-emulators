using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record DivineProtection(uint SourceItem,long StartedAt,long ExpiresAt,string OperationKey)
{
    public bool Supported => SourceItem==2600027 && StartedAt>0 && ExpiresAt-StartedAt==3000 && !string.IsNullOrEmpty(OperationKey);
    public bool Active(long now)=>Supported && StartedAt<=now && now<ExpiresAt;
}

public sealed partial class SqliteInventoryStore
{
    public static void MigrateDivineProtections(SqliteConnection c,SqliteTransaction t)
    {
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="""
CREATE TABLE IF NOT EXISTS character_divine_protection(
 account_id INTEGER NOT NULL, character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 source_item INTEGER NOT NULL CHECK(source_item=2600027), started_at INTEGER NOT NULL CHECK(started_at>0),
 expires_at INTEGER NOT NULL CHECK(expires_at=started_at+3000), operation_key TEXT NOT NULL CHECK(length(operation_key)>0),
 PRIMARY KEY(account_id,character_id));
""";q.ExecuteNonQuery();
    }
    public DivineProtection? ReadDivineProtection(long account,long character)
    {using var c=factory.Open();return ReadDivineProtection(c,null,account,character);}
    public static DivineProtection? ReadDivineProtection(SqliteConnection c,SqliteTransaction? t,long account,long character)
    {
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="SELECT source_item,started_at,expires_at,operation_key FROM character_divine_protection WHERE account_id=$a AND character_id=$c";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);using var r=q.ExecuteReader();
        return r.Read()?new(checked((uint)r.GetInt64(0)),r.GetInt64(1),r.GetInt64(2),r.GetString(3)):null;
    }
    public static bool ActivateDivineProtection(SqliteConnection c,SqliteTransaction t,long account,long character,DivineProtection? expected,DivineProtection next,long now)
    {
        if(!next.Active(now) || expected?.Active(now)==true || ReadDivineProtection(c,t,account,character)!=expected)return false;
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);if(Convert.ToInt64(q.ExecuteScalar())!=1)return false;
        q.CommandText="INSERT INTO character_divine_protection(account_id,character_id,source_item,started_at,expires_at,operation_key) VALUES($a,$c,$i,$s,$e,$k) ON CONFLICT(account_id,character_id) DO UPDATE SET source_item=excluded.source_item,started_at=excluded.started_at,expires_at=excluded.expires_at,operation_key=excluded.operation_key";
        q.Parameters.AddWithValue("$i",next.SourceItem);q.Parameters.AddWithValue("$s",next.StartedAt);q.Parameters.AddWithValue("$e",next.ExpiresAt);q.Parameters.AddWithValue("$k",next.OperationKey);return q.ExecuteNonQuery()==1;
    }
}