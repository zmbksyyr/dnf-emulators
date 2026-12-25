using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalCollectBoxStore
{
    private const string CollectBoxDomain="s9a1_collect_box_v1";
    private sealed record CharacterBox(byte Selected,ImmutableArray<LocalItemAsset> Items);
    private static string? PersonalBoxDoc(Db sql,long character)
        =>sql.Value("SELECT payload FROM native_character_doc WHERE character_id=@p0 AND domain=@p1",character,CollectBoxDomain) as string;

    public async Task<(LocalCollectBoxLoad Saved,LocalAssetsSnapshot? Assets)?> ReadCollectBoxAsync(
        LocalAccountSnapshot account,bool assets,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            string? own=PersonalBoxDoc(sql,CompassOwner(sql,current));
            string? shared=AdventureDoc(sql,AdventureUid(sql,current.Account),CollectBoxDomain);
            var personal=own is null?new CharacterBox(LocalCollectBoxRules.Last,[]):JsonSerializer.Deserialize<CharacterBox>(own)
                ??throw new InvalidDataException("Invalid character collection");
            var book=new LocalCollectBoxBook(personal.Selected,personal.Items,
                shared is null?[]:JsonSerializer.Deserialize<ImmutableArray<LocalItemAsset>>(shared));
            var before=assets?await ReadAssets(db,tx,current,token):null;
            if(before is not null)LocalAssetsRules.Validate(before,current);
            tx.CommitWrite();
            return (new(book,own,shared),before);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("CollectBox",ex);}
        catch(JsonException ex){throw new InvalidDataException("收集箱存档无法读取，已保留原物品。",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareCollectBoxAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCollectBoxPlan plan,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,account.Selected!,plan.Next,null,token,collectBox:plan);

    private static void SaveCollectBox(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,LocalCollectBoxPlan plan)
    {
        var sql=new Db(db,tx);
        long character=CompassOwner(sql,account),uid=AdventureUid(sql,account.Account);
        if(PersonalBoxDoc(sql,character)!=plan.Before.PersonalVersion||AdventureDoc(sql,uid,CollectBoxDomain)!=plan.Before.SharedVersion)
            throw new InvalidDataException("收集箱已变化，请刷新后重试。");
        if(plan.After.Selected!=plan.Before.Book.Selected||plan.After.Personal!=plan.Before.Book.Personal)
        {
            string value=JsonSerializer.Serialize(new CharacterBox(plan.After.Selected,plan.After.Personal));
            sql.Execute("""
                INSERT INTO native_character_doc(character_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
                ON CONFLICT(character_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,character,CollectBoxDomain,value,DateTimeOffset.UtcNow.ToString("O"));
            if(PersonalBoxDoc(sql,character)!=value)throw new InvalidDataException("收集箱未保存。");
        }
        if(plan.After.Shared!=plan.Before.Book.Shared)
            WriteAdventureDoc(sql,uid,CollectBoxDomain,JsonSerializer.Serialize(plan.After.Shared));
    }
}
