using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class ReleaseDatabaseSeedTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Release fresh database contains local account one million CERA and no characters; restart preserves spent balance",Fresh);
        yield return("Release database creation refuses existing files sidecars and cancellation without touching data",Refused);
        yield return("Release Host creation command needs no runtime configuration and refuses mixed operations",Command);
    }
    private static string NewRoot()=>Path.Combine(Program.Work,"release 初始账号 "+Guid.NewGuid().ToString("N"));
    private static SqliteConnection Open(string path)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=SqliteWindowsLoader.DatabasePath(path),Pooling=false,ForeignKeys=true,Mode=SqliteOpenMode.ReadWrite}.ToString());
        db.Open();return db;
    }
    private static object? Query(SqliteConnection db,string sql)
    {using var command=db.CreateCommand();command.CommandText=sql;return command.ExecuteScalar();}
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static async Task Fresh()
    {
        string path=Path.Combine(NewRoot(),"next-local.db");
        var report=await ReleaseDatabaseSeed.CreateAsync(path,default);
        Check.Equal("local",report.Account);Check.Equal(1_000_000L,report.Cera);Check.Equal(0,report.Characters);
        Check.Equal("release-local-account/v1",report.Policy);Check.Equal(Hash(path),report.SHA256);
        using(var db=Open(path))
        {
            Check.Equal("ok",Query(db,"PRAGMA integrity_check"));
            Check.Equal(1L,Query(db,"SELECT count(*) FROM local_entry_accounts WHERE account='local' AND cera=1000000 AND owner IS NULL AND epoch=0 AND phase=5 AND selected_id IS NULL AND asset_revision=0"));
            Check.Equal(0L,Query(db,"SELECT count(*) FROM local_entry_characters"));
            Check.Equal(2L,Query(db,"SELECT count(*) FROM next_schema_modules WHERE module IN ('foundation','local-entry')"));
            using var receipt=JsonDocument.Parse((string)Query(db,"SELECT value FROM foundation_state WHERE key='release-local-account/v1'")!);
            Check.Equal(1_000_000L,receipt.RootElement.GetProperty("Cera").GetInt64());
            Check.Equal("local",receipt.RootElement.GetProperty("Account").GetString());
            // Independent fixture simulates a later balance; initialization must
            // preserve it, never infer another grant from a low or zero wallet.
            Query(db,"UPDATE local_entry_accounts SET cera=123456,asset_revision=7");
        }
        var store=new SqliteStateStore(path);await store.InitializeAsync(default);await store.InitializeLocalEntryAsync(default);
        using(var db=Open(path))
        {
            Check.Equal(123456L,Query(db,"SELECT cera FROM local_entry_accounts"));
            Check.Equal(7L,Query(db,"SELECT asset_revision FROM local_entry_accounts"));
            Check.Equal(1L,Query(db,"SELECT count(*) FROM foundation_state WHERE key='release-local-account/v1'"));
        }
        string before=Hash(path);
        await Check.ThrowsAsync<IOException>(()=>ReleaseDatabaseSeed.CreateAsync(path,default));
        Check.Equal(before,Hash(path));
        Check.Equal(0,Directory.GetFiles(Path.GetDirectoryName(path)!,".release-seed-*").Length);
    }
    private static async Task Refused()
    {
        foreach(string suffix in new[]{"","-wal","-shm","-journal"})
        {
            string root=NewRoot();Directory.CreateDirectory(root);string path=Path.Combine(root,"next-local.db");
            await File.WriteAllTextAsync(path+suffix,"unrelated-existing-file");string before=Hash(path+suffix);
            await Check.ThrowsAsync<IOException>(()=>ReleaseDatabaseSeed.CreateAsync(path,default));
            Check.Equal(before,Hash(path+suffix));Check.Equal(1,Directory.GetFiles(root).Length);
        }
        string canceled=Path.Combine(NewRoot(),"next-local.db");
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(()=>ReleaseDatabaseSeed.CreateAsync(canceled,cancellation.Token));
        Check.True(!Directory.Exists(Path.GetDirectoryName(canceled)!));
    }
    private static async Task Command()
    {
        string root=NewRoot();string[] args=["--root",root,"--create-release-database"];
        Check.Equal(0,await Host.Program.Main(args));
        string path=Path.Combine(root,"runtime","data","next-local.db");
        Check.True(File.Exists(path));Check.True(!Directory.Exists(Path.Combine(root,"config")));
        string before=Hash(path);Check.Equal(1,await Host.Program.Main(args));Check.Equal(before,Hash(path));
        string mixed=NewRoot();Check.Equal(1,await Host.Program.Main(["--root",mixed,"--create-release-database","--request-stop"]));
        Check.True(!Directory.Exists(mixed));
    }
}
