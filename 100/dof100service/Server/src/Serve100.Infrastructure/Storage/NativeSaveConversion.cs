using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

public sealed record SaveConversionReport(string Direction,int Characters,string FileName,string SHA256,
    Guid BuildId,List<string> Warnings);

// A conversion never opens either live store for writes. Snapshot through SQLite so committed
// WAL pages participate. Only publish a complete, closed, self-contained file and its report.
public static class NativeSaveConversion
{
    internal static SqliteConnection Open(string path,bool writable)
    {
        SqliteWindowsLoader.Register();
        var db=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=SqliteWindowsLoader.DatabasePath(path),Pooling=false,ForeignKeys=true,
            Mode=writable?SqliteOpenMode.ReadWrite:SqliteOpenMode.ReadOnly,DefaultTimeout=10}.ToString());
        try
        {
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="PRAGMA trusted_schema=OFF";
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void Snapshot(string source,string copy)
    {
        using var original=Open(source,false);
        using(new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        using var output=Open(copy,true);
        original.BackupDatabase(output);
        Check(output);
    }

    // A portable backup includes committed WAL frames. Never initialize either
    // server's tables, import characters or rewrite account identities here.
    public static void CopyPlayers(string source,string destination)
    {
        source=Path.GetFullPath(source);
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(!File.Exists(source))throw new FileNotFoundException("找不到来源存档。",source);
        if(Path.Exists(destination))throw new IOException("取档目录已存在，拒绝覆盖。");
        string parent=Path.GetDirectoryName(destination)??throw new IOException("需要输出子目录。");
        string stage=Path.Combine(parent,".snapshot-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(stage,"players.sqlite3");
        Directory.CreateDirectory(stage);
        try
        {
            Snapshot(source,file);
            using(var check=Open(file,false))
            using(var query=check.CreateCommand())
            {
                query.CommandText="PRAGMA user_version";
                if(query.ExecuteScalar() is not 2L)throw new InvalidDataException("仅支持 v2 存档。");
                query.CommandText="""
                    SELECT COUNT(*) FROM sqlite_schema WHERE type='table'
                    AND name IN ('account','character','native_progress','native_inventory','native_item')
                    """;
                if(query.ExecuteScalar() is not 5L)throw new InvalidDataException("缺少角色存档表。");
            }
            if(Directory.EnumerateFileSystemEntries(stage).Any(p=>p!=file))
                throw new IOException("快照仍有未合入文件。");
            Directory.Move(stage,destination);
        }
        finally
        {
            if(Directory.Exists(stage))
            {
                foreach(string suffix in new[]{"","-journal","-wal","-shm"})File.Delete(file+suffix);
                Directory.Delete(stage);
            }
        }
    }

    private static void Check(SqliteConnection db)
    {
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA journal_mode=DELETE";
        if(!string.Equals(cmd.ExecuteScalar() as string,"delete",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("不能得到独立 SQLite 文件。");
        cmd.CommandText="PRAGMA integrity_check";
        if(cmd.ExecuteScalar() as string!="ok")throw new InvalidDataException("存档未通过 SQLite 完整性检查。");
        cmd.CommandText="PRAGMA foreign_key_check";
        if(cmd.ExecuteScalar()!=null)throw new InvalidDataException("存档存在孤立引用。");
    }

    public static async Task<SaveConversionReport> CreateAsync(bool import,string source,string basis,string destination,CancellationToken token)
    {
        source=Path.GetFullPath(source);basis=Path.GetFullPath(basis);
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(Path.Exists(destination))throw new IOException("输出目录必须是新目录，已存在的存档不会被覆盖。");
        if(!File.Exists(source)||!(import?Directory.Exists(basis):File.Exists(basis)))
            throw new FileNotFoundException("请检查来源库、服务端目录或导出使用的成品服底库。");
        string parent=Path.GetDirectoryName(destination)??throw new IOException("需要输出子目录。");
        Directory.CreateDirectory(parent);
        string stage=Path.Combine(parent,".convert-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string snapshot=Path.Combine(stage,"input.db");
        string name=import?"next-local.db":"players.sqlite3",result=Path.Combine(stage,name);
        try
        {
            token.ThrowIfCancellationRequested();
            Snapshot(source,snapshot);
            if(!import)
            {
                // Exercise the same versioned upgrade as the server, only on the private snapshot.
                using(var inspect=Open(snapshot,false))
                using(var cmd=inspect.CreateCommand())
                {
                    cmd.CommandText="SELECT version FROM next_schema_modules WHERE module='local-entry'";
                    if(cmd.ExecuteScalar() is not long)throw new InvalidDataException("不是已登记的本服存档。");
                }
                var copy=new SqliteStateStore(snapshot);
                await copy.InitializeLocalEntryAsync(token);
                using var upgraded=Open(snapshot,true);
                Check(upgraded);
            }
            List<string> notes=[];
            int count;
            using(var input=Open(snapshot,false))
            {
                if(import)
                {
                    using(new FileStream(result,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                    var store=new SqliteStateStore(result);
                    await store.InitializeAsync(token);
                    await store.InitializeLocalEntryAsync(token);
                    using var output=Open(result,true);
                    count=await store.ImportNativeAsync(input,output,basis,notes,token);
                    Check(output);
                }
                else
                {
                    Snapshot(basis,result);
                    using var output=Open(result,true);
                    count=NativeSaveExport.Write(input,output,notes);
                    Check(output);
                }
            }
            if(import)
            {
                using var verify=Open(result,false);
                await new SqliteStateStore(result).VerifyNativeImportAsync(verify,count,token);
            }
            token.ThrowIfCancellationRequested();
            // The private input snapshot may have acquired sidecars during
            // schema upgrade. All handles to it are closed before publication.
            foreach(string suffix in new[]{"","-wal","-shm","-journal"})File.Delete(snapshot+suffix);
            if(Directory.EnumerateFileSystemEntries(stage).Any(p=>p!=result))
                throw new IOException("临时库尚有未合并文件。");
            string hash;
            using(var file=File.OpenRead(result))hash=Convert.ToHexString(await SHA256.HashDataAsync(file,token));
            var report=new SaveConversionReport(import?"service100 -> S9A1":"S9A1 -> service100",count,name,hash,
                typeof(NativeSaveConversion).Module.ModuleVersionId,notes);
            await File.WriteAllTextAsync(Path.Combine(stage,"report.json"),JsonSerializer.Serialize(report,
                new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}),token);
            token.ThrowIfCancellationRequested();
            Directory.Move(stage,destination);
            return report;
        }
        finally
        {
            if(Directory.Exists(stage))
            {
                foreach(var file in new[]{snapshot,result,Path.Combine(stage,"report.json")})
                    foreach(var suffix in new[]{"","-wal","-shm","-journal"})File.Delete(file+suffix);
                Directory.Delete(stage);
            }
        }
    }
}
