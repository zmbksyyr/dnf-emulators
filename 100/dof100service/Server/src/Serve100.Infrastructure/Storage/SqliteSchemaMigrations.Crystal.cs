using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static async Task UpgradeCrystalPremiumAsync(SqliteConnection db,SqliteTransaction tx,CancellationToken token)
    {
        const string table="local_account_premium";
        static string Quote(string name)=>"\""+name.Replace("\"","\"\"",StringComparison.Ordinal)+"\"";
        var tables=new List<string>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT name FROM sqlite_schema WHERE type='table'";
            using var rows=await read.ExecuteReaderAsync(token);while(await rows.ReadAsync(token))tables.Add(rows.GetString(0));
        }
        foreach(string name in tables)
        {
            using var read=db.CreateCommand();read.Transaction=tx;read.CommandText="PRAGMA foreign_key_list("+Quote(name)+")";
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))if(string.Equals(rows.GetString(2),table,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("External premium foreign keys require an explicit owner migration");
        }
        var extras=new List<(string Type,string Name,string Sql)>();
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="""
                SELECT type,name,sql FROM sqlite_schema
                WHERE (type IN ('view','trigger') OR (type='index' AND tbl_name='local_account_premium'))
                    AND name NOT GLOB 'sqlite_*' ORDER BY type,name;
                """;
            using var rows=await read.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))extras.Add((rows.GetString(0),rows.GetString(1),rows.GetString(2)));
        }
        // Preserve dependent views, custom indexes/triggers and physical row identities.
        // Historical copying must not replay any business or audit trigger.
        foreach(var extra in extras.Where(row=>row.Type is "view" or "trigger"))
            await ExecuteAsync(db,tx,"DROP "+extra.Type+" IF EXISTS "+Quote(extra.Name)+";",token);
        await ExecuteAsync(db,tx,"""
            ALTER TABLE local_account_premium RENAME TO next_crystal_premium_v25;
            CREATE TABLE local_account_premium (
                account TEXT NOT NULL REFERENCES local_entry_accounts(account),
                premium_type INTEGER NOT NULL CHECK(premium_type IN (22,27,97)),
                expires_at INTEGER NOT NULL CHECK(expires_at BETWEEN 1 AND 253402300799),
                PRIMARY KEY(account,premium_type));
            INSERT INTO local_account_premium(rowid,account,premium_type,expires_at)
                SELECT rowid,account,premium_type,expires_at FROM next_crystal_premium_v25;
            DROP TABLE next_crystal_premium_v25;
            """,token);
        foreach(var extra in extras.OrderBy(row=>row.Type=="index"?0:row.Type=="view"?1:2))
            await ExecuteAsync(db,tx,extra.Sql,token);
    }
}
