using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db = Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private readonly string? _playersRoot;
    private readonly string? _playersPath;
    private readonly SemaphoreSlim _bootstrap=new(1,1);
    private volatile bool _ready;

    // Set only for the running server: idle pooled handles keep the save file open until the shutdown checkpoint.
    private readonly string? _reusedConnectionString;

    private SqliteStateStore(string players,string serverRoot,ILocalAssetCarryPolicy? carry,bool reuseConnections):this(players,carry)
    {
        _playersRoot=Path.GetFullPath(serverRoot);
        _playersPath=Path.GetFullPath(players);
        _connectionString=new SqliteConnectionStringBuilder(_connectionString){Mode=SqliteOpenMode.ReadWrite}.ToString();
        if(reuseConnections)
        {
            NativeSaveExport.PrepareInventoryWrites();
            _reusedConnectionString=new SqliteConnectionStringBuilder(_connectionString){Pooling=true}.ToString();
        }
    }

    private TimeProvider OnlineClock {get;init;}=TimeProvider.System;
    public static SqliteStateStore OpenPlayers(string path,string serverRoot,ILocalAssetCarryPolicy? carryPolicy=null,TimeProvider? clock=null,
        bool reuseConnections=false)=>new(path,serverRoot,carryPolicy,reuseConnections){OnlineClock=clock??TimeProvider.System};

    internal SqliteConnection NewStoreConnection()=>_playersRoot==null?new StoreConnection(_connectionString,_writeQueue):
        new NativeStorageSql.PlayersConnection(_reusedConnectionString??_connectionString,_writeQueue);
    // Reused connections carry the TEMP capture triggers. Editing, transfer, startup and checkpoint work
    // ATTACHes files or rewrites whole tables, so it must not share them.
    private SqliteConnection NewSeparateConnection()=>_playersRoot==null?NewStoreConnection():
        new NativeStorageSql.PlayersConnection(_connectionString,_writeQueue);

    public async Task CheckpointPlayersAsync(CancellationToken token)
    {
        if(_playersRoot==null||!_ready)return;
        if(_reusedConnectionString!=null)
            using(var pooled=(StoreConnection)NewStoreConnection())pooled.ClearReused();
        using var db=NewSeparateConnection();
        await db.OpenAsync(token);
        await Checkpoint();
        _receiptSnapshots.Clear();
        Array.Clear(_gameplayJson);

        async Task Checkpoint()
        {
            using var command=db.CreateCommand();
            command.CommandText="PRAGMA wal_checkpoint(TRUNCATE)";
            using var result=await command.ExecuteReaderAsync(token);
            if(!await result.ReadAsync(token)||result.GetInt32(0)!=0||result.GetInt32(1)>0)
                throw new IOException("存档仍有未合入的 WAL 页，请关闭其他数据库连接后再复制 players.sqlite3。");
        }
    }

    private static void BeginPlayersWrite(SqliteConnection db,SqliteTransaction tx)
    {
        if(db is not NativeStorageSql.PlayersConnection)return;
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM s9a1_pending LIMIT 1")!=null)
            throw new InvalidDataException("原生表在服务运行期间被其他程序修改。请停服后重新打开存档。");
        if(sql.Value("SELECT 1 FROM sqlite_temp_schema WHERE type='table' AND name='s9a1_dirty'")!=null)
        {
            // A reused connection keeps the triggers. Writes outside this method were captured too; start from nothing.
            sql.Execute("""
                DELETE FROM temp.s9a1_dirty;
                DELETE FROM temp.s9a1_before_account;
                DELETE FROM temp.s9a1_before_character;
                DELETE FROM temp.s9a1_before_items;
                """);
            return;
        }
        sql.Execute("CREATE TEMP TABLE s9a1_dirty(domain TEXT,id INTEGER,account TEXT,PRIMARY KEY(domain,id,account))");
        NativeSaveExport.InstallDelta(db,tx);
    }

    // This is part of preparation. Errors before COMMIT abort both the native rows and
    // the extension rows, so the session can never publish just one side of the change.
    private static void FlushPlayers(SqliteConnection db,SqliteTransaction tx,CancellationToken token,Guid? upgradedEquipment=null)
    {
        if(db is not NativeStorageSql.PlayersConnection)return;
        token.ThrowIfCancellationRequested();
        var sql=new Db(db,tx);
        if(sql.Value("SELECT 1 FROM temp.s9a1_dirty LIMIT 1")!=null)
            NativeSaveExport.Flush(db,tx,upgradedEquipment);
        sql.Execute("DELETE FROM s9a1_pending;DELETE FROM temp.s9a1_dirty;");
        token.ThrowIfCancellationRequested();
    }

    private async Task InitializePlayersAsync(CancellationToken token)
    {
        if(_ready)return;
        await _bootstrap.WaitAsync(token);
        try
        {
            if(_ready)return;
            if(!File.Exists(_playersPath!))
                await CreatePlayersAsync(_playersPath!,Path.Combine(Path.GetDirectoryName(_playersPath!)!,"next-local.db"),null,token);
            using var db=NewSeparateConnection();
            await db.OpenAsync(token);
            using var tx=db.BeginTransaction();
            var sql=new Db(db,tx);
            ValidatePlayersFile(sql);
            bool first=sql.Value("SELECT 1 FROM sqlite_schema WHERE type='table' AND name='s9a1_store'")==null;
            if(first)await CreateExtensionsAsync(db,tx,null,token);
            if(sql.Value("SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'") is 39L)
            {
                await SqliteSchemaMigrations.WidenGemPartitionAsync(db,tx,"s9a1_local_item_assets",token);
                sql.Execute("UPDATE s9a1_next_schema_modules SET version=40 WHERE module='local-entry' AND version=39");
            }
            if(sql.Value("SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'") is 40L)
            {
                await SqliteSchemaMigrations.UpgradeReceiptEntriesAsync(db,tx,token);
                sql.Execute("UPDATE s9a1_next_schema_modules SET version=41 WHERE module='local-entry' AND version=40");
            }
            if(sql.Value("SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'") is 41L)
            {
                await SqliteReceiptIndex.UpgradeAsync(db,tx,token);
                sql.Execute("UPDATE s9a1_next_schema_modules SET version=42 WHERE module='local-entry' AND version=41");
            }
            if(sql.Value("SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'") is 42L)
            {
                sql.Execute(SqliteSchemaMigrations.EventCeraColumn("s9a1_local_entry_accounts"));
                sql.Execute("""
                    UPDATE s9a1_local_entry_accounts SET event_cera=coalesce((SELECT max(0,min(p.event_points,2147483647)) FROM native_cash_points p
                        JOIN s9a1_accounts m ON m.native_id=p.account_id WHERE m.local_key=s9a1_local_entry_accounts.account),0)
                    """);
                sql.Execute("UPDATE s9a1_next_schema_modules SET version=43 WHERE module='local-entry' AND version=42");
            }
            ValidateExtensions(sql);
            UpgradeChangeLog(sql);
            // Performance only: ordinary indexes are outside the versioned schema, and older builds still open the file.
            sql.Execute("""
                CREATE INDEX IF NOT EXISTS s9a1_perf_item_inventory ON s9a1_local_item_assets(account,location,slot,character_id,instance_id);
                CREATE INDEX IF NOT EXISTS s9a1_perf_weapon_inventory ON s9a1_local_weapon_assets(account,location,slot,character_id,instance_id);
                DROP INDEX IF EXISTS s9a1_perf_item_account;
                DROP INDEX IF EXISTS s9a1_perf_weapon_account;
                """);
            await RefreshPlayersAsync(db,tx,first,token);
            ImportGmPremiums(sql);
            // Reconcile outside edits first, then move by UID through the normal two-way
            // save path so native_item, locks, expiry and the local projection stay together.
            BeginPlayersWrite(db,tx);
            SqliteSchemaMigrations.MoveLegacyGems(db,tx,token);
            FlushPlayers(db,tx,token);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            _ready=true;
        }
        finally{_bootstrap.Release();}
    }

    private static void ValidatePlayersFile(Db sql)
    {
        if(sql.Value("PRAGMA user_version") is not 2L)
            throw new InvalidDataException("players.sqlite3 不属于当前支持的成品服版本，原文件未改动。");
        foreach(string name in new[]{"account","character","native_skills","native_progress","native_inventory",
            "native_item","native_item_growth","native_quests","native_position","native_storage","native_account_vault",
            "native_cash_wallet","native_cash_points","native_character_doc","native_advancement","native_dungeon_fatigue"})
            if(sql.Value("SELECT 1 FROM sqlite_schema WHERE type='table' AND name=@p0",name)==null)
                throw new InvalidDataException($"成品存档缺少必需表 {name}。");
        if(sql.Value("PRAGMA quick_check") as string!="ok"||sql.Value("PRAGMA foreign_key_check")!=null)
            throw new InvalidDataException("成品存档的完整性或外键校验失败。");
    }

    private static void ValidateExtensions(Db sql)
    {
        if(sql.Value("SELECT version FROM s9a1_store WHERE id=1") is not 1L||
           sql.Value("SELECT version FROM s9a1_next_schema_modules WHERE module='local-entry'") is not long version||
           version!=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Count)
            throw new InvalidDataException("不支持的本服扩展版本，未覆盖已有数据。");
        if(sql.Value("""
            SELECT 1 FROM s9a1_accounts m LEFT JOIN account a ON m.native_id=a.id
            WHERE a.id IS NULL OR a.name<>m.native_name LIMIT 1
            """)!=null)throw new InvalidDataException("原账号身份已被更换，不能自动重新分配角色。");
    }

    // Use the already validated local schema as the definition for extension objects.
    // This is a schema-only in-memory catalog on first use. No second on-disk player store.
    private static async Task CreateExtensionsAsync(SqliteConnection db,SqliteTransaction tx,SqliteConnection? migrated,CancellationToken token)
    {
        using var catalog=new SqliteConnection("Data Source=:memory:;Foreign Keys=True;Pooling=False");
        await catalog.OpenAsync(token);
        await SqliteSchemaMigrations.InitializeAsync(catalog,NextSchemaModule.Foundation,token);
        await SqliteSchemaMigrations.InitializeAsync(catalog,NextSchemaModule.LocalEntry,token);
        using var reference=catalog.BeginTransaction(deferred:true);
        var original=new Db(catalog,reference);
        var sql=new Db(db,tx);
        var ddl=original.Read("""
            SELECT name,type,sql FROM sqlite_schema WHERE sql IS NOT NULL
            AND name NOT GLOB 'sqlite_*' AND name NOT GLOB 'native_*'
            ORDER BY CASE type WHEN 'table' THEN 1 WHEN 'index' THEN 2 WHEN 'view' THEN 3 ELSE 4 END,rowid
            """,r=>(Name:r.GetString(0),Type:r.GetString(1),Sql:r.GetString(2)));
        sql.Execute("""
            CREATE TABLE s9a1_store(id INTEGER PRIMARY KEY CHECK(id=1),version INTEGER NOT NULL);
            INSERT INTO s9a1_store VALUES(1,1);
            CREATE TABLE s9a1_accounts(local_key TEXT PRIMARY KEY,native_id INTEGER UNIQUE NOT NULL,
                native_name TEXT NOT NULL,foreign_only INTEGER NOT NULL DEFAULT 0 CHECK(foreign_only IN(0,1)));
            CREATE TABLE s9a1_roster(local_id INTEGER PRIMARY KEY,native_id INTEGER NOT NULL UNIQUE,creation_id TEXT NOT NULL);
            CREATE TABLE s9a1_pending(domain TEXT NOT NULL,id INTEGER NOT NULL,list INTEGER NOT NULL,slot INTEGER NOT NULL,
                PRIMARY KEY(domain,id,list,slot)) WITHOUT ROWID;
            """);
        using var legacy=migrated?.BeginTransaction(deferred:true);
        var rows=migrated==null?original:new Db(migrated,legacy!);
        foreach(var obj in ddl)
        {
            token.ThrowIfCancellationRequested();
            string name=NativeStorageSql.Rewrite(obj.Name);
            if(name!="s9a1_"+obj.Name)throw new InvalidDataException("缺失扩展存储映射 "+obj.Name);
            sql.Execute(NativeStorageSql.Rewrite(obj.Sql));
            if(obj.Type!="table")continue;
            CopyTable(rows,sql,obj.Name,name,token);
        }
        NativeSaveExport.EnsureSidecar(db,tx);
        InstallChangeLog(sql);
    }

    private static void CopyTable(Db from,Db to,string source,string target,CancellationToken token)
    {
        using var src=from.ReaderCommand($"SELECT * FROM {source}");
        using var reader=src.ExecuteReader();
        var values=new object[reader.FieldCount];
        string names=string.Join(',',Enumerable.Range(0,values.Length).Select(i=>"\""+reader.GetName(i).Replace("\"","\"\"")+"\""));
        string args=string.Join(',',Enumerable.Range(0,values.Length).Select(i=>"@p"+i));
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            reader.GetValues(values);
            to.Execute($"INSERT INTO {target}({names}) VALUES({args})",values);
        }
    }

    // Authentication remains with the server that owns it. An S9A1 account gets an
    // independent native identity, never another user's credential or a shared password.
    private static void AddPlayersAccount(Db sql,string key)
    {
        string name="s9a1_"+Guid.NewGuid().ToString("N")[..10];
        sql.Execute("INSERT INTO account(name,salt,verifier) VALUES(@p0,@p1,@p2)",
            name,RandomNumberGenerator.GetBytes(16),RandomNumberGenerator.GetBytes(32));
        sql.Execute("INSERT INTO s9a1_accounts(local_key,native_id,native_name) VALUES(@p0,last_insert_rowid(),@p1)",key,name);
    }

    private static void EnsurePlayersAccount(SqliteConnection db,SqliteTransaction tx,string key)
    {
        if(db is not NativeStorageSql.PlayersConnection)return;
        var sql=new Db(db,tx);
        var existing=sql.Value("SELECT foreign_only FROM s9a1_accounts WHERE local_key=@p0",key);
        if(existing is 1L)throw new InvalidDataException("尚未绑定的成品服账号不能由同名本地登录接管。");
        if(existing==null)AddPlayersAccount(sql,key);
    }
}
