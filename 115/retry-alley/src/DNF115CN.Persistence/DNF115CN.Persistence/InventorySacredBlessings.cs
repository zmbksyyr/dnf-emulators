using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SacredBlessing(uint SourceItem,long StartedAt,long ExpiresAt,string OperationKey,string? RunId,string Status,int DeathGeneration,long UpdatedAt)
{
    public bool Supported => SourceItem==2600020 && StartedAt>0 && ExpiresAt-StartedAt==1200000
        && !string.IsNullOrEmpty(OperationKey) && (RunId is null || RunId.Length is >0 and <=200)
        && Status is "armed" or "spent" or "cleared" && DeathGeneration>=0 && UpdatedAt>=StartedAt
        && (Status!="spent" || RunId is not null && DeathGeneration>0);
    public bool Active(long now)=>Supported && Status=="armed" && StartedAt<=now && now<ExpiresAt;
}

public sealed partial class SqliteInventoryStore
{
    public static void MigrateSacredBlessings(SqliteConnection c,SqliteTransaction t)
    {
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="""
CREATE TABLE IF NOT EXISTS character_sacred_blessing(
 account_id INTEGER NOT NULL, character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 source_item INTEGER NOT NULL CHECK(source_item=2600020), started_at INTEGER NOT NULL CHECK(started_at>0),
 expires_at INTEGER NOT NULL CHECK(expires_at=started_at+1200000), operation_key TEXT NOT NULL CHECK(length(operation_key)>0),
 run_id TEXT, status TEXT NOT NULL CHECK(status IN ('armed','spent','cleared')),
 death_generation INTEGER NOT NULL CHECK(death_generation>=0), updated_at INTEGER NOT NULL CHECK(updated_at>=started_at),
 PRIMARY KEY(account_id,character_id),CHECK(run_id IS NULL OR length(run_id) BETWEEN 1 AND 200),
 CHECK(status<>'spent' OR (run_id IS NOT NULL AND death_generation>0)));
""";q.ExecuteNonQuery();
    }
    public SacredBlessing? ReadSacredBlessing(long account,long character)
    {using var c=factory.Open();return ReadSacredBlessing(c,null,account,character);}
    public static SacredBlessing? ReadSacredBlessing(SqliteConnection c,SqliteTransaction? t,long account,long character)
    {
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="SELECT source_item,started_at,expires_at,operation_key,run_id,status,death_generation,updated_at FROM character_sacred_blessing WHERE account_id=$a AND character_id=$c";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);using var r=q.ExecuteReader();
        return r.Read()?new(checked((uint)r.GetInt64(0)),r.GetInt64(1),r.GetInt64(2),r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetInt64(7)):null;
    }
    private static bool WriteSacredBlessing(SqliteConnection c,SqliteTransaction t,long account,long character,SacredBlessing? expected,SacredBlessing next)
    {
        if(!next.Supported || ReadSacredBlessing(c,t,account,character)!=expected)return false;
        using var q=c.CreateCommand();q.Transaction=t;q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);if(Convert.ToInt64(q.ExecuteScalar())!=1)return false;
        q.CommandText="INSERT INTO character_sacred_blessing(account_id,character_id,source_item,started_at,expires_at,operation_key,run_id,status,death_generation,updated_at) VALUES($a,$c,$i,$s,$e,$k,$r,$v,$g,$u) ON CONFLICT(account_id,character_id) DO UPDATE SET source_item=excluded.source_item,started_at=excluded.started_at,expires_at=excluded.expires_at,operation_key=excluded.operation_key,run_id=excluded.run_id,status=excluded.status,death_generation=excluded.death_generation,updated_at=excluded.updated_at";
        q.Parameters.AddWithValue("$i",next.SourceItem);q.Parameters.AddWithValue("$s",next.StartedAt);q.Parameters.AddWithValue("$e",next.ExpiresAt);q.Parameters.AddWithValue("$k",next.OperationKey);q.Parameters.AddWithValue("$r",(object?)next.RunId??DBNull.Value);q.Parameters.AddWithValue("$v",next.Status);q.Parameters.AddWithValue("$g",next.DeathGeneration);q.Parameters.AddWithValue("$u",next.UpdatedAt);return q.ExecuteNonQuery()==1;
    }
    public static bool ActivateSacredBlessing(SqliteConnection c,SqliteTransaction t,long account,long character,SacredBlessing? expected,SacredBlessing next,long now)
        =>next.Active(now) && next.Status=="armed" && next.DeathGeneration==0 && expected?.Active(now)!=true && WriteSacredBlessing(c,t,account,character,expected,next);
    public bool TransitionSacredBlessing(long account,long character,string? previousRun,string? nextRun,long now)
    {
        if(previousRun==nextRun)return true;
        using var c=factory.Open();using var t=c.BeginTransaction(deferred:false);var expected=ReadSacredBlessing(c,t,account,character);
        if(expected is null || !expected.Active(now))return true;
        var next=expected with{UpdatedAt=now};
        if(expected.RunId is null && previousRun is null && nextRun is not null)next=next with{RunId=nextRun};
        else if(previousRun is not null || expected.RunId is not null && expected.RunId!=nextRun)next=next with{Status="cleared"};
        else return true;
        if(!WriteSacredBlessing(c,t,account,character,expected,next))return false;t.Commit();return true;
    }
    public bool RedeemSacredBlessing(long account,long character,SacredBlessing expected,string run,int generation,long now,AdventureCheckpoint? adventure=null,SpecialDungeonCheckpoint? specialDungeon=null)
    {
        SqliteAdventureStore.Validate(adventure);SqliteSpecialDungeonStore.ValidateUpdate(specialDungeon);
        if(adventure is not null && specialDungeon is not null)throw new ArgumentException("Ambiguous sacred blessing checkpoint");
        if(!expected.Active(now) || expected.RunId!=run || generation<=0)return false;
        using var c=factory.Open();using var t=c.BeginTransaction(deferred:false);
        if(!WriteSacredBlessing(c,t,account,character,expected,expected with{Status="spent",DeathGeneration=generation,UpdatedAt=now}))return false;
        if(adventure is not null && !SqliteAdventureStore.Apply(c,t,character,adventure))return false;
        if(specialDungeon is not null && !SqliteSpecialDungeonStore.ApplyUpdate(c,t,account,character,specialDungeon))return false;
        t.Commit();return true;
    }
}
