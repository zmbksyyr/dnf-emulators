using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalRentalStore
{
    public async Task<int> ReadPcRoomTierAsync(CancellationToken token)
    {
        if(_playersRoot is null)return 0;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            return new Db(db,tx).Value("SELECT document FROM native_event_center_config WHERE id=1") is string text
                &&System.Text.Json.Nodes.JsonNode.Parse(text)?["PcRoomTier"] is {} tier?(int)tier:0;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("PcRoom",ex);}
    }

    private static string? Document(Db sql,LocalAccountSnapshot account,bool shared,string domain)=>shared
        ?AdventureDoc(sql,AdventureUid(sql,account.Account),domain)
        :sql.Value("SELECT payload FROM native_character_doc WHERE character_id=@p0 AND domain=@p1",CompassOwner(sql,account),domain) as string;

    private static void WriteDocument(Db sql,LocalAccountSnapshot account,LocalDocumentChange change)
    {
        if(Document(sql,account,change.Shared,change.Domain)!=change.Before)throw new InvalidDataException("数据已变化，请重试。");
        if(change.Shared){WriteAdventureDoc(sql,AdventureUid(sql,account.Account),change.Domain,change.After);return;}
        sql.Execute("""
            INSERT INTO native_character_doc(character_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,CompassOwner(sql,account),change.Domain,change.After,DateTimeOffset.UtcNow.ToString("O"));
    }

    public async Task<string?> ReadDocumentAsync(LocalAccountSnapshot account,bool shared,string domain,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx);
            var (uid,current)=await ReadActivityOwner(db,tx,sql,account,token,document:true);
            return shared?AdventureDoc(sql,uid,domain):Document(sql,current,false,domain);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("Document",ex);}
    }

    public async Task SaveDocumentAsync(LocalAccountSnapshot account,LocalDocumentChange change,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            Fence(current,account);
            WriteDocument(new(db,tx),current,change);
            tx.CommitWrite();
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("Document",ex);}
    }

    public async ValueTask<IPreparedLocalAssetsWrite> PrepareDocumentsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next,ImmutableArray<LocalDocumentChange> changes,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,character,next,null,token,onWrite:sql=>
        {
            foreach(var change in changes)WriteDocument(sql,account,change);
        });
    public async ValueTask<IPreparedLocalAssetsWrite> PrepareTagItemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalTagItemPlan plan,CancellationToken token)
        =>await PrepareGameplayChangeCore(account,before,plan.Character,plan.Assets,null,token,tagItem:true,sealedPet:plan.SealedPet,onWrite:sql=>
        {
            foreach(var change in plan.Documents)WriteDocument(sql,account,change);
        });
}
