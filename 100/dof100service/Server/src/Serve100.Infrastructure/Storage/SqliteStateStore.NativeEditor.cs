using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // A native edit and the refresh of S9A1's read models have one commit point.
    // BEGIN IMMEDIATE excludes login between the durable owner check and commit.
    // apply 改原生表；local 改 s9a1_local_* 自有字段，两者都可省。account 是改动所属账号，null 表示全局数据。
    public async Task<T> EditOfflinePlayersAsync<T>(Func<SqliteConnection,SqliteTransaction,T> apply,CancellationToken token,
        string? account=null,Action<SqliteConnection,SqliteTransaction>? local=null)
    {
        if(_playersRoot==null)throw new InvalidDataException("此功能需要 players.sqlite3。");
        await InitializePlayersAsync(token);
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        using var tx=await db.BeginWriteAsync(token);
        if(account!=null&&new Db(db,tx).Value("""
            SELECT 1 FROM s9a1_local_entry_accounts WHERE account=@p0 AND (owner IS NOT NULL OR selected_id IS NOT NULL)
            """,account)!=null)
            throw new InvalidDataException("账号刚刚登录或正在切换连接，请刷新后重试。");
        var (result,_)=await ApplyPlayerEditAsync(db,tx,apply,local,null,token);
        tx.CommitWrite();
        return result;
    }

    /// <summary>在线账号的同一种改动：保留登录归属，重读账号和背包，由账号会话提交并换上新数据。</summary>
    public async ValueTask<ILocalGmLiveWrite> PrepareLiveEditAsync(LocalAccountSnapshot expected,
        Func<SqliteConnection,SqliteTransaction,object?> apply,Action<SqliteConnection,SqliteTransaction>? local,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("此功能需要 players.sqlite3。");
        SqliteConnection? db=null;SqliteTransaction? tx=null;
        try
        {
            db=await OpenAssetsDatabase(token,separate:true);
            tx=await db.BeginWriteAsync(token);
            var before=await ReadLocalSnapshot(db,tx,token);
            if(expected.Selected is null)Fence(before,expected);else FenceAssets(before,expected);
            var (result,refreshed)=await ApplyPlayerEditAsync(db,tx,apply,local,expected.Account,token);
            var account=await ReadLocalSnapshot(db,tx,token);
            if(account.OwnerGuid!=expected.OwnerGuid||account.Epoch!=expected.Epoch||account.Phase!=expected.Phase
                ||account.Selected?.Id!=expected.Selected?.Id)throw new InvalidDataException("不能在线删除或替换正在使用的角色。");
            account=account with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition};
            LocalAssetsSnapshot? assets=null;
            if(account.Selected is not null)
            {
                assets=await ReadAssets(db,tx,account,token);
                LocalAssetsRules.Validate(assets,account);
            }
            token.ThrowIfCancellationRequested();
            return new LiveWrite(db,tx,account,assets,refreshed,result);
        }
        catch(Exception ex)
        {
            try{tx?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException {SqliteErrorCode:5 or 6})throw new InvalidDataException("存档正忙，请重试。",ex);
            throw;
        }
    }

    private async Task<(T Result,bool Refreshed)> ApplyPlayerEditAsync<T>(SqliteConnection db,SqliteTransaction tx,
        Func<SqliteConnection,SqliteTransaction,T> apply,Action<SqliteConnection,SqliteTransaction>? local,string? live,CancellationToken token)
    {
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("发现外部存档修改，请正常重启后再编辑。");
        ValidateExtensions(sql);
        token.ThrowIfCancellationRequested();
        var result=apply(db,tx);
        bool refreshed=sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null;
        if(refreshed)await RefreshPlayersAsync(db,tx,false,token,edited:true,live:live);
        if(local!=null)
        {
            BeginPlayersWrite(db,tx);
            local(db,tx);
            FlushPlayers(db,tx,token);
        }
        if(sql.Value("PRAGMA foreign_key_check")!=null)throw new InvalidDataException("存在未关联的存档记录，已取消。");
        token.ThrowIfCancellationRequested();
        return (result,refreshed);
    }

    private sealed class LiveWrite(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,
        LocalAssetsSnapshot? assets,bool refreshed,object? result):ILocalGmLiveWrite
    {
        private readonly AssetsWrite _write=new(db,tx,account,assets!);
        public LocalAccountSnapshot Account=>account;
        public LocalAssetsSnapshot? Assets=>assets;
        public bool Refreshed=>refreshed;
        public object? Result=>result;
        public void Commit()=>_write.Commit();
        public void Dispose()=>_write.Dispose();
    }
}
