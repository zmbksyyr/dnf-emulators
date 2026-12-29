using System.Text.Json.Nodes;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

/// <summary>商城积分的累计与当日获得（只用于 N413/N524 展示，余额仍以钱包 mileage 列为准）。</summary>
public readonly record struct LocalMileageMission(long ByCashshop,long Daily,int Day)
{
    public long DailyOn(int day)=>Day==day?Daily:0;
}

public sealed partial class SqliteStateStore:ILocalMileageStageStore
{
    private const string MileageMissionDomain="mileage_mission";

    // chn_mileageshopmission.etc 的十行目标。活动周期与积分消费日限是不同概念。
    private static readonly int[] MileageGoals=[3,2,15,10800,300,6,5000000,500,3,2];
    private ImmutableArray<LocalMileageAchievementRule> _mileageAchievements=[];
    private int[] _mileageLimits=MileageGoals;

    // 本版 chn_mileageshopmission.etc 只含十项任务，成就区默认空。仅装入已核对条件和奖励的行。
    public void BindMileageAchievements(ImmutableArray<LocalMileageAchievementRule> rows)
    {
        if(rows.Length>35||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length||
           rows.Any(r=>r.Id<=0||r.Objective is <1 or >10||r.Rewards.IsDefaultOrEmpty||
               r.Rewards.Where((p,i)=>p.Goal<=0||p.Mileage<=0||i>0&&p.Goal<=r.Rewards[i-1].Goal).Any()))
            throw new InvalidDataException("Invalid mileage achievement definition");
        var limits=MileageGoals.ToArray();
        foreach(var row in rows)limits[row.Objective-1]=Math.Max(limits[row.Objective-1],row.Rewards[^1].Goal);
        _mileageLimits=limits;
        _mileageAchievements=rows;
    }
    private Func<LocalAccountSnapshot,long,int>? _guildContribution;
    public void BindGuildContribution(Func<LocalAccountSnapshot,long,int> contribution)=>_guildContribution=contribution;
    private bool ProjectMileageGuild(LocalAccountSnapshot account,JsonObject doc,int[] values)
    {
        if(_guildContribution==null||values[7]>=_mileageLimits[7])return false;
        long day=LocalBattlePassMissionRules.DailyPeriod(OnlineClock.GetUtcNow());
        long last=Parse(()=>Number(doc,"S9GuildDay"),MileageMissionDomain);
        if(day<last)return false;
        long credited=last==day?Parse(()=>Number(doc,"S9GuildAmount"),MileageMissionDomain):0;
        int earned=_guildContribution(account,day);
        if(credited<0||earned<=credited)return false;
        values[7]=(int)Math.Min(_mileageLimits[7],values[7]+(long)earned-credited);
        doc["S9GuildDay"]=day;doc["S9GuildAmount"]=(long)earned;
        return true;
    }
    private int[] MileageProgress(JsonObject doc)
    {
        if(doc["S9Progress"] is null)return new int[MileageGoals.Length];
        if(doc["S9Progress"] is not JsonArray {Count:10} rows)throw new InvalidDataException("Invalid mileage objective count");
        return Parse(()=>rows.Select((row,i)=>Math.Clamp(row!.GetValue<int>(),0,_mileageLimits[i])).ToArray(),MileageMissionDomain);
    }
    // C1911 直接打开或领取时，静止在城镇的玩家可能尚未产生下一条玩法收据。
    // 同一选角会话只结算整秒。读状态仅修改本次读取的文档，写入时一并推进时间锚点。
    private bool ProjectMileageOnline(LocalAccountSnapshot account,JsonObject doc,int[] values,bool logout=false)
    {
        if(doc["S9Online"] is not JsonObject anchor||
            !Parse(()=>anchor["Owner"]?.GetValue<string>()==account.OwnerGuid.ToString("N")
                &&Number(anchor,"Epoch")==account.Epoch,MileageMissionDomain))return false;
        if(logout)doc.Remove("S9Online");
        if(values[3]>=_mileageLimits[3])return logout;
        long tick=OnlineClock.GetTimestamp(),freq=OnlineClock.TimestampFrequency;
        long from=Parse(()=>Number(anchor,"From",tick),MileageMissionDomain);
        long elapsed=(tick-from)/freq;
        if(elapsed<=0)return logout;
        // 预约开启前的挂机时间不计入在线任务及共用此计数的成就。锚点仍消耗整段时间。
        long end=OnlineClock.GetUtcNow().ToUnixTimeSeconds();
        var setting=LocalFestivalCalendar.Get(2602);
        long credited=setting.Mode=="scheduled"
            ?Math.Max(0,Math.Min(end,setting.EndUnix!.Value)-Math.Max(end-elapsed,setting.StartUnix!.Value))
            :LocalFestivalCalendar.Enabled(setting,end)?elapsed:0;
        values[3]=(int)Math.Min(_mileageLimits[3],values[3]+credited);
        anchor["From"]=from+elapsed*freq;
        return true;
    }
    private void UpdateMileageObjectives(Db db,long uid,LocalAccountSnapshot account,
        System.Collections.Immutable.ImmutableArray<LocalActivityFact> facts,bool? login=null)
    {
        var doc=ActivityDocument(AdventureDoc(db,uid,MileageMissionDomain));
        int[] values=MileageProgress(doc);
        bool active=LocalFestivalCalendar.Active(2602,OnlineClock.GetUtcNow().ToUnixTimeSeconds());
        bool changed=active&&ProjectMileageGuild(account,doc,values);
        void Add(int id,long amount)
        {
            if(amount<=0||values[id-1]>=_mileageLimits[id-1])return;
            values[id-1]=(int)Math.Min(_mileageLimits[id-1],values[id-1]+amount);changed=true;
        }
        if(login==true)
        {
            int day=LocalReturnAttendance.DayKeyOf(OnlineClock.GetUtcNow());
            if(active&&Parse(()=>Number(doc,"S9LoginDay"),MileageMissionDomain)<day)
            {
                Add(1,1);doc["S9LoginDay"]=day;
            }
            doc["S9Online"]=new JsonObject {["Epoch"]=account.Epoch,["Owner"]=account.OwnerGuid.ToString("N"),["From"]=OnlineClock.GetTimestamp()};
            changed=true;
        }
        else changed|=ProjectMileageOnline(account,doc,values,login==false);
        foreach(var fact in facts)
            switch(fact.Type)
            {
                case 20:Add(2,fact.Amount);break;
                case 5:Add(3,fact.Amount);break;
                case LocalActivityFacts.MileageStones:Add(5,fact.Amount);break;
                case 7 when fact.Dungeon is 100000002 or >=100000176 and <=100000181 or 100000007 or 100002669
                    or 400000389 or 100000381 or 100002668 or 100000386 or 100000521 or 100002663 or 100000526
                    or >=100000522 and <=100000525 or >=400001010 and <=400001016:
                    Add(6,fact.Amount);break;
                case LocalActivityFacts.MileageExp:Add(7,fact.Amount);break;
                case LocalActivityFacts.MileageBags:Add(9,fact.Amount);break;
                case LocalActivityFacts.MileageBoxes:Add(10,fact.Amount);break;
            }
        if(!changed)return;
        doc["S9Progress"]=new JsonArray(values.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray());
        WriteActivityDocument(db,uid,MileageMissionDomain,doc);
    }
    private LocalMileageMissionState MileageState(LocalAccountSnapshot account,JsonObject doc)
    {
        var values=MileageProgress(doc);
        if(LocalFestivalCalendar.Active(2602,OnlineClock.GetUtcNow().ToUnixTimeSeconds()))ProjectMileageGuild(account,doc,values);
        ProjectMileageOnline(account,doc,values);
        doc["S9Progress"]=new JsonArray(values.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray());
        return Parse(()=>new LocalMileageMissionState([..values.Select((n,i)=>Math.Min(n,MileageGoals[i]))],
            (int)Number(doc,"S9Claimed"),(int)Number(doc,"S9Stages"))
        {
            Achievements=[.._mileageAchievements.Select(r=>new LocalMileageAchievement(r.Id,
                Math.Min(r.Rewards[^1].Goal,values[r.Objective-1]),(int)Number(doc,"S9AchievementClaim"+r.Id)))]
        },MileageMissionDomain);
    }
    /// <summary>领取一个已完成任务的点数；未完成或已领返回 false。</summary>
    public async Task<bool> ClaimMileageMissionAsync(LocalAccountSnapshot account,int id,CancellationToken token)
    {
        if(_playersRoot is null||id<1||id>MileageGoals.Length)return false;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,account.Account);
            var doc=ActivityDocument(AdventureDoc(sql,uid,MileageMissionDomain));
            var state=MileageState(account,doc);
            if(state.Progress[id-1]<MileageGoals[id-1]||(state.Claimed>>(id-1)&1)!=0)return false;
            doc["S9Claimed"]=state.Claimed|1<<(id-1);
            WriteActivityDocument(sql,uid,MileageMissionDomain,doc);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return true;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MileageMissionClaim",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMileageStageAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,int stage,CancellationToken token)
        =>PrepareGameplayChangeCore(owner,before,owner.Selected!,next,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,owner.Account);
            var doc=ActivityDocument(AdventureDoc(sql,uid,MileageMissionDomain));
            var state=MileageState(owner,doc);
            if(!state.CanClaimStage(stage))throw new InvalidDataException("Mileage stage is not claimable");
            doc["S9Stages"]=state.Stages|1<<stage;
            WriteActivityDocument(sql,uid,MileageMissionDomain,doc);
        });
    public int AchievementReward(LocalMileageMissionState state,int id,int stage)
    {
        var rule=_mileageAchievements.SingleOrDefault(r=>r.Id==id);
        var row=state.Achievements.SingleOrDefault(r=>r.Id==id);
        if(rule==null||row==null||row.Claimed!=stage||(uint)stage>=rule.Rewards.Length||row.Progress<rule.Rewards[stage].Goal)
            throw new InvalidDataException("Mileage achievement unavailable");
        return rule.Rewards[stage].Mileage;
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMileageAchievementAsync(LocalAccountSnapshot owner,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,int id,int stage,CancellationToken token)
        =>PrepareGameplayChangeCore(owner,before,owner.Selected!,next,null,token,onWrite:sql=>
        {
            long uid=AdventureUid(sql,owner.Account);
            var doc=ActivityDocument(AdventureDoc(sql,uid,MileageMissionDomain));
            int reward=AchievementReward(MileageState(owner,doc),id,stage);
            if(next.Mileage-before.Mileage!=reward)throw new InvalidDataException("Mileage achievement amount changed");
            doc["S9AchievementClaim"+id]=stage+1;
            WriteActivityDocument(sql,uid,MileageMissionDomain,doc);
        });
    public async Task<int[]> ReadMileageProgressAsync(LocalAccountSnapshot account,CancellationToken token)
        =>[..(await ReadMileageStateAsync(account,token)).Progress];
    public async Task<LocalMileageMissionState> ReadMileageStateAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        if(_playersRoot is null)return new([..new int[10]],0,0);
        try
        {
            using var db=await OpenLocal(token);
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx);
            var doc=ActivityDocument(AdventureDoc(sql,AdventureUid(sql,account.Account),MileageMissionDomain));
            return MileageState(account,doc);
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("MileageProgressRead",ex);}
    }

    // 与成品服同一个账号文档 mileage_mission：MileageByCashshop、DailyMileage、DailyMileageDay，其他字段原样保留。
    public async Task<LocalMileageMission?> ReadMileageMissionAsync(LocalAccountSnapshot account,CancellationToken token)
    {
        try
        {
            using var db=await OpenLocal(token);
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
            using var db=await OpenLocal(token);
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
