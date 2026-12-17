using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>多账号：所有账号作用域的 SQL 用 $account 参数，值取当前代码路径的账号（<see cref="LocalAccountContext"/>）。</summary>
public sealed partial class SqliteStateStore
{
    private static void BindAccount(SqliteCommand command)
    {
        string account=LocalAccountContext.Current;
        if(command.Parameters.Contains("$account"))command.Parameters["$account"].Value=account;
        else command.Parameters.AddWithValue("$account",account);
    }

    /// <summary>外网账号第一次进游戏时建账号行，初始点券与发布版 local 账号一致。local 账号由建库流程创建，这里不碰。</summary>
    private static async Task EnsureAccountRow(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        string account=LocalAccountContext.Current;
        EnsurePlayersAccount(db,transaction,account);
        if(account==LocalAccountSnapshot.LocalAccount)return;
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="INSERT INTO local_entry_accounts(account,owner,epoch,phase,selected_id,cera) VALUES($account,NULL,0,5,NULL,$cera) ON CONFLICT(account) DO NOTHING";
        BindAccount(command);command.Parameters.AddWithValue("$cera",ReleaseDatabaseSeed.InitialCera);
        await command.ExecuteNonQueryAsync(token);
    }
}
