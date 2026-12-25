using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    /// <summary>本机 GM 在旧档绑定后为尚未进入游戏的注册账号预分配真实 UID。返回新建的账号数。</summary>
    public async Task<int> ProvisionRegisteredAccountsAsync(string loginDatabase,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // 这里只处理已经初始化的本服存档，不能为分配 UID 触发旧库导入或重建 local。
        if(_playersRoot==null||!_ready)throw new InvalidDataException("请先启动并初始化本服 players.sqlite3。");
        if(!File.Exists(loginDatabase))return 0;
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        using(var attach=db.CreateCommand())
        {
            attach.CommandText="ATTACH DATABASE $file AS gm_login";
            attach.Parameters.AddWithValue("$file",Path.GetFullPath(loginDatabase));
            await attach.ExecuteNonQueryAsync(token);
        }
        // 与首次登录、存档及改名共用写队列。在同一事务里检查两库归属，只读取登录名。
        using var tx=await db.BeginWriteAsync(token);
        var sql=new Db(db,tx);
        ValidateExtensions(sql);
        var names=sql.Read("""
            SELECT r.account FROM gm_login.remote_accounts r
            WHERE typeof(r.account)='text' AND r.account<>@p0
              AND NOT EXISTS(SELECT 1 FROM main.s9a1_accounts m WHERE m.local_key=r.account)
              AND NOT EXISTS(SELECT 1 FROM main.s9a1_local_entry_accounts e WHERE e.account=r.account)
              AND NOT EXISTS(SELECT 1 FROM main.account a WHERE a.name=r.account)
            ORDER BY r.account
            """,r=>r.GetString(0),LocalAccountSnapshot.LocalAccount);
        int created=0;
        foreach(string name in names)
        {
            token.ThrowIfCancellationRequested();
            if(!LocalAccountContext.ValidName(name)||name!=name.Trim())continue;
            if(created==0)BeginPlayersWrite(db,tx);
            using var scope=LocalAccountContext.Use(name);
            // 首次登录同一路径：AddPlayersAccount 分配原生 ID，建立映射和空账号，不领取会话。
            await EnsureAccountRow(db,tx,token);
            created++;
        }
        if(created!=0)
        {
            FlushPlayers(db,tx,token);
            ValidateExtensions(sql);
            if(sql.Value("PRAGMA main.foreign_key_check")!=null)
                throw new InvalidDataException("注册账号存档外键校验失败。");
        }
        token.ThrowIfCancellationRequested();
        tx.CommitWrite();
        return created;
    }
}
