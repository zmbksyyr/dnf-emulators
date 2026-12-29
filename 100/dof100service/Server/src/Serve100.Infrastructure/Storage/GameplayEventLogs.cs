using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

// 流水只供查询，不参与背包扣除、重放判定或发奖。两个文件各用一个有界队列和独立事务，
// 队员、玩家主库、另一个业务都不等这里的 I/O。只在原事务成功后投递。
public sealed class GameplayEventLogs : IAsyncDisposable
{
    private sealed record Entry(long At,string Account,int Character,long Revision,string Kind,uint Template,long Count,string Detail);
    private readonly Writer _combat,_boxes;
    private readonly Action<string,Exception> _warn;
    public GameplayEventLogs(string database,Action<string,Exception> warn)
    {
        SqliteWindowsLoader.Register();
        _warn=warn;
        _combat=new(database+".combat.db",warn);
        _boxes=new(database+".boxes.db",warn);
    }

    public void Record(SessionCommand command,SessionSnapshot state,IModuleOutcome? outcome,LocalDungeonSaveWindow? window)
    {
        try
        {
            if(state.Get<LocalAccountSnapshot>() is not {Selected:{} player} account)return;
            if(outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted,Apply:true,
                Run:{Scene:{} room,Definition:{} dungeon} run,Assets:{} assets,Actor:>0} kill)
            {
                var key=LocalDungeonCombatRules.DeathKey(run,room,kill.Actor);
                if(!assets.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=assets.Revision)return;
                int index=kill.Actor-LocalDungeonNavigation.SceneActorBase(run);
                if((uint)index>=(uint)room.Monsters.Length)return;
                var detail=JsonSerializer.Serialize(new {run.RunId,Dungeon=dungeon.Id,room.MapId,kill.Actor,kill.ExperienceAward,
                    Drops=kill.Drops.Length,Receipt=key});
                var row=new Entry(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),account.Account,player.Id,assets.Revision,
                    "Death",room.Monsters[index].Code,1,detail);
                if(window==null)_combat.Post(row);
                else window.AfterSave(()=>_combat.Post(row));
            }
            else if(LocalBoxEvent.From(command,outcome) is {} box)
                _boxes.Post(new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),account.Account,player.Id,player.Revision,
                    box.Kind,box.Template,box.Count,box.RewardsJson));
        }
        catch(Exception error){_warn("event",error);}
    }

    public ValueTask DisposeAsync()=>new(Task.WhenAll(_combat.Stop(),_boxes.Stop()));

    private sealed class Writer
    {
        private readonly Channel<Entry> _events=Channel.CreateBounded<Entry>(new BoundedChannelOptions(8192){SingleReader=true});
        private readonly Action<string,Exception> _warn;
        private readonly string _name;
        private readonly Task _worker;
        public Writer(string file,Action<string,Exception> warn)
        {
            _warn=warn;
            _name=Path.GetFileName(file);
            _worker=Pump(SqliteWindowsLoader.DatabasePath(Path.GetFullPath(file)));
        }
        public void Post(Entry row)
        {
            if(!_events.Writer.TryWrite(row))_warn(_name,new IOException("Gameplay event queue full"));
        }
        public Task Stop(){_events.Writer.TryComplete();return _worker;}

        private async Task Pump(string file)
        {
            var queue=_events.Reader;
            var rows=new List<Entry>(256);
            while(await queue.WaitToReadAsync())
            {
                await Task.Delay(LocalDungeonSaveWindow.DelayMilliseconds);
                do
                {
                    rows.Clear();
                    while(rows.Count<256&&queue.TryRead(out var row))rows.Add(row);
                    try{Write(file,rows);}
                    catch(Exception error){_warn(_name,error);}
                }while(queue.TryPeek(out _));
            }
        }
        private static void Write(string file,List<Entry> entries)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=file,Pooling=false,DefaultTimeout=2}.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS events(
                    id INTEGER PRIMARY KEY,at INTEGER NOT NULL,account TEXT NOT NULL,character_id INTEGER NOT NULL,
                    revision INTEGER NOT NULL,kind TEXT NOT NULL,template INTEGER NOT NULL,count INTEGER NOT NULL,detail TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS events_character ON events(character_id,revision);
                """;
            cmd.ExecuteNonQuery();
            using var tx=db.BeginTransaction();
            cmd.Transaction=tx;
            cmd.CommandText="INSERT INTO events(at,account,character_id,revision,kind,template,count,detail) VALUES($at,$account,$id,$revision,$kind,$template,$count,$detail)";
            var time=cmd.Parameters.Add("$at",SqliteType.Integer);
            var account=cmd.Parameters.Add("$account",SqliteType.Text);
            var id=cmd.Parameters.Add("$id",SqliteType.Integer);
            var revision=cmd.Parameters.Add("$revision",SqliteType.Integer);
            var kind=cmd.Parameters.Add("$kind",SqliteType.Text);
            var template=cmd.Parameters.Add("$template",SqliteType.Integer);
            var count=cmd.Parameters.Add("$count",SqliteType.Integer);
            var detail=cmd.Parameters.Add("$detail",SqliteType.Text);
            foreach(var row in entries)
            {
                time.Value=row.At;account.Value=row.Account;id.Value=row.Character;revision.Value=row.Revision;
                kind.Value=row.Kind;template.Value=(long)row.Template;count.Value=row.Count;detail.Value=row.Detail;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
