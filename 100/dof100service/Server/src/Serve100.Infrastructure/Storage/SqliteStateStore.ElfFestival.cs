using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalElfFestivalStore
{
    private const string ElfDomain="elf_festival";
    public Task<string?> ReadElfFestivalAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>AdventureDoc(sql,uid,ElfDomain),token);
    private static void WriteElfFestival(Db sql,string owner,string? previous,string state)
    {
        long uid=AdventureUid(sql,owner);
        if(AdventureDoc(sql,uid,ElfDomain)!=previous)throw new LocalEntryLeaseException();
        WriteActivityDocument(sql,uid,ElfDomain,ActivityDocument(state));
    }
    public async Task SaveElfFestivalAsync(LocalAccountSnapshot account,string? previous,string state,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var actual=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(actual,account);
            WriteElfFestival(new Db(db,tx),actual.Account,previous,state);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
        }
        catch(SqliteException e){throw new LocalEntryPersistenceException("ElfFestivalCommit",e);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareElfFestivalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,string? previous,string state,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,actor,after,null,token,
            onWrite:sql=>WriteElfFestival(sql,account.Account,previous,state));

    // 沿用通关收据所在的事务和合批窗口。只计本次提交的新收据。
    private void ApplyElfFestival(Db sql,long uid,ImmutableArray<LocalActivityFact> facts)
    {
        if(!facts.Any(f=>f.Type is 5 or 20 or LocalActivityFacts.DungeonClear))return;
        var now=OnlineClock.GetUtcNow();
        var open=LocalElfEvents.At(now.ToUnixTimeSeconds());
        if(!open.Jewels&&!facts.Any(f=>f.Type is 5 or 20))return;
        var previous=AdventureDoc(sql,uid,ElfDomain);
        var next=LocalElfFestival.Cleared(previous,now,facts,open);
        if(next!=null&&next!=previous)WriteActivityDocument(sql,uid,ElfDomain,ActivityDocument(next));
    }
}
