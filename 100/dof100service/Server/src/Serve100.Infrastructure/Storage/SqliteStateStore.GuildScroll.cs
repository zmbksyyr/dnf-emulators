using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGuildScrollStore
{
    // 与公会仓库同样用 ID + 创建时间区分解散后重建的公会。只保存卷轴增量，真实通关仍归公会存档。
    public async Task<List<LocalGuildScrollTotal>> ReadGuildScrollsAsync(CancellationToken token)
    {
        List<LocalGuildScrollTotal> rows=[];
        if(_playersRoot is null)return rows;
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_scroll'") is not 1L)return rows;
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT guild,created,gate,SUM(uses) FROM s9a1_guild_scroll GROUP BY guild,created,gate";
        using var reader=cmd.ExecuteReader();
        while(reader.Read())rows.Add(new(checked((uint)reader.GetInt64(0)),reader.GetInt64(1),checked((uint)reader.GetInt64(2)),reader.GetInt32(3)));
        return rows;
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildScrollAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildScrollTotal expected,long nowMs,CancellationToken token)
    {
        if(_playersRoot is null||account.Selected==null)throw new InvalidDataException("Shared guild storage required");
        return PrepareGameplayChangeCore(account,before,account.Selected,next,null,token,onWrite:sql=>
        {
            sql.Execute("""
                CREATE TABLE IF NOT EXISTS s9a1_guild_scroll(
                  guild INTEGER NOT NULL,created INTEGER NOT NULL,gate INTEGER NOT NULL,actor INTEGER NOT NULL,
                  uses INTEGER NOT NULL CHECK(uses>0),ready_ms INTEGER NOT NULL,PRIMARY KEY(guild,created,gate,actor))
                """);
            long guild=expected.Guild,created=expected.Created,gate=expected.Gate,actor=account.Selected.Id;
            if(sql.Value("SELECT COALESCE(SUM(uses),0) FROM s9a1_guild_scroll WHERE guild=@p0 AND created=@p1 AND gate=@p2",
                guild,created,gate) is not long total||total!=expected.Count)throw new InvalidDataException("Guild scroll changed");
            sql.Execute("""
                INSERT INTO s9a1_guild_scroll(guild,created,gate,actor,uses,ready_ms) VALUES(@p0,@p1,@p2,@p3,1,@p4)
                ON CONFLICT(guild,created,gate,actor) DO UPDATE SET uses=uses+1,ready_ms=excluded.ready_ms
                WHERE ready_ms<=@p5
                """,guild,created,gate,actor,checked(nowMs+1000),nowMs);
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Guild scroll cooldown");
        });
    }
}
