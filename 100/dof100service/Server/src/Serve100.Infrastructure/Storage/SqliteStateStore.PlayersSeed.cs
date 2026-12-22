using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    // This path is only for a missing native file. A copied players.sqlite3 is opened in place.
    // Read the legacy store through SQLite so a checkpoint is not required on the original.
    public static async Task CreatePlayersAsync(string path,string legacy,string? reference,CancellationToken token)
    {
        path=Path.GetFullPath(path);
        legacy=Path.GetFullPath(legacy);
        if(Path.Exists(path)||File.Exists(path+"-wal")||File.Exists(path+"-shm")||File.Exists(path+"-journal"))
            throw new IOException("已有 players.sqlite3 或残留侧文件，不能覆盖或混用。");
        token.ThrowIfCancellationRequested();
        SqliteWindowsLoader.Register();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var previous=new SqliteConnection("Data Source=:memory:;Foreign Keys=True;Pooling=False");
        await previous.OpenAsync(token);
        if(File.Exists(legacy))
        {
            using var source=NativeSaveConversion.Open(legacy,false);
            source.BackupDatabase(previous);
        }
        await SqliteSchemaMigrations.InitializeAsync(previous,NextSchemaModule.Foundation,token);
        await SqliteSchemaMigrations.InitializeAsync(previous,NextSchemaModule.LocalEntry,token);
        var staged=path+"."+Guid.NewGuid().ToString("N")+".new";
        using(new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        try
        {
            using(var db=new NativeStorageSql.PlayersConnection(new SqliteConnectionStringBuilder{
                DataSource=SqliteWindowsLoader.DatabasePath(staged),Mode=SqliteOpenMode.ReadWrite,
                Pooling=false,ForeignKeys=true}.ToString(),new SemaphoreSlim(1,1)))
            {
                await db.OpenAsync(token);
                using var tx=db.BeginTransaction();
                var sql=new Db(db,tx);
                using var schema=new StreamReader(typeof(SqliteStateStore).Assembly.GetManifestResourceStream("PlayersSchema.sql")
                    ??throw new InvalidDataException("缺少成品存档结构。"));
                sql.Execute(await schema.ReadToEndAsync(token));
                await CreateExtensionsAsync(db,tx,previous,token);
                if(reference!=null)
                {
                    // Only an explicit first-run binding may inherit native login identity.
                    // No reference characters, wallets, history or service secrets are copied.
                    using var from=NativeSaveConversion.Open(Path.GetFullPath(reference),false);
                    using var read=from.BeginTransaction(deferred:true);
                    var native=new Db(from,read);
                    ValidatePlayersFile(native);
                    if(native.Value("SELECT count(*) FROM account") is not 1L)
                        throw new InvalidDataException("绑定 local 必须指定单账号成品库，不能推测多账号归属。");
                    CopyTable(native,sql,"account","account",token);
                    sql.Execute("""
                        INSERT INTO s9a1_accounts(local_key,native_id,native_name)
                        SELECT 'local',id,name FROM account
                        """);
                }
                var accounts=sql.Read("SELECT account FROM s9a1_local_entry_accounts ORDER BY account<>'local',account",r=>r.GetString(0));
                foreach(string account in accounts)
                {
                    if(!LocalAccountContext.ValidName(account))throw new InvalidDataException("旧服账号名格式无效。");
                    if(account!="local"||reference==null)AddPlayersAccount(sql,account);
                }
                sql.Execute("UPDATE s9a1_local_entry_accounts SET owner=NULL,selected_id=NULL,phase=5,epoch=epoch+1 WHERE owner IS NOT NULL");
                NativeSaveExport.Seed(db,tx);
                sql.Execute("DELETE FROM s9a1_pending");
                ValidatePlayersFile(sql);
                ValidateExtensions(sql);
                if(sql.Value("SELECT count(*) FROM s9a1_local_entry_characters") is not long count||
                    !Equals(count,sql.Value("SELECT count(*) FROM character"))||
                    !Equals(count,sql.Value("SELECT count(*) FROM s9a1_roster")))
                    throw new InvalidDataException("迁移后的角色和 CID 映射数量不一致。");
                var checker=new SqliteStateStore(staged);
                foreach(string account in accounts)
                {
                    using var scope=LocalAccountContext.Use(account);
                    await checker.CheckPlayerRowsAsync(db,tx,token);
                }
                token.ThrowIfCancellationRequested();
                tx.Commit();
            }
            token.ThrowIfCancellationRequested();
            File.Move(staged,path);
        }
        finally
        {
            foreach(string suffix in new[]{"","-journal","-wal","-shm"})File.Delete(staged+suffix);
        }
    }
}
