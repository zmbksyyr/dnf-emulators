using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private const string LocalOnlyAccountCheck="CHECK(account='local')";

    /// <summary>
    /// 外网多账号：去掉 local_entry_accounts 的 CHECK(account='local')。
    /// SQLite 不能 ALTER 掉 CHECK；按官方文档“只删 CHECK 约束”的做法直接改 sqlite_schema 中的建表语句并递增 schema_version，
    /// 不改动磁盘数据格式，外键引用的表名不变。已有 local 账号和全部数据原样保留。
    /// </summary>
    private static async Task UpgradeMultiAccountAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        string sql=TableSql(db,tx,"local_entry_accounts");
        int at=sql.IndexOf(LocalOnlyAccountCheck,StringComparison.Ordinal);
        if(at<0||sql.IndexOf(LocalOnlyAccountCheck,at+1,StringComparison.Ordinal)>=0)throw Invalid("local account check is not in the expected place");
        string next=sql.Remove(at,LocalOnlyAccountCheck.Length);
        long version=Scalar(db,tx,"PRAGMA schema_version");
        await ExecuteAsync(db,tx,"PRAGMA writable_schema=ON",token);
        try
        {
            using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE sqlite_schema SET sql=$sql WHERE type='table' AND name='local_entry_accounts' AND sql=$old";
            update.Parameters.AddWithValue("$sql",next);update.Parameters.AddWithValue("$old",sql);
            if(await update.ExecuteNonQueryAsync(token)!=1)throw Invalid("local account table definition changed during upgrade");
            await ExecuteAsync(db,tx,$"PRAGMA schema_version={checked(version+1)}",token);
        }
        finally{await ExecuteAsync(db,tx,"PRAGMA writable_schema=OFF",token);}
    }
}
