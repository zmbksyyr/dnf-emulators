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
    public async ValueTask<IReadOnlyList<LocalGuildCargoLog>> ReadGuildCargoHistoryAsync(uint guild,long created,CancellationToken token)
    {
        if(_playersRoot is null)return [];
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_cargo_history'") is null)return [];
        return sql.Read("""
            SELECT name,action,at,item,count FROM s9a1_guild_cargo_history
            WHERE guild=@p0 AND created=@p1 ORDER BY revision DESC LIMIT 50
            """,r=>new LocalGuildCargoLog(r.GetString(0),checked((byte)r.GetInt64(1)),checked((uint)r.GetInt64(2)),
                checked((uint)r.GetInt64(3)),checked((uint)r.GetInt64(4))),(long)guild,created).ToArray();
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
    public async ValueTask<IReadOnlyList<LocalGuildUpgrade>> ReadGuildUpgradesAsync(CancellationToken token)
    {
        if(_playersRoot is null)return [];
        using var db=await OpenLocal(token,readOnly:true);
        using var tx=db.BeginTransaction(deferred:true);
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM sqlite_master WHERE type='table' AND name='s9a1_guild_cargo_upgrade'") is null)return [];
        return sql.Read("""
            SELECT guild,created,capacity,name,at FROM s9a1_guild_cargo_upgrade ORDER BY guild,created,capacity
            """,r=>new LocalGuildUpgrade(checked((uint)r.GetInt64(0)),r.GetInt64(1),checked((ushort)r.GetInt64(2)),r.GetString(3),r.GetInt64(4))).ToArray();
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildUpgradeAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGuildUpgrade upgrade,CancellationToken token)
    {
        if(_playersRoot is null)throw new InvalidDataException("Shared guild storage required");
        return PrepareGameplayChangeCore(owner,before,owner.Selected!,next,null,token,onWrite:sql=>
        {
            sql.Execute("""
                CREATE TABLE IF NOT EXISTS s9a1_guild_cargo_upgrade(
                    guild INTEGER NOT NULL,created INTEGER NOT NULL,capacity INTEGER NOT NULL,name TEXT NOT NULL,at INTEGER NOT NULL,
                    PRIMARY KEY(guild,created,capacity))
                """);
            sql.Execute("""
                INSERT OR IGNORE INTO s9a1_guild_cargo_upgrade(guild,created,capacity,name,at) VALUES(@p0,@p1,@p2,@p3,@p4)
                """,(long)upgrade.Guild,upgrade.Created,(long)upgrade.From,upgrade.Name,upgrade.At);
            if(sql.Value("SELECT changes()") is not 1L)throw new InvalidDataException("Guild upgrade already paid");
        });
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
        var actor=owner.Selected??throw new InvalidDataException("Guild storage requires a character");
        return PrepareGameplayChangeCore(owner,before,actor,plan.Assets,null,token,onWrite:sql=>
        {
            // 仓库修订、背包变动、历史三者同事务。公会 ID 重用后也不能读到旧公会的记录。
            var storage=plan.Storage;
            SaveGuildStorage(sql,storage);
            sql.Execute("""
                CREATE TABLE IF NOT EXISTS s9a1_guild_cargo_history(
                    guild INTEGER NOT NULL,created INTEGER NOT NULL,revision INTEGER NOT NULL,
                    name TEXT NOT NULL,action INTEGER NOT NULL,at INTEGER NOT NULL,item INTEGER NOT NULL,count INTEGER NOT NULL,
                    PRIMARY KEY(guild,created,revision))
                """);
            sql.Execute("""
                INSERT INTO s9a1_guild_cargo_history(guild,created,revision,name,action,at,item,count)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7)
                """,(long)storage.Guild,storage.Created,storage.Revision,actor.Name,plan.Transfer.Deposit?1L:2L,
                OnlineClock.GetUtcNow().ToUnixTimeSeconds(),(long)plan.Transfer.Item,(long)plan.Transfer.Count);
            sql.Execute("""
                DELETE FROM s9a1_guild_cargo_history WHERE guild=@p0 AND created=@p1 AND revision IN
                (SELECT revision FROM s9a1_guild_cargo_history WHERE guild=@p0 AND created=@p1 ORDER BY revision DESC LIMIT -1 OFFSET 50)
                """,(long)storage.Guild,storage.Created);
        });
    }
}
