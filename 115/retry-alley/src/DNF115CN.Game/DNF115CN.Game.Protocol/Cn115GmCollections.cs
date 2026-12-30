#nullable enable
using System;
using System.Collections.Generic;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

// Read projections only: selecting a role must never create an optional module,
// reconcile a legacy title, or grant an achievement. No inventory bytes or owner data leave the store.
public sealed class Cn115GmCollections(SqliteConnectionFactory database)
{
    public sealed record Title(long ItemId, int? BookSlot, bool Registered);
    public sealed record Progress(int AchievementId, int? ProgressValue, long ClaimedLevels, long ClaimedPoints);
    public sealed record AccountView(int Reputation, IReadOnlyList<Progress> Items);
    public sealed record Result<T>(bool Owner, T? Data) where T : class;

    private Result<T> Read<T>(long account, long character, IReadOnlyList<string> tables,
        Func<SqliteCommand,T> project) where T : class
    {
        if(account<=0 || character<=0) return new(false,null);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=database.DatabasePath, Mode=SqliteOpenMode.ReadOnly, Pooling=false, DefaultTimeout=5
        }.ToString());
        db.Open();
        using var tx=db.BeginTransaction(deferred:true);
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        cmd.CommandText="SELECT 1 FROM character WHERE character_id=$c AND account_id=$a";
        if(cmd.ExecuteScalar() is null) return new(false,null);
        cmd.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name";
        var name=cmd.Parameters.Add("$name",SqliteType.Text);
        foreach(var table in tables)
        {
            name.Value=table;
            if(cmd.ExecuteScalar() is null) return new(true,null);
        }
        var result=project(cmd);
        tx.Commit();
        return new(true,result);
    }

    public Result<List<Title>> Titles(long account,long character) =>
        Read<List<Title>>(account,character,["cn115_character_title_book","character_item"],cmd=>
        {
            // Book ownership alone is not proof that a physical item is still in the book.
            cmd.Parameters.AddWithValue("$space",(int)Cn115TitleMoveCandidateStore.BookSpace);
            cmd.Parameters.AddWithValue("$max",Cn115TitleMoveCandidateStore.MaxSlot);
            cmd.CommandText="""
                WITH physical AS (
                    SELECT slot,item_id FROM character_item
                    WHERE character_id=$c AND space=$space AND slot BETWEEN 0 AND $max AND item_id>0
                ), registered AS (
                    SELECT item_id FROM cn115_character_title_book WHERE character_id=$c
                )
                SELECT p.item_id,p.slot,r.item_id IS NOT NULL FROM physical p LEFT JOIN registered r ON p.item_id=r.item_id
                UNION ALL
                SELECT r.item_id,NULL,1 FROM registered r WHERE NOT EXISTS(SELECT 1 FROM physical p WHERE p.item_id=r.item_id)
                ORDER BY 2,1
                """;
            using var r=cmd.ExecuteReader();var items=new List<Title>();
            while(r.Read()) items.Add(new(r.GetInt64(0),r.IsDBNull(1)?null:r.GetInt32(1),r.GetBoolean(2)));
            return items;
        });

    public Result<AccountView> Achievements(long account,long character) =>
        Read<AccountView>(account,character,Cn115AchievementSchema.Tables,cmd=>
        {
            cmd.CommandText="SELECT reputation FROM account_achievement_setting WHERE account_id=$a";
            int reputation=Convert.ToInt32(cmd.ExecuteScalar()??0);
            cmd.CommandText="""
                WITH p AS (SELECT achievement_id,progress FROM account_achievement_progress WHERE account_id=$a),
                     c AS (SELECT achievement_id,COUNT(*) levels,SUM(points) points FROM account_achievement_claim
                           WHERE account_id=$a GROUP BY achievement_id),
                     ids AS (SELECT achievement_id FROM p UNION SELECT achievement_id FROM c)
                SELECT ids.achievement_id,p.progress,COALESCE(c.levels,0),COALESCE(c.points,0)
                FROM ids LEFT JOIN p USING(achievement_id) LEFT JOIN c USING(achievement_id) ORDER BY ids.achievement_id
                """;
            using var r=cmd.ExecuteReader();var items=new List<Progress>();
            while(r.Read())items.Add(new(r.GetInt32(0),r.IsDBNull(1)?null:r.GetInt32(1),r.GetInt64(2),r.GetInt64(3)));
            return new(reputation,items);
        });
}
