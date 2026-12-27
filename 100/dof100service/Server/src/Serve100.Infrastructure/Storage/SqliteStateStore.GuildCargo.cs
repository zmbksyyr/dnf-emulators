using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGuildCargoStore
{
    // 仅在全服共用的玩家库启用。空库第一次存入时随背包事务一并建行。
    public async ValueTask<LocalGuildStorage?> ReadGuildStorageAsync(uint guild,long created,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_storage'") is null)return null;
        return sql.Read("SELECT revision,items FROM s9a1_guild_storage WHERE guild=@p0 AND created=@p1",
            r=>new LocalGuildStorage(guild,created,r.GetInt64(0),JsonSerializer.Deserialize<ImmutableArray<LocalItemAsset>>(r.GetString(1))),
            (long)guild,created).SingleOrDefault();
    }
    private static void SaveGuildStorage(Db sql,LocalGuildStorage storage)
    {
        sql.Execute("""
            CREATE TABLE IF NOT EXISTS s9a1_guild_storage(
                guild INTEGER NOT NULL,created INTEGER NOT NULL,revision INTEGER NOT NULL,items TEXT NOT NULL,
                PRIMARY KEY(guild,created))
            """);
        if(storage.Revision==1)
            sql.Execute("INSERT OR IGNORE INTO s9a1_guild_storage VALUES(@p0,@p1,1,@p2)",
                (long)storage.Guild,storage.Created,JsonSerializer.Serialize(storage.Items));
        else sql.Execute("""
            UPDATE s9a1_guild_storage SET revision=@p0,items=@p1 WHERE guild=@p2 AND created=@p3 AND revision=@p4
            """,storage.Revision,JsonSerializer.Serialize(storage.Items),(long)storage.Guild,storage.Created,storage.Revision-1);
        if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Guild cargo changed");
    }
    public async ValueTask MoveGuildStorageAsync(LocalGuildStorage storage,CancellationToken token)
    {
        if(_playersRoot is null||storage.Revision<=1)throw new InvalidDataException("Shared guild storage required");
        using var db=await OpenLocal(token,writer:true);using var tx=await db.BeginWriteAsync(token);
        SaveGuildStorage(new(db,tx),storage);
        tx.CommitWrite();
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildTransferAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalGuildCargoPlan plan,CancellationToken token)
    {
        if(_playersRoot is null)throw new InvalidDataException("Shared guild storage required");
        return PrepareGameplayChangeCore(owner,before,owner.Selected!,plan.Assets,null,token,onWrite:sql=>SaveGuildStorage(sql,plan.Storage));
    }
}
