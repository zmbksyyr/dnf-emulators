using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

public sealed record ReleaseDatabaseSeedReport(string Account,long Cera,int Characters,string Policy,string SHA256);

/// <summary>Creates a new distribution database, never opens an existing player database.</summary>
public static class ReleaseDatabaseSeed
{
    public const long InitialCera=1_000_000;
    public const string Policy="release-local-account/v1";

    public static async Task<ReleaseDatabaseSeedReport> CreateAsync(string destination,CancellationToken token)
    {
        destination=Path.GetFullPath(destination);
        token.ThrowIfCancellationRequested();
        RefuseExisting(destination);
        string directory=Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        string staging=Path.Combine(directory,".release-seed-"+Guid.NewGuid().ToString("N")+".db");
        bool owned=false;
        try
        {
            // A private, uniquely created staging file is never the running
            // store. Only a completely verified database gets its final name.
            using(new FileStream(staging,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){owned=true;}
            var store=new SqliteStateStore(staging);
            await store.InitializeAsync(token);
            await store.InitializeLocalEntryAsync(token);
            string receipt=JsonSerializer.Serialize(new {Policy,Account="local",Cera=InitialCera,Characters=0,
                Build=typeof(ReleaseDatabaseSeed).Assembly.ManifestModule.ModuleVersionId});
            using(var db=Connection(staging,false))
            {
                await db.OpenAsync(token);
                using var transaction=db.BeginTransaction();
                using var command=db.CreateCommand();command.Transaction=transaction;
                command.CommandText="""
                    UPDATE local_entry_accounts SET cera=$cera
                    WHERE account='local' AND cera=0 AND owner IS NULL AND epoch=0 AND phase=5
                        AND selected_id IS NULL AND asset_revision=0 AND length(game_options)=0 AND length(hotkeys)=0
                        AND NOT EXISTS(SELECT 1 FROM local_entry_characters)
                        AND NOT EXISTS(SELECT 1 FROM foundation_state);
                    """;
                command.Parameters.AddWithValue("$cera",InitialCera);
                if(await command.ExecuteNonQueryAsync(token)!=1)throw new InvalidDataException("Release seed is not a pristine local account");
                command.Parameters.Clear();
                command.CommandText="INSERT INTO foundation_state(key,value) VALUES($key,$receipt)";
                command.Parameters.AddWithValue("$key",Policy);command.Parameters.AddWithValue("$receipt",receipt);
                await command.ExecuteNonQueryAsync(token);
                token.ThrowIfCancellationRequested();await transaction.CommitAsync(token);
            }
            using(var db=Connection(staging,true))
            {
                await db.OpenAsync(token);
                using var command=db.CreateCommand();command.CommandText="PRAGMA integrity_check";
                if((string?)await command.ExecuteScalarAsync(token)!="ok")throw new InvalidDataException("Release database integrity check failed");
                command.CommandText="PRAGMA foreign_key_check";
                using(var reader=await command.ExecuteReaderAsync(token))
                    if(await reader.ReadAsync(token))throw new InvalidDataException("Release database foreign key check failed");
                command.CommandText="""
                    SELECT count(*) FROM local_entry_accounts WHERE account='local' AND cera=$cera
                        AND owner IS NULL AND epoch=0 AND phase=5 AND selected_id IS NULL AND asset_revision=0
                        AND (SELECT count(*) FROM local_entry_characters)=0
                        AND (SELECT value FROM foundation_state WHERE key=$key)=$receipt;
                    """;
                command.Parameters.AddWithValue("$cera",InitialCera);command.Parameters.AddWithValue("$key",Policy);
                command.Parameters.AddWithValue("$receipt",receipt);
                if(Convert.ToInt64(await command.ExecuteScalarAsync(token))!=1)throw new InvalidDataException("Release seed readback failed");
            }
            // The runtime store enables WAL for normal gameplay. A standalone
            // release seed must be reduced to one portable database file before
            // it is moved into the package.
            using(var cleanup=Connection(staging,false))
            {
                await cleanup.OpenAsync(token);
                using var command=cleanup.CreateCommand();
                command.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";
                await command.ExecuteNonQueryAsync(token);
                command.CommandText="PRAGMA journal_mode=DELETE";
                await command.ExecuteScalarAsync(token);
            }
            foreach(string suffix in new[]{"-wal","-shm","-journal"})
                if(File.Exists(staging+suffix))throw new IOException("Release seed has unresolved SQLite side files");
            string hash;
            using(var file=File.OpenRead(staging))hash=Convert.ToHexString(SHA256.HashData(file));
            token.ThrowIfCancellationRequested();RefuseExisting(destination);
            File.Move(staging,destination,overwrite:false);
            return new("local",InitialCera,0,Policy,hash);
        }
        finally
        {
            // These names belong only to the new staging file, never destination.
            if(owned)foreach(string suffix in new[]{"","-wal","-shm","-journal"})
                try{File.Delete(staging+suffix);}catch(IOException){ }
        }
    }
    private static SqliteConnection Connection(string path,bool readOnly)=>new(new SqliteConnectionStringBuilder
    {
        DataSource=SqliteWindowsLoader.DatabasePath(path),Pooling=false,ForeignKeys=true,
        Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWrite
    }.ToString());
    private static void RefuseExisting(string path)
    {
        foreach(string suffix in new[]{"","-wal","-shm","-journal"})
            if(File.Exists(path+suffix)||Directory.Exists(path+suffix))
                throw new IOException("Release seed requires a new database path; existing files are never overwritten: "+path);
    }
}
