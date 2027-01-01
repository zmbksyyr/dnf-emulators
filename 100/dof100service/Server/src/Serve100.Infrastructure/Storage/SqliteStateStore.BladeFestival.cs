using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalBladeFestivalStore
{
    private const string BladeFestivalDomain="blade_festival_2021";
    private static LocalBladeBook BladeBook(string? raw)
    {
        if(raw==null)return new();
        try{return JsonSerializer.Deserialize<LocalBladeBook>(raw)??throw new InvalidDataException("Missing Blade book");}
        catch(JsonException e){throw new InvalidDataException("Invalid Blade book",e);}
    }

    // C681 允许在角色选择页报名，此时账号已有租约但尚无 Selected。
    public async Task<(string? Previous,LocalBladeBook Book)> ReadBladeBookAsync(LocalAccountSnapshot owner,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Blade event requires a players database");
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            Fence(await ReadLocalSnapshot(db,tx,token),owner);
            var sql=new Db(db,tx);
            var previous=AdventureDoc(sql,AdventureUid(sql,owner.Account),BladeFestivalDomain);
            tx.CommitWrite();
            return (previous,BladeBook(previous));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BladeQuery",ex);}
    }
    private static void SaveBladeBook(Db sql,LocalAccountSnapshot owner,string? previous,LocalBladeBook book)
    {
        var uid=AdventureUid(sql,owner.Account);
        if(AdventureDoc(sql,uid,BladeFestivalDomain)!=previous||!LocalFestivalCalendar.Active(368))
            throw new LocalEntryLeaseException();
        WriteAdventureDoc(sql,uid,BladeFestivalDomain,JsonSerializer.Serialize(book));
    }
    public async Task SaveBladeBookAsync(LocalAccountSnapshot owner,string? previous,LocalBladeBook book,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            Fence(current,owner);
            if(!book.Member(current.Characters.FirstOrDefault(c=>c.Id==book.Character)))throw new LocalEntryLeaseException();
            SaveBladeBook(new Db(db,tx),current,previous,book);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("BladeCommit",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBladeBookAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter next,LocalAssetsSnapshot after,string? previous,LocalBladeBook book,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,next,after,null,token,onWrite:sql=>SaveBladeBook(sql,account,previous,book));

    private static void ApplyBladeFestival(Db sql,long uid,LocalCharacter actor,IEnumerable<LocalActivityFact> facts,bool requireMember=false)
    {
        var book=BladeBook(AdventureDoc(sql,uid,BladeFestivalDomain));
        if(requireMember&&(!book.Member(actor)||!LocalFestivalCalendar.Active(368)))
            throw new InvalidDataException("只有已报名的刃影可在活动期间分解专属装备。");
        if(!book.Member(actor))return;
        var changed=LocalBladeFestivalRules.Apply(book,facts);
        if(changed!=book)WriteAdventureDoc(sql,uid,BladeFestivalDomain,JsonSerializer.Serialize(changed));
    }
}
