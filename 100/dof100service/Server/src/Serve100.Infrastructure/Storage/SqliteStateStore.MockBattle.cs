using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalMockBattleStore
{
    private const string MockDomain="monster_mock_battle";

    public async Task ReloadFestivalCalendarAsync(CancellationToken token)
    {
        if(_playersRoot==null)return;
        using var db=await OpenLocal(token,readOnly:true);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT document FROM native_event_center_config WHERE id=1";
        LocalFestivalCalendar.Load(await cmd.ExecuteScalarAsync(token) as string);
    }

    public Task<LocalMockBattleData> ReadMockBattleAsync(LocalAccountSnapshot account,bool opponents,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>
        {
            var raw=AdventureDoc(sql,uid,MockDomain);
            var books=opponents?sql.Read("SELECT payload FROM native_account_doc WHERE domain=@p0 AND account_id<>@p1",
                row=>ReadMockBook(row.GetString(0)),MockDomain,uid).ToArray():[];
            return new LocalMockBattleData(raw,ReadMockBook(raw),books);
        },token);

    private static MockBattleBook ReadMockBook(string? raw)=>raw==null?new():
        (JsonSerializer.Deserialize<MockBattleBook>(raw)??throw new InvalidDataException("Empty mock battle account")).Normalized();

    private static void WriteMockBook(Db sql,long uid,MockBattleBook book)=>
        WriteAdventureDoc(sql,uid,MockDomain,JsonSerializer.Serialize(book.Trimmed()));

    private static void SaveMockBattle(Db sql,string account,string? before,MockBattleBook book)
    {
        long uid=AdventureUid(sql,account);
        if(AdventureDoc(sql,uid,MockDomain)!=before)throw new LocalEntryLeaseException();
        WriteMockBook(sql,uid,book);
    }

    public async Task SaveMockBattleAsync(LocalAccountSnapshot account,string? previous,MockBattleBook book,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            SaveMockBattle(new Db(db,tx),current.Account,previous,book);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
        }
        catch(SqliteException e){throw new LocalEntryPersistenceException("MockBattleCommit",e);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareMockBattleAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,string? previous,MockBattleBook book,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,after,null,token,
            onWrite:sql=>SaveMockBattle(sql,account.Account,previous,book));

    private void ApplyMockBattleClear(Db sql,long uid,LocalAccountSnapshot account,int count)
    {
        var now=OnlineClock.GetUtcNow().ToUnixTimeSeconds();
        var book=ReadMockBook(AdventureDoc(sql,uid,MockDomain)).EnsureReady(LocalMockBattleExecutor.Day(now),now,
            account.Selected!.Name,Random.Shared);
        var next=LocalMockBattleRules.IncrementAch(LocalMockBattleRules.IncrementAch(book,4,count,true),5,count,true);
        if(!ReferenceEquals(book,next))WriteMockBook(sql,uid,next with {Revision=checked(next.Revision+1)});
    }
}
