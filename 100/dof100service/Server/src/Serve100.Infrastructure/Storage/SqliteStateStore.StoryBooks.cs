using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    private const string StoryArchiveDomain="s9a1_story_archive";

    private static ImmutableDictionary<ushort,bool> ReadAccountStoryBooks(SqliteConnection db,SqliteTransaction tx,string account)
    {
        var sql=new Db(db,tx);
        var uid=AdventureUid(sql,account);
        var books=ImmutableDictionary.CreateBuilder<ushort,bool>();
        try
        {
            if(AdventureDoc(sql,uid,StoryArchiveDomain) is {} json)
            {
                var archive=JsonSerializer.Deserialize<Dictionary<ushort,bool>>(json);
                if(archive is null||archive.Keys.Any(q=>LocalStoryBooks.BookFor(q)==0))
                    throw new InvalidDataException("Invalid saved account story archive");
                books.AddRange(archive);
            }
        }
        catch(JsonException ex){throw new InvalidDataException("Malformed account story archive",ex);}
        // Native tables may be absent in older imports. Do not reinterpret a
        // story record from a different build unless its item and chapter match.
        foreach(string table in sql.Read("SELECT name FROM sqlite_schema WHERE type='table' AND name IN ('native_story_book','native_account_quest')",r=>r.GetString(0)))
        {
            if(table=="native_story_book")
            {
                foreach(var row in sql.Read("SELECT quest_id,item_id,completed_utc IS NOT NULL FROM native_story_book WHERE account_id=@p0",
                    r=>(Quest:checked((ushort)r.GetInt32(0)),Item:r.GetInt64(1),Done:r.GetBoolean(2)),uid))
                    if(row.Item>0&&LocalStoryBooks.BookFor(row.Quest)==row.Item)
                        books[row.Quest]=row.Done||books.GetValueOrDefault(row.Quest);
            }
            else
                foreach(var quest in sql.Read("SELECT quest_id FROM native_account_quest WHERE account_id=@p0",
                    r=>checked((ushort)r.GetInt32(0)),uid))
                    if(LocalStoryBooks.BookFor(quest)!=0)books[quest]=true;
        }
        return books.ToImmutable();
    }

    // Run only inside the verified character deletion transaction. Preserve
    // eligibility and completion without fabricating opening time or a receipt.
    private static void ArchiveStoryBooks(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,LocalCharacter deleted)
    {
        if(db is not NativeStorageSql.PlayersConnection)return;
        var state=deleted.Gameplay.Quests;
        var books=account.AccountStoryBooks.ToBuilder();
        bool changed=false;
        foreach(ushort id in deleted.Gameplay.StoryVolumes.Concat(state.Active.Keys)
            .Concat(state.Cleared.Where(p=>p.Value!=0).Select(p=>p.Key)).Distinct())
        {
            if(LocalStoryBooks.BookFor(id)==0)continue;
            bool done=state.Cleared.GetValueOrDefault(id)!=0;
            if(books.TryGetValue(id,out bool previous)&&(previous||!done))continue;
            books[id]=done;
            changed=true;
        }
        if(!changed)return;
        var sql=new Db(db,tx);
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,AdventureUid(sql,account.Account),StoryArchiveDomain,JsonSerializer.Serialize(books.ToImmutable()),DateTimeOffset.UtcNow.ToString("O"));
    }
}
