using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalSupportStore
{
    private static (LocalSupportState State,JsonObject Doc) SupportDocument(Db db,long uid,DateTimeOffset now)
    {
        string? raw=AdventureDoc(db,uid,"return_system");
        try
        {
            var doc=raw is null?new JsonObject():JsonNode.Parse(raw)?.AsObject()??throw new InvalidDataException("Invalid support document");
            var extra=doc["Extra"]?.AsObject();
            long start=doc["StartedAtUtc"]?.GetValue<long>()??now.ToUnixTimeSeconds();
            long end=doc["ExpiresAtUtc"]?.GetValue<long>()??checked(start+2419200);
            if(start<0||end<start||end>uint.MaxValue)throw new InvalidDataException("Invalid support period");
            return (new(Version(uid,raw),extra?["CoreWelcomeClaimed"]?.GetValue<bool>()??false,start,end,
                extra?["TutorialCompleted"]?.GetValue<bool>()??false,doc["UserType"]?.GetValue<int>()??1),doc);
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Invalid return_system payload",ex);}
    }

    public async Task<LocalSupportState?> ReadSupportAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
    {
        if(_playersRoot==null)return null;
        try
        {
            using var db=await OpenAssetsDatabase(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var profile=SupportDocument(sql,AdventureUid(sql,current.Account),now).State;
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return profile;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SupportQuery",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareSupportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSupportPlan plan,CancellationToken token)
    {
        if(_playersRoot is null||LocalItemRules.SameAssets(before,plan.Assets))
            throw new InvalidDataException("Missing support reward inventory");
        return PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,support:plan);
    }

    private static void SaveSupportGift(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalSupportPlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        var (state,doc)=SupportDocument(sql,uid,plan.At);
        if(state!=plan.Original||!state.Eligible(plan.At.ToUnixTimeSeconds()))
            throw new InvalidDataException("Support gift eligibility changed");
        doc["PeriodIndex"]??=1;
        doc["UserType"]??=state.UserType;
        doc["StartedAtUtc"]??=state.Started;
        doc["ExpiresAtUtc"]??=state.Expires;
        doc["Extra"]??=new JsonObject();
        doc["Extra"]!["CoreWelcomeClaimed"]=true;
        var updated=doc.ToJsonString();
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,'return_system',@p1,@p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,updated,plan.At.UtcDateTime.ToString("O"));
        if(AdventureDoc(sql,uid,"return_system")!=updated)throw new InvalidDataException("Support receipt was not retained");
    }
}
