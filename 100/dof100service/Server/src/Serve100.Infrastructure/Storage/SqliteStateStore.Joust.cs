using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalJoustStore
{
    // One draw per players database. Actor ids can be reused after deletion.
    private static string JoustPlayer(long uid,LocalCharacter actor)=>$"{uid}:{actor.Id}:{actor.Created}";

    public Task<LocalJoustState> ReadJoustAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(db,uid,current)=>
        {
            var player=JoustPlayer(uid,current.Selected!);
            if(db.Value("SELECT name FROM sqlite_master WHERE type='table' AND name='s9a1_joust'")==null)
                return new LocalJoustState{Player=player};
            string? raw=db.Value("SELECT payload FROM s9a1_joust WHERE id=1") as string;
            if(raw==null)return new LocalJoustState{Player=player};
            try
            {
                var state=JsonSerializer.Deserialize<LocalJoustState>(raw)??throw new InvalidDataException("Invalid race");
                if(state.Race is not {Roster.Length:8,Condition.Length:8,Results.Length:28} race
                    ||race.Roster.Distinct().Count()!=8||race.Roster.Any(k=>k>=12)||race.Results.Any(k=>k>=12)
                    ||state.Wins.Length!=12||state.Losses.Length!=12||state.History.Length>500
                    ||state.Votes.Values.Any(v=>v.Length!=12||v.Any(n=>n<0||n>1000)||v.Sum()>1000))
                    throw new InvalidDataException("Invalid joust standings");
                return state with {Player=player,Version=(long)db.Value("SELECT revision FROM s9a1_joust WHERE id=1")!};
            }
            catch(JsonException ex){throw new InvalidDataException("Invalid joust state",ex);}
        },token);

    private void SaveJoust(Db db,LocalAccountSnapshot account,LocalJoustState state,bool wager)
    {
        if(JoustPlayer(AdventureUid(db,account.Account),account.Selected!)!=state.Player)throw new LocalEntryLeaseException();
        long now=OnlineClock.GetUtcNow().ToUnixTimeSeconds();
        if(wager&&(!LocalFestivalCalendar.Active(2365,now)||state.Race?.Phase(now)!=1
            ||state.Season!=(LocalFestivalCalendar.Get(2365).StartUnix??1)))throw new LocalEntryLeaseException();
        db.Execute("CREATE TABLE IF NOT EXISTS s9a1_joust(id INTEGER PRIMARY KEY CHECK(id=1),payload TEXT NOT NULL,revision INTEGER NOT NULL)");
        long revision=db.Value("SELECT revision FROM s9a1_joust WHERE id=1") as long? ??0;
        if(revision!=state.Version)throw new LocalEntryLeaseException();
        db.Execute("""
            INSERT INTO s9a1_joust(id,payload,revision) VALUES(1,@p0,@p1)
            ON CONFLICT(id) DO UPDATE SET payload=excluded.payload,revision=excluded.revision
            """,JsonSerializer.Serialize(state),checked(revision+1));
        if(db.Value("SELECT revision FROM s9a1_joust WHERE id=1") as long? !=revision+1)
            throw new InvalidDataException("Joust update not retained");
    }

    public async Task SaveJoustAsync(LocalAccountSnapshot account,LocalJoustState state,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            SaveJoust(new Db(db,tx),current,state,false);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("JoustCommit",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareJoustAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,LocalJoustState state,bool wager,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,actor,after,null,token,onWrite:db=>SaveJoust(db,account,state,wager));
}
