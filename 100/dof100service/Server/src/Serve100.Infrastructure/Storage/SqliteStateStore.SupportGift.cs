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
            int Int(string name,int max)=>Math.Clamp(extra?[name]?.GetValue<int>()??0,0,max);
            var attendance=new LocalReturnAttendance(Int("EventAttendanceDays",LocalReturnAttendance.MaxDays),Int("EventAttendanceClaimedMask",(1<<LocalReturnAttendance.MaxDays)-1),
                Int("EventAttendanceDayKey",99991231),Int("EventDungeonPlayClears",int.MaxValue),Int("EventDungeonPlayClaimedCount",LocalReturnAttendance.MaxDays),
                Int("EventDailyCoinsDayKey",99991231)==LocalReturnAttendance.DayKeyOf(now)?Int("EventDailyCoinsEarned",int.MaxValue):0,
                extra?["EventWelcomeClaimed"]?.GetValue<bool>()??false);
            return (new(Version(uid,raw),extra?["CoreWelcomeClaimed"]?.GetValue<bool>()??false,start,end,
                extra?["TutorialCompleted"]?.GetValue<bool>()??false,doc["UserType"]?.GetValue<int>()??1,attendance,
                doc["StartedAtUtc"]!=null&&doc["ExpiresAtUtc"]!=null&&doc["UserType"]!=null),doc);
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Invalid return_system payload",ex);}
    }

    public async Task<LocalSupportState?> ReadSupportAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
    {
        if(_playersRoot==null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            var profile=SupportDocument(sql,AdventureUid(sql,current.Account),now).State;
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return profile;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SupportQuery",ex);}
    }

    // 新游戏日首次投影计入一天签到（成品服同名字段），与领取用同一份文档版本比对，并发时以库里为准重读。
    public async Task<LocalSupportState?> TouchAttendanceAsync(LocalAccountSnapshot account,LocalSupportState original,DateTimeOffset now,CancellationToken token)
    {
        if(_playersRoot==null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            var (state,doc)=SupportDocument(sql,uid,now);
            int today=LocalReturnAttendance.DayKeyOf(now);
            // 游戏日只能前进。回拨时钟或过期的回归资格不能增加签到天数。
            if(state!=original||state.Attendance is not {} progress||progress.DayKey>=today
                ||progress.Days>=LocalReturnAttendance.MaxDays||!state.ReturnEvent(now.ToUnixTimeSeconds()))
                return state;
            doc["Extra"]??=new JsonObject();
            doc["Extra"]!["EventAttendanceDays"]=progress.Days+1;
            doc["Extra"]!["EventAttendanceDayKey"]=today;
            sql.Execute("""
                INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                VALUES(@p0,'return_system',@p1,@p2)
                ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                """,uid,doc.ToJsonString(),now.UtcDateTime.ToString("O"));
            var next=SupportDocument(sql,uid,now).State;
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return next;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SupportAttendance",ex);}
    }

    public async Task<LocalSupportState?> CompleteSupportTutorialAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
    {
        if(_playersRoot==null)return null;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            var (state,doc)=SupportDocument(sql,uid,now);
            if(!state.Tutorial)
            {
                FillSupportPeriod(doc,state);
                doc["Extra"]!["TutorialCompleted"]=true;
                sql.Execute("""
                    INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
                    VALUES(@p0,'return_system',@p1,@p2)
                    ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
                    """,uid,doc.ToJsonString(),now.UtcDateTime.ToString("O"));
                state=SupportDocument(sql,uid,now).State;
            }
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return state;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("SupportTutorial",ex);}
    }

    private static void FillSupportPeriod(JsonObject doc,LocalSupportState state)
    {
        doc["PeriodIndex"]??=1;
        doc["UserType"]??=state.UserType;
        doc["StartedAtUtc"]??=state.Started;
        doc["ExpiresAtUtc"]??=state.Expires;
        doc["Extra"]??=new JsonObject();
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
        if(state!=plan.Original||(plan.EventWelcome
            ?!state.ReturnEvent(plan.At.ToUnixTimeSeconds())||state.Attendance is not {WelcomeClaimed:false}
            :plan.DungeonTier!=0
            ?!state.ReturnEvent(plan.At.ToUnixTimeSeconds())||state.Attendance?.NextDungeonTier!=plan.DungeonTier
            :plan.AttendanceDay==0
            ?!state.Eligible(plan.At.ToUnixTimeSeconds())
            :!state.ReturnEvent(plan.At.ToUnixTimeSeconds())||state.Attendance?.NextClaim!=plan.AttendanceDay))
            throw new InvalidDataException("Support gift eligibility changed");
        FillSupportPeriod(doc,state);
        if(plan.EventWelcome)doc["Extra"]!["EventWelcomeClaimed"]=true;
        else if(plan.DungeonTier!=0)doc["Extra"]!["EventDungeonPlayClaimedCount"]=plan.DungeonTier;
        else if(plan.AttendanceDay==0)doc["Extra"]!["CoreWelcomeClaimed"]=true;
        else doc["Extra"]!["EventAttendanceClaimedMask"]=state.Attendance!.ClaimedMask|1<<(plan.AttendanceDay-1);
        var updated=doc.ToJsonString();
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,'return_system',@p1,@p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,updated,plan.At.UtcDateTime.ToString("O"));
        if(AdventureDoc(sql,uid,"return_system")!=updated)throw new InvalidDataException("Support receipt was not retained");
    }
}
