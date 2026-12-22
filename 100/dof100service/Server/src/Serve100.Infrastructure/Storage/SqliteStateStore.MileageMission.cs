using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

/// <summary>商城积分的累计与当日获得（只用于 N413/N524 展示，余额仍以钱包 mileage 列为准）。</summary>
public readonly record struct LocalMileageMission(long ByCashshop,long Daily,int Day)
{
    public long DailyOn(int day)=>Day==day?Daily:0;
}

public sealed partial class SqliteStateStore
{
    private const string MileageMissionDomain="mileage_mission";

    // 与成品服同一个账号文档 mileage_mission：MileageByCashshop、DailyMileage、DailyMileageDay，其他字段原样保留。
    public async Task<LocalMileageMission?> ReadMileageMissionAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return null;
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,account.Account);
            return Mission(AdventureDoc(sql,uid,MileageMissionDomain));
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MileageMissionRead",ex);}
        catch(System.Text.Json.JsonException ex){throw new InvalidDataException("Malformed mileage mission",ex);}
    }

    /// <summary>点券消费返积分后累加累计与当日获得；换日时当日获得从本次开始重新算。</summary>
    public async Task<LocalMileageMission?> AddMileageEarnedAsync(LocalAccountSnapshot account,long earned,int day,CancellationToken token)
    {
        if(earned<=0)return await ReadMileageMissionAsync(account,token);
        try
        {
            using var db=await OpenAssetsDatabase(token);
            if(db is not NativeStorageSql.PlayersConnection)return null;
            using var tx=await db.BeginWriteAsync(token);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,account.Account);
            var doc=JsonNode.Parse(AdventureDoc(sql,uid,MileageMissionDomain)??"{}") as JsonObject
                ??throw new InvalidDataException("Invalid mileage mission");
            var before=Mission(doc.ToJsonString());
            var next=new LocalMileageMission(checked(before.ByCashshop+earned),checked(before.DailyOn(day)+earned),day);
            doc["MileageByCashshop"]=next.ByCashshop;doc["DailyMileage"]=next.Daily;doc["DailyMileageDay"]=next.Day;
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                VALUES(@p0,'mileage_mission',@p1,@p2)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,doc.ToJsonString(),DateTimeOffset.UtcNow.ToString("O"));
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return next;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MileageMissionWrite",ex);}
        catch(System.Text.Json.JsonException ex){throw new InvalidDataException("Malformed mileage mission",ex);}
    }

    private static LocalMileageMission Mission(string? payload)
    {
        if(payload is null||JsonNode.Parse(payload) is not JsonObject doc)return default;
        static long Long(JsonNode? node)=>node is JsonValue v&&v.TryGetValue(out long n)&&n>=0?n:0;
        return new(Long(doc["MileageByCashshop"]),Long(doc["DailyMileage"]),(int)Math.Clamp(Long(doc["DailyMileageDay"]),0,99991231));
    }
}
