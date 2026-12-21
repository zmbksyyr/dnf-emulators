using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>进行中的团本队伍快照。服务端重启后按掉线归队恢复，不发放任何奖励或扣券。</summary>
public sealed partial class SqliteStateStore
{
    // 不走 local-entry 迁移：成品存档的扩展版本固定，增加迁移会让旧存档拒绝启动。按需建表，旧版本服务端忽略这张表。
    private const string RaidProgressDdl="""
        CREATE TABLE IF NOT EXISTS native_raid_progress(
            raid_key INTEGER PRIMARY KEY CHECK(raid_key BETWEEN 1 AND 4294967295),
            document TEXT NOT NULL CHECK(json_valid(document)),
            updated INTEGER NOT NULL CHECK(updated>=0));
        """;
    private static async Task EnsureRaidProgressAsync(SqliteConnection db,CancellationToken token)
    {
        using var create=db.CreateCommand();create.CommandText=RaidProgressDdl;
        await create.ExecuteNonQueryAsync(token);
    }

    public async Task SaveRaidProgressAsync(uint key,string document,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);await EnsureRaidProgressAsync(db,token);using var command=db.StoreCommand();
            command.CommandText="""
                INSERT INTO native_raid_progress(raid_key,document,updated) VALUES($key,$document,$updated)
                ON CONFLICT(raid_key) DO UPDATE SET document=excluded.document,updated=excluded.updated
                """;
            command.Parameters.AddWithValue("$key",(long)key);command.Parameters.AddWithValue("$document",document);
            command.Parameters.AddWithValue("$updated",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            await command.ExecuteNonQueryAsync(token);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidProgressSave",ex);}
    }

    public async Task DeleteRaidProgressAsync(uint key,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);await EnsureRaidProgressAsync(db,token);using var command=db.StoreCommand();
            command.CommandText="DELETE FROM native_raid_progress WHERE raid_key=$key";
            command.Parameters.AddWithValue("$key",(long)key);
            await command.ExecuteNonQueryAsync(token);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidProgressDelete",ex);}
    }

    public async Task<IReadOnlyList<(uint Key,string Document,long Updated)>> ReadRaidProgressAsync(CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);await EnsureRaidProgressAsync(db,token);using var command=db.StoreCommand();
            command.CommandText="SELECT raid_key,document,updated FROM native_raid_progress ORDER BY raid_key";
            var rows=new List<(uint,string,long)>();
            using var reader=await command.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))rows.Add(((uint)reader.GetInt64(0),reader.GetString(1),reader.GetInt64(2)));
            return rows;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("RaidProgressRead",ex);}
    }
}
