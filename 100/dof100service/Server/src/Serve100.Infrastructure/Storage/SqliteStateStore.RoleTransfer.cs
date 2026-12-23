using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // The archive carries BOTH native and extension state. A native-only refresh would
    // lose special items and refuses a change of base job. Validate the finished pair
    // before consuming just this transaction's change markers.
    public async Task<T> TransferPlayersAsync<T>(string account,string? newLoginDatabase,
        Func<SqliteConnection,SqliteTransaction,T> write,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("需要合并存档 players.sqlite3。");
        await InitializePlayersAsync(token);
        using var scope=LocalAccountContext.Use(account);
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        if(newLoginDatabase!=null)
        {
            using var attach=db.CreateCommand();
            attach.CommandText="ATTACH DATABASE $file AS gm_login";
            attach.Parameters.AddWithValue("$file",newLoginDatabase);
            await attach.ExecuteNonQueryAsync(token);
        }
        using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx);
        ValidateExtensions(sql);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("有外部修改待同步，请正常重启后再导入。");
        if(newLoginDatabase!=null)
        {
            if(sql.Value("SELECT 1 FROM s9a1_accounts WHERE local_key=@p0",account)!=null)
                throw new InvalidDataException("目标账号已存在，不允许用克隆覆盖账号。");
            AddPlayersAccount(sql,account);
            sql.Execute("INSERT INTO s9a1_local_entry_accounts(account,phase,epoch) VALUES(@p0,5,1)",account);
        }
        if(sql.Value("""
            SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0 AND owner IS NULL AND selected_id IS NULL
            """,account)==null)throw new InvalidDataException("目标账号不存在或尚未离线。请完全退出该账号后再导入。");
        var result=write(db,tx);
        sql.Execute("""
            UPDATE s9a1_local_entry_accounts SET epoch=epoch+1,asset_revision=asset_revision+1 WHERE account=@p0
            """,account);
        if(sql.Value("PRAGMA main.foreign_key_check")!=null||sql.Value("""
            SELECT 1 FROM s9a1_local_entry_characters l LEFT JOIN s9a1_roster r ON r.local_id=l.id
            LEFT JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
            JOIN s9a1_accounts a ON a.local_key=l.account WHERE l.account=@p0 AND
            (c.id IS NULL OR c.account_id<>a.native_id OR c.job<>l.job OR c.name<>l.name) LIMIT 1
            """,account)!=null)throw new InvalidDataException("存档角色归属校验失败。");
        sql.Execute("DELETE FROM s9a1_pending");
        await CheckPlayerRowsAsync(db,tx,token);
        token.ThrowIfCancellationRequested();
        tx.CommitWrite();
        return result;
    }
}
