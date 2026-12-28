using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// GM「创号与上线赠送」里的每日创建角色数量上限（0 表示不限制）和按账号按天计数。
/// 设置与计数都放在玩家库里，和建角在同一事务写入；换日边界沿用游戏内每日次数（北京时间 06:00）。
/// </summary>
internal static class CharacterCreationLimitStore
{
    public const int Maximum=100;

    private const string Schema="""
        CREATE TABLE IF NOT EXISTS s9a1_gm_gift_settings(id INTEGER PRIMARY KEY CHECK(id=1),daily_character_limit INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS s9a1_character_creation_daily(account TEXT NOT NULL,day INTEGER NOT NULL,count INTEGER NOT NULL,PRIMARY KEY(account,day)) WITHOUT ROWID;
        """;

    public static void EnsureSchema(SqliteConnection db,SqliteTransaction? transaction=null)
    {
        using var command=db.StoreCommand();command.Transaction=transaction;command.CommandText=Schema;command.ExecuteNonQuery();
    }

    public static int Read(SqliteConnection db,SqliteTransaction? transaction=null)
    {
        EnsureSchema(db,transaction);
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="SELECT daily_character_limit FROM s9a1_gm_gift_settings WHERE id=1";
        return command.ExecuteScalar() is long value?(int)Math.Clamp(value,0,Maximum):0;
    }

    public static void Write(SqliteConnection db,int value,SqliteTransaction? transaction=null)
    {
        EnsureSchema(db,transaction);
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="INSERT INTO s9a1_gm_gift_settings(id,daily_character_limit) VALUES(1,@limit) ON CONFLICT(id) DO UPDATE SET daily_character_limit=excluded.daily_character_limit";
        command.Parameters.AddWithValue("@limit",Math.Clamp(value,0,Maximum));command.ExecuteNonQuery();
    }

    public static int Used(SqliteConnection db,SqliteTransaction? transaction,string account,long day)
    {
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="SELECT count FROM s9a1_character_creation_daily WHERE account=@account AND day=@day";
        command.Parameters.AddWithValue("@account",account);command.Parameters.AddWithValue("@day",day);
        return command.ExecuteScalar() is long value?(int)Math.Min(value,int.MaxValue):0;
    }

    /// <summary>建角成功后在同一事务给当天的创建次数加一；删除角色不回退次数。</summary>
    public static void CountCreated(SqliteConnection db,SqliteTransaction transaction,string account,long day)
    {
        using var command=db.StoreCommand();command.Transaction=transaction;
        command.CommandText="INSERT INTO s9a1_character_creation_daily(account,day,count) VALUES(@account,@day,1) ON CONFLICT(account,day) DO UPDATE SET count=count+1";
        command.Parameters.AddWithValue("@account",account);command.Parameters.AddWithValue("@day",day);
        command.ExecuteNonQuery();
    }
}
