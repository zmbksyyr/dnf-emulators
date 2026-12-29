using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record TimedQuestDropBlessing(uint SourceItem,uint BonusPercent,long StartedAt,long ExpiresAt,string OperationKey)
{
    public bool Active(long now) => StartedAt<=now && now<ExpiresAt;
    public bool Supported => SourceItem==2600018 && BonusPercent==50 && StartedAt>0 && ExpiresAt>StartedAt
        && ExpiresAt-StartedAt==1800000 && !string.IsNullOrEmpty(OperationKey);
}

public sealed partial class SqliteInventoryStore
{
    public static void MigrateQuestDropBlessings(SqliteConnection connection,SqliteTransaction transaction)
    {
        using var q=connection.CreateCommand();q.Transaction=transaction;q.CommandText="""
CREATE TABLE IF NOT EXISTS character_quest_drop_blessing(
 account_id INTEGER NOT NULL,character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
 source_item INTEGER NOT NULL CHECK(source_item=2600018),bonus_percent INTEGER NOT NULL CHECK(bonus_percent=50),
 started_at INTEGER NOT NULL CHECK(started_at>0),expires_at INTEGER NOT NULL CHECK(expires_at=started_at+1800000),
 operation_key TEXT NOT NULL CHECK(length(operation_key)>0),PRIMARY KEY(account_id,character_id));
""";
        q.ExecuteNonQuery();
    }
    public TimedQuestDropBlessing? ReadQuestDropBlessing(long account,long character)
    {
        using var c=factory.Open();return ReadQuestDropBlessing(c,null,account,character);
    }
    public static TimedQuestDropBlessing? ReadQuestDropBlessing(SqliteConnection connection,SqliteTransaction? transaction,long account,long character)
    {
        using var q=connection.CreateCommand();q.Transaction=transaction;
        q.CommandText="SELECT source_item,bonus_percent,started_at,expires_at,operation_key FROM character_quest_drop_blessing WHERE account_id=$a AND character_id=$c";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        using var row=q.ExecuteReader();return row.Read()?new(checked((uint)row.GetInt64(0)),checked((uint)row.GetInt64(1)),row.GetInt64(2),row.GetInt64(3),row.GetString(4)):null;
    }
    public static bool ActivateQuestDropBlessing(SqliteConnection connection,SqliteTransaction transaction,long account,long character,
        TimedQuestDropBlessing? expected,TimedQuestDropBlessing next,long now)
    {
        if(!next.Supported || !next.Active(now))return false;
        var current=ReadQuestDropBlessing(connection,transaction,account,character);
        if(current!=expected || current?.Active(now)==true)return false;
        using var q=connection.CreateCommand();q.Transaction=transaction;
        q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE account_id=$a AND character_id=$c)";
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        if(Convert.ToInt64(q.ExecuteScalar())!=1)return false;
        q.CommandText="INSERT INTO character_quest_drop_blessing(account_id,character_id,source_item,bonus_percent,started_at,expires_at,operation_key) VALUES($a,$c,$i,$v,$s,$e,$k) ON CONFLICT(account_id,character_id) DO UPDATE SET source_item=excluded.source_item,bonus_percent=excluded.bonus_percent,started_at=excluded.started_at,expires_at=excluded.expires_at,operation_key=excluded.operation_key";
        q.Parameters.AddWithValue("$i",next.SourceItem);q.Parameters.AddWithValue("$v",next.BonusPercent);q.Parameters.AddWithValue("$s",next.StartedAt);
        q.Parameters.AddWithValue("$e",next.ExpiresAt);q.Parameters.AddWithValue("$k",next.OperationKey);return q.ExecuteNonQuery()==1;
    }
}