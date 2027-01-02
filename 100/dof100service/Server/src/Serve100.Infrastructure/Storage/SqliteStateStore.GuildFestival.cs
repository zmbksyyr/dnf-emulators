using System.Text.Json;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGuildFestivalStore
{
    public async Task<LocalGuildFestivalHall> ReadGuildFestivalAsync(LocalGuildFestivalKey key,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Shared guild storage required");
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_festival'") is not 1L)return new();
        return sql.Value("SELECT state FROM s9a1_guild_festival WHERE guild=@p0 AND created=@p1",(long)key.Guild,key.Created)
            is string json?JsonSerializer.Deserialize<LocalGuildFestivalHall>(json)!:new();
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildFestivalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter actor,LocalAssetsSnapshot next,LocalGuildFestivalKey key,LocalGuildFestivalHall? hall,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,actor,next,null,token,onWrite:sql=>
        {
            if(hall==null)return;
            sql.Execute("""
                CREATE TABLE IF NOT EXISTS s9a1_guild_festival(
                  guild INTEGER NOT NULL,created INTEGER NOT NULL,revision INTEGER NOT NULL,state TEXT NOT NULL,
                  PRIMARY KEY(guild,created))
                """);
            var json=JsonSerializer.Serialize(hall);
            if(hall.Revision==1)
                sql.Execute("INSERT OR IGNORE INTO s9a1_guild_festival VALUES(@p0,@p1,1,@p2)",(long)key.Guild,key.Created,json);
            else sql.Execute("""
                UPDATE s9a1_guild_festival SET revision=@p2,state=@p3
                WHERE guild=@p0 AND created=@p1 AND revision=@p2-1
                """,(long)key.Guild,key.Created,hall.Revision,json);
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("公会庆典状态已变化。");
        });
}
