using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    /// <summary>改登录账号名：登录库和存档在同一个事务里改，角色、物品、密码都不动。</summary>
    public async Task RenamePlayersAccountAsync(string account,string target,string loginDatabase,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("需要合并存档 players.sqlite3。");
        if(!LocalAccountContext.ValidName(target)||account==target||account==LocalAccountSnapshot.LocalAccount
            ||target==LocalAccountSnapshot.LocalAccount)throw new InvalidDataException("账号名无效。");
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
        using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx);
        ValidateExtensions(sql);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("有外部修改待同步，请正常重启后再修改账号。");
        if(sql.Value("SELECT 1 FROM gm_login.remote_accounts WHERE account=@p0",account)==null
            ||sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0 AND foreign_only=0",account)==null)
            throw new InvalidDataException("仅能修改本服已注册的账号。");
        if(sql.Value("SELECT 1 FROM gm_login.remote_accounts WHERE account=@p0",target)!=null
            ||sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0",target)!=null
            ||sql.Value("SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0",target)!=null)
            throw new InvalidDataException("新账号名已被使用，请换一个。");
        if(sql.Value("""
            SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0 AND owner IS NULL AND selected_id IS NULL
            """,account)==null)throw new InvalidDataException("账号还在线，请让该账号完全退出游戏后再改。");
        // 子表外键没有级联更新，推迟到提交前统一检查。
        sql.Execute("PRAGMA defer_foreign_keys=ON");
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
            sql.Execute($"UPDATE main.\"{table}\" SET account=@p1 WHERE account=@p0",account,target);
        if(trigger!=null)sql.Execute(trigger);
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
