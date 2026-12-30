using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalDailyAttendanceStore
{
    private const string DailyAttendanceDomain="daily_attendance";

    private static LocalDailyAttendanceState DailyAttendanceState(long uid,string raw,DateTimeOffset now)
    {
        var doc=ActivityDocument(raw);
        return Parse(()=>
        {
            if(!DateOnly.TryParseExact(doc["StartDay"]?.GetValue<string>(),"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var start)||LocalDailyAttendanceRules.StartTime(start) is <0 or >uint.MaxValue)
                throw new InvalidDataException("Invalid daily attendance period");
            int day=LocalDailyAttendanceRules.Date(now).DayNumber-start.DayNumber;
            long claimed=Number(doc,"ClaimedDaysMask"),bonus=Number(doc,"S9BonusMask");
            if(claimed is <0 or >=1<<28||bonus is <0 or >=1<<28)
                throw new InvalidDataException("Invalid daily attendance mask");
            if(doc["S9BonusMask"] is null&&doc["ComeAgainClaimed"]?.GetValue<bool>()==true)
            {
                int last=LocalDailyAttendanceRules.Date(DateTimeOffset.FromUnixTimeSeconds(Number(doc,"ObservedAt",now.ToUnixTimeSeconds()))).DayNumber-start.DayNumber;
                if(last is >=0 and <28)bonus=1L<<last;
            }
            return new LocalDailyAttendanceState(start,day,(uint)claimed,(uint)bonus,Version(uid,raw));
        },DailyAttendanceDomain);
    }

    public async Task<LocalDailyAttendanceState?> ReadDailyAttendanceAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(_playersRoot==null)return null;
        var saved=await ReadActivityAsync(account,(sql,uid,_)=>AdventureDoc(sql,uid,DailyAttendanceDomain) is {} raw
            ?DailyAttendanceState(uid,raw,OnlineClock.GetUtcNow()):null,token);
        if(saved is not null)return saved;
        // 首次投影固定账号的活动起点。已有 GM 重置或并发写入的记录优先。
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,account.Account);
            var now=OnlineClock.GetUtcNow();
            string? raw=AdventureDoc(sql,uid,DailyAttendanceDomain);
            if(raw is null)
            {
                var doc=new JsonObject
                {
                    ["Edition"]=2,["StartDay"]=LocalDailyAttendanceRules.Date(now).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    ["ClaimedDaysMask"]=0,["ComeAgainClaimed"]=false,["ObservedAt"]=now.ToUnixTimeSeconds()
                };
                WriteActivityDocument(sql,uid,DailyAttendanceDomain,doc);
                raw=doc.ToJsonString();
            }
            var state=DailyAttendanceState(uid,raw,now);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return state;
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("DailyAttendance",error);}
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareDailyAttendanceAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter character,LocalAssetsSnapshot after,LocalDailyAttendanceState state,bool bonus,CancellationToken token)
        =>PrepareGameplayChangeCore(account,assets,character,after,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,account.Account);
            var now=OnlineClock.GetUtcNow();
            string? raw=AdventureDoc(sql,uid,DailyAttendanceDomain);
            if(raw is null||DailyAttendanceState(uid,raw,now)!=state)throw new LocalEntryLeaseException();
            var next=state.Claim(bonus);
            var doc=ActivityDocument(raw);
            doc["ClaimedDaysMask"]=next.Claimed;
            doc["S9BonusMask"]=next.BonusClaimed;
            doc["ComeAgainClaimed"]=(next.BonusClaimed&next.Bit)!=0;
            doc["ObservedAt"]=now.ToUnixTimeSeconds();
            WriteActivityDocument(sql,uid,DailyAttendanceDomain,doc);
        });
}
