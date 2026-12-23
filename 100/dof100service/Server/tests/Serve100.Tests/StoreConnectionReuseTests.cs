using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// 多人并发：一个玩家卡住不拖累别人；复用连接不带上一次的残留；校验只查本账号但仍拦重复物品。
internal static class StoreConnectionReuseTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("A stalled player holds only their own projection gate",Gate);
        yield return("Reused save connections write the same native rows as fresh ones",Same);
        yield return("Reused save connections are never handed to two owners at once",Exclusive);
        yield return("Checkpoint releases reused connections and the store keeps working",Checkpoint);
        yield return("Role transfer attaches its login database on a separate connection every time",Transfer);
        yield return("Asset validation ignores other accounts but still rejects a cross-table duplicate",Duplicate);
    }

    private sealed class Handler(Func<RouteContext,Task> run):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {await run(context);return new("Test");}
    }
    private static async Task Gate()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource();
        await using var slow=new GameSession(8,new FoundationExecutor());await using var other=new GameSession(8,new FoundationExecutor());
        int inside=0,most=0;
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,5000);
        var route=LocalRevivalModule.Routes([new(key,new Handler(async context=>
        {
            if(!ReferenceEquals(context.Session,slow))return;
            most=Math.Max(most,Interlocked.Increment(ref inside));entered.TrySetResult();
            await release.Task;Interlocked.Decrement(ref inside);
        }))]).Single(row=>row.Key==key).Value;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,5000,1,new byte[1]),TransportKind.Game,PacketDirection.ClientToServer);
        Task Send(GameSession session)=>route.HandleAsync(packet,new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask),default).AsTask();
        var first=Send(slow);await entered.Task;var second=Send(slow);
        await Send(other).WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(!first.IsCompleted&&!second.IsCompleted,"The same player's requests must stay in order");
        release.SetResult();await Task.WhenAll(first,second);Check.Equal(1,most);
    }

    private sealed class Player
    {
        internal required string Path;internal required SqliteStateStore Store;
        internal LocalAccountSnapshot Account=null!;internal LocalAssetsSnapshot Assets=null!;
        internal async Task Login()
        {
            using(var write=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();Account=write.Proposed;}
            using(var write=await Store.PrepareSaveAsync(Account,Account with{Selected=Account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
            {write.Commit();Account=write.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
        }
        internal async Task Gold(long amount)
        {
            var next=LocalAssetMutations.PlanChange(Account,Assets,[],[],new(Gold:amount),new("test:"+Guid.NewGuid().ToString("N"),"{}","{}"));
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
    }
    private static async Task<string> Save(string name)
    {
        var source=await LocalGmGameTests.New(name);
        string path=System.IO.Path.Combine(Program.Work,name+"-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);return path;
    }
    private static async Task<Player> Open(string path,bool reuse)
    {
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!,reuseConnections:reuse);
        await store.InitializeLocalEntryAsync(default);
        var player=new Player{Path=path,Store=store};await player.Login();return player;
    }
    private static async Task<long> Captured(SqliteStateStore store)
    {
        using var db=store.NewStoreConnection();await db.OpenAsync();using var sql=db.CreateCommand();
        sql.CommandText="SELECT COUNT(*) FROM sqlite_temp_schema WHERE name='s9a1_dirty'";
        if((long)sql.ExecuteScalar()! ==0)return -1;
        sql.CommandText="SELECT (SELECT COUNT(*) FROM temp.s9a1_dirty)+(SELECT COUNT(*) FROM temp.s9a1_before_character)";
        return (long)sql.ExecuteScalar()!;
    }
    private static string NativeCharacter(string path)
    {
        using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
        using var sql=db.CreateCommand();
        sql.CommandText="SELECT * FROM character ORDER BY id";
        using var rows=sql.ExecuteReader();var text=new System.Text.StringBuilder();
        while(rows.Read())for(int i=0;i<rows.FieldCount;i++)
            text.Append(rows.GetName(i)).Append('=').Append(rows.GetValue(i) is byte[] raw?Convert.ToHexString(raw):rows.GetValue(i)).Append('\n');
        return text.ToString();
    }

    private static async Task Same()
    {
        string path=await Save("reuse-same"),copy=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,"fresh","players.sqlite3");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy)!);File.Copy(path,copy);
        var fresh=await Open(copy,false);var reused=await Open(path,true);
        try
        {
            Check.Equal(-1L,await Captured(fresh.Store));Check.Equal(0L,await Captured(reused.Store));
            foreach(var player in new[]{fresh,reused})
            {
                await player.Gold(100);
                // A write that never enters the native projection leaves captured rows on a reused connection.
                using(var db=player.Store.NewStoreConnection())
                {
                    await db.OpenAsync();using var tx=await db.BeginWriteAsync(default);using var sql=db.CreateCommand();sql.Transaction=tx;
                    sql.CommandText="UPDATE s9a1_local_entry_characters SET gold=gold+5;UPDATE s9a1_local_entry_characters SET gold=gold-5";
                    sql.ExecuteNonQuery();tx.CommitWrite();
                }
            }
            Check.True(await Captured(reused.Store)>0,"The case must really reuse the contaminated connection");
            foreach(var player in new[]{fresh,reused}){await player.Gold(23);await player.Gold(1);}
            Check.Equal(0L,await Captured(reused.Store));
            Check.Equal(fresh.Assets.Gold,reused.Assets.Gold);
            Check.Equal(NativeCharacter(copy),NativeCharacter(path));
            // An abandoned save rolls back and must not leak into the next one.
            var next=LocalAssetMutations.PlanChange(reused.Account,reused.Assets,[],[],new(Gold:999),new("test:abandoned","{}","{}"));
            (await reused.Store.PrepareGameplayChangeAsync(reused.Account,reused.Assets,reused.Account.Selected!,next,default)).Dispose();
            await fresh.Gold(7);await reused.Gold(7);
            Check.Equal(fresh.Assets.Gold,reused.Assets.Gold);Check.Equal(NativeCharacter(copy),NativeCharacter(path));
        }
        finally{await reused.Store.CheckpointPlayersAsync(default);}
    }

    private static async Task Exclusive()
    {
        string path=await Save("reuse-exclusive");
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!,reuseConnections:true);
        await store.InitializeLocalEntryAsync(default);
        // Growing and shrinking bursts keep the provider creating connections while others are taken and returned.
        // Two store objects holding one native handle is the failure, whatever SQL it would corrupt.
        var held=new System.Collections.Concurrent.ConcurrentDictionary<IntPtr,int>();int shared=0,opened=0;
        void Use()
        {
            using var db=store.NewStoreConnection();db.Open();var handle=db.Handle!.DangerousGetHandle();
            if(!held.TryAdd(handle,0))Interlocked.Increment(ref shared);
            Interlocked.Increment(ref opened);Thread.SpinWait(200);held.TryRemove(handle,out _);
        }
        try
        {
            for(int round=0;round<30;round++)
            {
                var threads=Enumerable.Range(0,48).Select(_=>new Thread(()=>{for(int i=0;i<20;i++)Use();})).ToArray();
                foreach(var thread in threads)thread.Start();foreach(var thread in threads)thread.Join();
                using var any=(StoreConnection)store.NewStoreConnection();any.ClearReused();
            }
            Console.WriteLine($"REUSE opened={opened} shared={shared}");Check.Equal(0,shared);
        }
        finally{await store.CheckpointPlayersAsync(default);}
    }

    private static async Task Checkpoint()
    {
        string path=await Save("reuse-checkpoint");var player=await Open(path,true);await player.Gold(5);
        await player.Store.CheckpointPlayersAsync(default);
        // Exclusive access proves no idle handle survived; the shutdown copy instructions rely on it.
        using(File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
        Check.True(!File.Exists(path+"-wal")||new FileInfo(path+"-wal").Length==0);
        await player.Gold(6);await player.Store.CheckpointPlayersAsync(default);
    }

    private static async Task Transfer()
    {
        string path=await Save("reuse-transfer"),login=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,"accounts.db");
        using(var db=new SqliteConnection($"Data Source={login};Pooling=False")){db.Open();using var sql=db.CreateCommand();sql.CommandText="CREATE TABLE probe(n)";sql.ExecuteNonQuery();}
        var player=await Open(path,true);
        try
        {
            for(int i=0;i<3;i++)
            {
                await player.Gold(1);
                await player.Store.TransferPlayersAsync("copy"+i,login,(db,tx)=>
                {using var sql=db.CreateCommand();sql.Transaction=tx;sql.CommandText="SELECT COUNT(*) FROM gm_login.probe";return sql.ExecuteScalar();},default);
            }
            await player.Gold(1);
        }
        finally{await player.Store.CheckpointPlayersAsync(default);}
    }

    private static async Task Duplicate()
    {
        string path=await Save("scoped-validate");var player=await Open(path,false);
        void Sql(string text){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var sql=db.CreateCommand();sql.CommandText=text;Check.Equal(1,sql.ExecuteNonQuery());}
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        var granted=LocalAssetMutations.PlanChange(player.Account,player.Assets,[],[new(template,2,new(0,0))],new(),new("test:item","{}","{}"));
        using(var write=await player.Store.PrepareGameplayChangeAsync(player.Account,player.Assets,player.Account.Selected!,granted,default))
        {write.Commit();player.Account=write.ProposedAccount;player.Assets=write.ProposedAssets;}
        string uid=LocalItemRules.All(player.Assets).First(row=>row.Template.TemplateId==110).InstanceId.ToString("N");
        // Another account already holds an unfinished staging row: it is not this player's save to reject.
        Sql("PRAGMA ignore_check_constraints=ON;PRAGMA foreign_keys=OFF;"+Copy("s9a1_local_item_assets","s9a1_local_item_assets",new string('1',32),"255"));
        await player.Gold(3);
        // The same identity in another table, held by another account, is still corruption.
        Sql("PRAGMA ignore_check_constraints=ON;PRAGMA foreign_keys=OFF;INSERT INTO s9a1_local_shared_material_assets(account,instance_id,template_json,count,slot,attributes_json,raw119,detail)"
            +$" SELECT 'other',instance_id,template_json,count,363,attributes_json,raw119,detail FROM s9a1_local_item_assets WHERE instance_id='{uid}'");
        bool rejected=false;
        try{await player.Gold(3);}catch(InvalidDataException){rejected=true;}
        Check.True(rejected,"A duplicate identity in another table must reject the save");

        string Copy(string from,string to,string id,string location)
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var sql=db.CreateCommand();
            sql.CommandText=$"SELECT name FROM pragma_table_info('{from}')";using var rows=sql.ExecuteReader();var names=new List<string>();
            while(rows.Read())names.Add(rows.GetString(0));
            string values=string.Join(',',names.Select(n=>n switch{"account"=>"'other'","instance_id"=>$"'{id}'","location"=>location,"character_id"=>"NULL",_=>n}));
            return $"INSERT INTO {to}({string.Join(',',names)}) SELECT {values} FROM {from} WHERE instance_id='{uid}'";
        }
    }
}
