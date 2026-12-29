using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalFavorStore
{
    private static ImmutableArray<LocalFavorRelation> FavorRows(Db sql,long owner)=>sql.Read("""
        SELECT npc_id,points,gifts_today,gift_day,colors FROM native_npc_favor WHERE character_id=@p0 ORDER BY npc_id
        """,r=>new LocalFavorRelation((uint)r.GetInt64(0),r.GetInt32(1),r.GetByte(2),r.GetString(3),
            r.IsDBNull(4)?[0,0,0,0]:[..(byte[])r.GetValue(4)]),owner).ToImmutableArray();

    public async Task<LocalFavorLoad> ReadFavorAsync(LocalAccountSnapshot account,bool withAssets,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var rows=FavorRows(sql,CompassOwner(sql,current));
            if(!withAssets)return new(rows,[],null);
            var completed=Challenges(sql,AdventureUid(sql,current.Account)).Where(c=>c.Completed).Select(c=>c.Id).ToImmutableHashSet();
            var assets=await ReadAssets(db,tx,current,token);
            LocalAssetsRules.Validate(assets,current);
            return new(rows,completed,assets);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("FavorQuery",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareFavorAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalFavorPlan plan,CancellationToken token)=>PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,favor:plan);

    private void SaveFavor(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,LocalFavorPlan plan)
    {
        var sql=new Db(db,tx);
        long owner=CompassOwner(sql,account);
        var row=plan.Current;
        var current=FavorRows(sql,owner).SingleOrDefault(r=>r.Npc==row.Npc);
        var now=OnlineClock.GetUtcNow();
        if((current is null)!=(plan.Previous is null)||current!=null&&plan.Previous is {} saved&&
            (current.Points!=saved.Points||current.Given!=saved.Given||current.Day!=saved.Day||!current.Colors.SequenceEqual(saved.Colors))
            ||plan.IsGift&&row.Day!=LocalFavorRules.Day(now))
            throw new InvalidDataException("好感记录已变化，请重新打开赠礼窗口。");
        sql.Execute("""
            INSERT INTO native_npc_favor(character_id,npc_id,points,gifts_today,gift_day,colors) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
            ON CONFLICT(character_id,npc_id) DO UPDATE SET points=excluded.points,gifts_today=excluded.gifts_today,
                gift_day=excluded.gift_day,colors=excluded.colors
            """,owner,row.Npc,row.Points,row.Given,row.Day,row.Colors.ToArray());
        if(plan.Challenges.IsEmpty)return;
        long uid=AdventureUid(sql,account.Account);
        foreach(ushort id in plan.Challenges)
        {
            sql.Execute("""
                INSERT INTO native_adventure_challenge(account_id,challenge_id,progress,completed,completed_order,completed_utc)
                SELECT @p0,@p1,1,1,coalesce(max(completed_order),0)+1,@p2 FROM native_adventure_challenge WHERE account_id=@p0
                ON CONFLICT(account_id,challenge_id) DO UPDATE SET progress=1,completed=1,
                    completed_order=excluded.completed_order,completed_utc=excluded.completed_utc WHERE completed=0
                """,uid,id,now.ToString("O"));
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("挑战状态已更新，请重新赠礼。");
        }
    }
}
