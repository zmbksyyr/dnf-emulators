using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

// Event 387 keeps its account state in native_account_doc[period_connection], the
// same document the GM activity reset and editors use. Unknown/preserved keys
// survive a gameplay write; only the fields owned here are patched.
public sealed partial class SqliteStateStore:ILocalPeriodConnectionStore
{
    private static LocalPeriodConnectionState ParsePeriodConnection(long uid,string? raw)
    {
        string version=Version(uid,raw);
        if(string.IsNullOrWhiteSpace(raw))return LocalPeriodConnectionState.Default with {Version=version};
        try
        {
            if(JsonNode.Parse(raw) is not JsonObject doc)throw new InvalidDataException("Invalid period_connection document");
            long Number(string name,long fallback)
            {
                var node=doc[name];
                return node is null?fallback:node.GetValue<long>();
            }
            long edition=Number("Edition",2),current=Number("CurrentPeriod",1),online=Number("OnlineSeconds",0),
                reached=Number("ReachedMask",0),claimed=Number("ClaimedMask",0),signed=Number("SignedCount",0),
                observed=Number("ObservedAt",0),lastSigned=Number("S9SignedWeek",0),storedWeek=Number("S9WeekStart",0);
            if(edition<0||edition>uint.MaxValue||current<0||current>uint.MaxValue||online<0||online>uint.MaxValue
                ||reached<0||reached>uint.MaxValue||claimed<0||claimed>uint.MaxValue
                ||signed<0||signed>LocalPeriodConnectionRules.MaximumSigned||observed<0||lastSigned<0||storedWeek<0)
                throw new InvalidDataException("period_connection fields are out of range");
            return new((uint)edition,(uint)current,online,(uint)reached,(uint)claimed,(uint)signed,observed,version){LastSignedWeek=lastSigned,WeekStart=storedWeek};
        }
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {throw new InvalidDataException("Invalid period_connection payload",ex);}
    }

    public async Task<LocalPeriodConnectionState> ReadPeriodConnectionAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(_playersRoot==null)return LocalPeriodConnectionState.Default;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,tx,token);
            // C8 列表后、C4 选角前也会收到 EV387 查询。仅核对同一账号、会话、阶段，
            // 此时没有角色资产，IncludeOnlineTime 不累计选角界面停留时长。
            if(account is {Phase:LocalEntryPhase.CharacterList,Selected:null})Fence(current,account);
            else FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,current.Account);
            string? raw=AdventureDoc(sql,uid,"period_connection");
            var state=IncludeOnlineTime(current,ParsePeriodConnection(uid,raw),raw);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return state;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("PeriodConnectionQuery",ex);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PreparePeriodConnectionAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalPeriodConnectionPlan plan,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Period connection requires a players database");
        plan.Validate();
        return PrepareGameplayChangeCore(account,before,account.Selected!,plan.Assets,null,token,periodConnection:plan);
    }

    // 本版活动提示规定北京时间周四 06:00 重置每周进度。旧存档首次访问保留原秒数。
    private static long PeriodWeekStart(DateTimeOffset now)
    {
        var day=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        var thursday=day.Date.AddDays(-((int)day.DayOfWeek+3)%7);
        return new DateTimeOffset(thursday.AddHours(6),day.Offset).ToUnixTimeSeconds();
    }

    // One anchor per selected account. Reading status does not dirty a page.
    // A new lease always starts a new clock, so offline time is never counted.
    private LocalPeriodConnectionState IncludeOnlineTime(LocalAccountSnapshot account,LocalPeriodConnectionState state,string? raw)
    {
        var now=OnlineClock.GetUtcNow();
        long week=PeriodWeekStart(now);
        var doc=raw is null?null:JsonNode.Parse(raw);
        long stored=state.WeekStart==0?week:state.WeekStart;
        bool crossed=stored<week;
        state=state with {WeekStart=Math.Max(stored,week),OnlineSeconds=crossed?0:state.OnlineSeconds,
            ReachedMask=crossed?SignedPeriods(state):state.ReachedMask};
        if(account.Selected is null||doc?["S9Online"] is not JsonObject anchor
            ||anchor["Owner"]?.GetValue<string>()!=account.OwnerGuid.ToString("N")
            ||anchor["Epoch"]?.GetValue<long>()!=account.Epoch||anchor["From"]?.GetValue<long>() is not long from)
            return LocalPeriodConnectionRules.Reached(state);
        long seconds=Math.Max(0,(OnlineClock.GetTimestamp()-from)/OnlineClock.TimestampFrequency);
        long through=from+seconds*OnlineClock.TimestampFrequency;
        if(crossed)seconds=Math.Min(seconds,now.ToUnixTimeSeconds()-week);
        return LocalPeriodConnectionRules.Reached(state with {OnlineSeconds=Math.Min(uint.MaxValue,state.OnlineSeconds+seconds),OnlineThrough=through});
    }

    // 周末达标但未签到时，下一周不能沿用该位。之前已签到的历史位保留。
    private static uint SignedPeriods(LocalPeriodConnectionState state)=>state.ReachedMask&((1u<<(int)state.SignedCount)-1);

    private void ChangeOnlineSession(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,bool start)
    {
        if(db is not NativeStorageSql.PlayersConnection||account.Selected is null)return;
        ChangeActivitySession(db,tx,account,start);
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,account.Account);
        ChangeConquestSession(sql,uid,account,start,OnlineClock.GetUtcNow().ToUnixTimeSeconds());
        string? raw=AdventureDoc(sql,uid,"period_connection");
        var doc=raw is null?new JsonObject():JsonNode.Parse(raw) as JsonObject
            ??throw new InvalidDataException("Invalid period_connection document");
        if(start)
        {
            long week=PeriodWeekStart(OnlineClock.GetUtcNow());
            long stored=doc["S9WeekStart"]?.GetValue<long>()??week;
            if(stored<week)
            {
                doc["OnlineSeconds"]=0;
                doc["ReachedMask"]=SignedPeriods(ParsePeriodConnection(uid,raw));
            }
            doc["S9WeekStart"]=Math.Max(week,stored);
            doc["S9Online"]=new JsonObject {["Owner"]=account.OwnerGuid.ToString("N"),["Epoch"]=account.Epoch,
                ["From"]=OnlineClock.GetTimestamp()};
        }
        else
        {
            var state=IncludeOnlineTime(account,ParsePeriodConnection(uid,raw),raw);
            if(state.OnlineThrough is null)return;
            doc["S9WeekStart"]=state.WeekStart;
            doc["ReachedMask"]=state.ReachedMask;
            doc["OnlineSeconds"]=state.OnlineSeconds;
            doc.Remove("S9Online");
        }
        WritePeriodDocument(sql,uid,doc);
    }

    private void SavePeriodConnection(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalPeriodConnectionPlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        string? raw=AdventureDoc(sql,uid,"period_connection");
        var before=ParsePeriodConnection(uid,raw);
        if(before.Version!=plan.Before.Version||plan.Before.WeekStart!=PeriodWeekStart(OnlineClock.GetUtcNow()))throw new LocalEntryLeaseException();
        plan.Validate();
        var doc=raw is null?new JsonObject():JsonNode.Parse(raw) as JsonObject
            ??throw new InvalidDataException("Invalid period_connection document");
        doc["S9WeekStart"]=plan.After.WeekStart;
        doc["S9SignedWeek"]=plan.After.LastSignedWeek;
        doc["Edition"]=plan.After.Edition;
        doc["CurrentPeriod"]=plan.After.CurrentPeriod;
        doc["OnlineSeconds"]=plan.After.OnlineSeconds;
        doc["ReachedMask"]=plan.After.ReachedMask;
        doc["ClaimedMask"]=plan.After.ClaimedMask;
        doc["SignedCount"]=plan.After.SignedCount;
        doc["ObservedAt"]=plan.After.ObservedAt;
        if(plan.Before.OnlineThrough is {} through&&doc["S9Online"] is JsonObject anchor)
            anchor["From"]=through;
        WritePeriodDocument(sql,uid,doc);
    }

    private static void WritePeriodDocument(Db sql,long uid,JsonObject doc)
    {
        string updated=doc.ToJsonString();
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,'period_connection',@p1,@p2)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,updated,DateTimeOffset.UtcNow.ToString("O"));
        if(AdventureDoc(sql,uid,"period_connection")!=updated)throw new InvalidDataException("Period connection write was not retained");
    }
}
