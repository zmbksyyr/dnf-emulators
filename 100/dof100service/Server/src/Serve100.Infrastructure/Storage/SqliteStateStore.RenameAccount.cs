using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    /// <summary>改登录账号名：登录库和存档在同一个事务里改，角色、物品、密码都不动。</summary>
    public Task RenamePlayersAccountAsync(string account,string target,string loginDatabase,CancellationToken token)
        =>MovePlayersAccountAsync(account,target,loginDatabase,null,token);

    /// <summary>仅将旧单机存档绑定到尚无存档的注册账号；不修改任何登录凭据。</summary>
    public Task BindLegacyPlayersAccountAsync(long legacyUid,string target,string loginDatabase,CancellationToken token)
        =>MovePlayersAccountAsync(LocalAccountSnapshot.LocalAccount,target,loginDatabase,legacyUid,token);

    private async Task MovePlayersAccountAsync(string account,string target,string loginDatabase,long? legacyUid,CancellationToken token)
    {
        bool bindLegacy=legacyUid.HasValue;
        if(_playersRoot==null)throw new InvalidDataException("需要合并存档 players.sqlite3。");
        if(!LocalAccountContext.ValidName(target)||target!=target.Trim()||account==target||bindLegacy!=(account==LocalAccountSnapshot.LocalAccount)
            ||target==LocalAccountSnapshot.LocalAccount)throw new InvalidDataException("账号名无效。");
        if(bindLegacy&&!_ready)throw new InvalidDataException("请先启动并初始化本服 players.sqlite3。");
        await InitializePlayersAsync(token);
        using var scope=LocalAccountContext.Use(account);
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        using(var attach=db.CreateCommand())
        {
            attach.CommandText="ATTACH DATABASE $file AS gm_login";
            attach.Parameters.AddWithValue("$file",loginDatabase);
            await attach.ExecuteNonQueryAsync(token);
        }
        string pickupPath=GmOperationsStore.PickupPath(_playersPath!);
        bool hasPickups=File.Exists(pickupPath);
        if(hasPickups)
        {
            using var attach=db.CreateCommand();
            attach.CommandText="ATTACH DATABASE $file AS pickup_log";
            attach.Parameters.AddWithValue("$file",pickupPath);
            await attach.ExecuteNonQueryAsync(token);
        }
        using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx);
        ValidateExtensions(sql);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("有外部修改待同步，请正常重启后再修改账号。");
        bool Registered(string name)=>sql.Value("SELECT 1 FROM gm_login.remote_accounts WHERE account=@p0",name)!=null;
        if(bindLegacy)
        {
            if(Registered(account)||!Registered(target))
                throw new InvalidDataException("请先注册一个未进入游戏的新账号。");
            // 绑定标记跟随存档，不随目标账号改名或删除而消失。
            sql.Execute("CREATE TABLE IF NOT EXISTS s9a1_legacy_binding(id INTEGER PRIMARY KEY CHECK(id=1),native_id INTEGER NOT NULL)");
            if(sql.Value("SELECT 1 FROM s9a1_legacy_binding WHERE id=1")!=null)
                throw new InvalidDataException("此存档已绑定过旧版单机账号。");
            long uid=legacyUid.GetValueOrDefault();
            if(uid<=0||sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0 AND native_id=@p1 AND foreign_only=0",account,uid)==null
                ||sql.Value("SELECT 1 FROM character WHERE account_id=@p0 LIMIT 1",uid)==null
                ||sql.Value("""
                    SELECT 1 FROM character c LEFT JOIN s9a1_roster r ON r.native_id=c.id
                    LEFT JOIN s9a1_local_entry_characters l ON l.id=r.local_id
                    WHERE c.account_id=@p0 AND (l.account IS NOT @p1 OR c.creation_id IS NOT r.creation_id) LIMIT 1
                    """,uid,account)!=null
                ||sql.Value("""
                    SELECT 1 FROM s9a1_local_entry_characters l LEFT JOIN s9a1_roster r ON r.local_id=l.id
                    LEFT JOIN character c ON c.id=r.native_id
                    WHERE l.account=@p0 AND c.account_id IS NOT @p1 LIMIT 1
                    """,account,uid)!=null)
                throw new InvalidDataException("旧版单机账号的 UID、角色或归属不匹配，未绑定。");
        }
        else if(!Registered(account)||sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0 AND foreign_only=0",account)==null)
            throw new InvalidDataException("仅能修改本服已注册的账号。");
        if((bindLegacy?sql.Value("SELECT 1 FROM main.account WHERE name=@p0",target)!=null:Registered(target))
            ||sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0",target)!=null
            ||sql.Value("SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0",target)!=null)
            throw new InvalidDataException(bindLegacy?"目标账号已有存档，请换一个未进入游戏的注册账号。":"新账号名已被使用，请换一个。");
        if(sql.Value("""
            SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0 AND owner IS NULL AND selected_id IS NULL
            """,account)==null)throw new InvalidDataException("账号还在线，请让该账号完全退出游戏后再改。");
        // 子表外键没有级联更新，推迟到提交前统一检查。
        sql.Execute("PRAGMA defer_foreign_keys=ON");
        if(bindLegacy)
            sql.Execute("INSERT INTO s9a1_legacy_binding(id,native_id) SELECT 1,native_id FROM s9a1_accounts WHERE local_key=@p0",account);
        else
            sql.Execute("UPDATE gm_login.remote_accounts SET account=@p1 WHERE account=@p0",account,target);
        sql.Execute("UPDATE s9a1_accounts SET local_key=@p1 WHERE local_key=@p0",account,target);
        // 兑换记录禁止改写。这里只换归属账号，记录内容不动，改完在同一事务里装回原触发器。
        const string guard="s9a1_next_fate_exchange_no_update";
        var trigger=sql.Value("SELECT sql FROM main.sqlite_master WHERE type='trigger' AND name=@p0",guard) as string;
        if(trigger!=null)sql.Execute($"DROP TRIGGER main.{guard}");
        foreach(string table in sql.Read("""
            SELECT m.name FROM main.sqlite_master m JOIN pragma_table_info(m.name) c
            WHERE m.type='table' AND m.name LIKE 's9a1\_%' ESCAPE '\' AND c.name='account'
            """,row=>row.GetString(0)))
        {
            if(bindLegacy&&sql.Value($"SELECT 1 FROM main.\"{table}\" WHERE account=@p0 LIMIT 1",target)!=null)
                throw new InvalidDataException("目标账号已有存档，不能合并或覆盖。");
            sql.Execute($"UPDATE main.\"{table}\" SET account=@p1 WHERE account=@p0",account,target);
        }
        if(trigger!=null)sql.Execute(trigger);
        if(hasPickups&&sql.Value("SELECT 1 FROM pickup_log.sqlite_master WHERE name='s9a1_pickup_events'")!=null)
        {
            if(bindLegacy&&sql.Value("SELECT 1 FROM pickup_log.s9a1_pickup_events WHERE account=@p0 LIMIT 1",target)!=null)
                throw new InvalidDataException("目标账号已有存档，不能合并或覆盖。");
            sql.Execute("UPDATE pickup_log.s9a1_pickup_events SET account=@p1 WHERE account=@p0",account,target);
        }
        if(sql.Value("SELECT 1 FROM main.sqlite_master WHERE name='s9a1_gm_gift_claims'")!=null)
            sql.Execute("UPDATE s9a1_gm_gift_claims SET scope='account:'||@p1 WHERE scope='account:'||@p0",account,target);
        if(sql.Value("SELECT 1 FROM main.sqlite_master WHERE name='s9a1_clear_records'")!=null)
            sql.Execute("UPDATE s9a1_clear_records SET members=replace(members,@p0,@p1) WHERE instr(members,@p0)>0",
                $"\"account\":\"{account}\"",$"\"account\":\"{target}\"");
        sql.Execute("""
            UPDATE s9a1_local_entry_accounts SET epoch=epoch+1,asset_revision=asset_revision+1 WHERE account=@p0
            """,target);
        ValidateExtensions(sql);
        if(sql.Value("PRAGMA main.foreign_key_check")!=null)throw new InvalidDataException("存档账号归属校验失败。");
        sql.Execute("DELETE FROM s9a1_pending");
        using(LocalAccountContext.Use(target))await CheckPlayerRowsAsync(db,tx,token);
        token.ThrowIfCancellationRequested();
        tx.CommitWrite();
    }
}
