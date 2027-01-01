using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalDuelRecordStore
{
    private const string DuelProfile="pvp_profile";

    // GM 档案以 Matches 和 Wins 保存总场次和胜场。无胜者的局不增加 Matches。
    private static LocalDuelRecord DuelCounts(JsonObject profile)
    {
        long wins=Math.Max(0,(long?)profile["Wins"]??0);
        long matches=Math.Max(wins,(long?)profile["Matches"]??0);
        return new(wins,matches-wins);
    }

    public async Task<LocalDuelRecord?> ReadDuelRecordAsync(ushort actor,CancellationToken token)
    {
        if(_playersRoot is null)return null;
        try
        {
            using var db=await OpenLocal(token,readOnly:true);
            using var tx=db.BeginTransaction(deferred:true);
            var payload=new Db(db,tx).Value("""
                SELECT coalesce(d.payload,'{}') FROM s9a1_roster r
                JOIN character c ON c.id=r.native_id AND c.creation_id=r.creation_id
                LEFT JOIN native_character_doc d ON d.character_id=c.id AND d.domain=@p1
                WHERE r.local_id=@p0
                """,actor,DuelProfile) as string;
            return payload is null?null:DuelCounts(JsonNode.Parse(payload)!.AsObject());
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("DuelRecord",ex);}
    }

    public async Task RecordDuelAsync(IReadOnlyList<LocalDuelResult> results,CancellationToken token)
    {
        if(_playersRoot is null)return;
        if(results.Count is <2 or >4||results.All(r=>r.Won)||results.All(r=>!r.Won)
            ||results.Any(r=>r.Account.Selected is null)||results.Select(r=>r.Account.Selected!.Id).Distinct().Count()!=results.Count)
            throw new InvalidDataException("Invalid free duel result");
        try
        {
            using var db=await OpenLocal(token,writer:true);
            using var tx=await db.BeginWriteAsync(token);
            var sql=new Db(db,tx);
            // 退场的参战者可能已下线。用开局名单核对账号和角色归属，事务内重读档案，保留 GM 字段。
            foreach(var result in results)
            {
                var before=Document(sql,result.Account,false,DuelProfile);
                var profile=before is null?new JsonObject():JsonNode.Parse(before)!.AsObject();
                var record=DuelCounts(profile);
                profile["Present"]=true;
                profile["Source"]??="native_pvp_profile";
                profile["Matches"]=checked(record.Wins+record.Losses+1);
                profile["Wins"]=checked(record.Wins+(result.Won?1:0));
                WriteDocument(sql,result.Account,new(false,DuelProfile,before,profile.ToJsonString()));
            }
            tx.CommitWrite();
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("DuelRecord",ex);}
    }
}
