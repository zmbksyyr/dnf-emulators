using Microsoft.Data.Sqlite;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // A native edit and the refresh of S9A1's read models have one commit point.
    // BEGIN IMMEDIATE excludes login between the durable owner check and commit.
    public async Task<T> EditOfflinePlayersAsync<T>(
        Func<SqliteConnection,SqliteTransaction,T> apply,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("此功能需要 players.sqlite3。");
        await InitializePlayersAsync(token);
        using var db=NewStoreConnection();
        await db.OpenAsync(token);
        using var tx=db.BeginTransaction();
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM s9a1_local_entry_accounts WHERE owner IS NOT NULL OR selected_id IS NOT NULL LIMIT 1")!=null)
            throw new InvalidDataException("有账号正在登录或游戏中。请退出游戏后再编辑原生存档。");
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("发现外部存档修改，请正常重启后再编辑。");
        ValidateExtensions(sql);
        token.ThrowIfCancellationRequested();
        var result=apply(db,tx);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            await RefreshPlayersAsync(db,tx,false,token);
        if(sql.Value("PRAGMA foreign_key_check")!=null)throw new InvalidDataException("存在未关联的存档记录，已取消。");
        token.ThrowIfCancellationRequested();
        tx.CommitWrite();
        return result;
    }
}
