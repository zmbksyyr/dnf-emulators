using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

// 活动 2585（wise_dnf_life）和 143（spec_event）的账号进度，字段名与成品服存档一致；
// 2615（weekly_mission）没有成品服存档，字段名自定。
// 只改写本文件负责的字段，其余键原样保留。
public sealed partial class SqliteStateStore:ILocalWiseDnfLifeStore,ILocalFissureWatcherStore,ILocalWeeklyMissionStore
{
    private const string WiseDomain="wise_dnf_life",FissureDomain="spec_event",WeeklyDomain="weekly_mission";
    private ILocalActivityCatalog? _activityCatalog;
    public void BindActivityCatalog(ILocalActivityCatalog catalog)=>_activityCatalog=catalog;

    public Task<LocalWiseDnfLifeState> ReadWiseDnfLifeAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,ReadWise,token);
    public Task<LocalFissureWatcherState> ReadFissureWatcherAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>ReadFissure(sql,uid),token);
    public Task<LocalWeeklyMissionState> ReadWeeklyMissionAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>ReadWeekly(sql,uid),token);
    private async Task<T> ReadActivityAsync<T>(LocalAccountSnapshot account,Func<Db,long,LocalAccountSnapshot,T> read,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Activities require a players database");
        try
        {
            using var db=await OpenLocal(token,readOnly:true);
            using var tx=db.BeginTransaction(deferred:true);
            var sql=new Db(db,tx);
            var (uid,current)=await ReadActivityOwner(db,tx,sql,account,token);
            var state=read(sql,uid,current);
            token.ThrowIfCancellationRequested();
            tx.CommitWrite();
            return state;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("ActivityQuery",ex);}
    }
    public async Task<LocalWiseDnfLifeState> SaveWiseDnfLifeAsync(LocalAccountSnapshot account,LocalWiseDnfLifePlan plan,CancellationToken token)
    {
        if(_playersRoot==null)throw new InvalidDataException("Activities require a players database");
        if(plan.RewardTemplate!=0)throw new InvalidDataException("An item reward requires the inventory transaction");
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            BeginPlayersWrite(db,tx);
            var current=await ReadLocalSnapshot(db,tx,token);
            FenceAssets(current,account);
            SaveWise(db,tx,current,plan);
            var sql=new Db(db,tx);
            var saved=ReadWise(sql,AdventureUid(sql,current.Account),current);
            token.ThrowIfCancellationRequested();
            FlushPlayers(db,tx,token);
            tx.CommitWrite();
            return saved;
        }
        catch(SqliteException ex){throw new LocalEntryPersistenceException("ActivityCommit",ex);}
    }
    public ValueTask<IPreparedLocalAssetsWrite> PrepareWiseDnfLifeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,LocalWiseDnfLifePlan plan,CancellationToken token)
        =>_playersRoot==null?throw new InvalidDataException("Activities require a players database")
            :PrepareGameplayChangeCore(account,before,account.Selected!,after,null,token,wise:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareFissureWatcherAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,LocalFissureWatcherPlan plan,CancellationToken token)
        =>_playersRoot==null?throw new InvalidDataException("Activities require a players database")
            :PrepareGameplayChangeCore(account,before,account.Selected!,after,null,token,fissure:plan);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareWeeklyMissionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalWeeklyMissionPlan plan,CancellationToken token)
        =>_playersRoot==null?throw new InvalidDataException("Activities require a players database")
            :PrepareGameplayChangeCore(account,before,character,after,null,token,weekly:plan);

    // 进度跟随玩法改动同一事务写入。文档损坏时只放弃活动进度，不能挡住玩法存档。
    private void ApplyActivityFacts(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,ImmutableArray<LocalActivityFact> facts)
    {
        if(facts.IsEmpty||db is not NativeStorageSql.PlayersConnection)return;
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(_activityCatalog!=null&&LocalFestivalCalendar.Active(2602))IgnoreDamaged(()=>UpdateMileageObjectives(sql,uid,current,facts));
        if(LocalFestivalCalendar.Active(2585))IgnoreDamaged(()=>
        {
            var state=ReadWise(sql,uid,current);
            WriteWise(sql,uid,LocalWiseDnfLifeRules.Apply(state,facts));
        });
        if(LocalFestivalCalendar.Active(143)&&facts.Any(LocalFissureWatcherRules.Counts))
            IgnoreDamaged(()=>WriteFissure(sql,uid,LocalFissureWatcherRules.Apply(ReadFissure(sql,uid),facts)));
        if(LocalFestivalCalendar.Active(2615)&&facts.Any(LocalWeeklyMissionRules.Counts))
            IgnoreDamaged(()=>WriteWeekly(sql,uid,LocalWeeklyMissionRules.Apply(ReadWeekly(sql,uid),facts)));
        // 分解时替换了普通材料，须在发徽记的同一事务确认报名，不能仅忽略进度。
        if(facts.Any(f=>f.Type==LocalActivityFacts.BladeDisassembly))
            ApplyBladeFestival(sql,uid,current.Selected!,facts,requireMember:true);
        else if(current.Selected is {} actor&&LocalBladeStory.IsBlade(actor)&&LocalFestivalCalendar.Active(368)
            &&facts.Any(LocalBladeFestivalRules.Counts))
            IgnoreDamaged(()=>ApplyBladeFestival(sql,uid,actor,facts));
        int recommended=facts.Count(f=>f.Type==5);
        if(recommended>0&&current.Selected!=null&&LocalFestivalCalendar.Active(374))
            IgnoreDamaged(()=>ApplyProperDungeonClear(sql,uid,current,recommended));
        if(recommended>0&&current.Selected!=null&&LocalFestivalCalendar.Active(2532))
            IgnoreDamaged(()=>ApplyMockBattleClear(sql,uid,current,recommended));
        if(recommended>0)IgnoreDamaged(()=>ApplyAirshipClear(sql,uid,recommended));
        if(LocalFestivalCalendar.Active(4182)||LocalFestivalCalendar.Active(4181))
            IgnoreDamaged(()=>ApplyElfFestival(sql,uid,facts));
        if(LocalFestivalCalendar.Active(389)&&facts.Any(f=>f.Type is 4 or 5 or 6 or 8 or 20 or 22
            or LocalActivityFacts.DungeonClear or LocalActivityFacts.DanjinGold or LocalActivityFacts.DanjinEpic))
            IgnoreDamaged(()=>UpdateDanjin(sql,uid,current,facts));
        if(recommended>0&&current.Selected?.Level>=17&&(LocalFestivalCalendar.Active(2208)
            ||LocalFestivalCalendar.Active(2370)||LocalFestivalCalendar.Active(2637)))IgnoreDamaged(()=>
        {
            var (doc,state)=FestivalAttendance(sql,uid,current);
            var next=LocalFestivalAttendanceRules.Recommended(state,recommended,OnlineClock.GetUtcNow());
            if(next!=state)WriteFestivalAttendance(sql,uid,doc,next);
        });
        // Type 5 来自推荐图首次通关的收据。同时结清在线整秒，跨周只带入本周时长。
        if(recommended>0&&LocalFestivalCalendar.Active(387))IgnoreDamaged(()=>
        {
            string? raw=AdventureDoc(sql,uid,"period_connection");
            var period=IncludeOnlineTime(current,ParsePeriodConnection(uid,raw),raw);
            // 和 115 RecordWeekClearAsync 一样，达标后不再为加时重写存档。
            if(period.SignedCount>=LocalPeriodConnectionRules.MaximumSigned||period.LastSignedWeek>=period.WeekStart
                ||period.OnlineSeconds>=LocalPeriodConnectionRules.SignSeconds)return;
            var doc=raw==null?new JsonObject():JsonNode.Parse(raw)!.AsObject();
            doc["S9WeekStart"]=period.WeekStart;
            if(period.OnlineThrough is {} through&&doc["S9Online"] is JsonObject anchor)anchor["From"]=through;
            long updated=Math.Min(LocalPeriodConnectionRules.SignSeconds,period.OnlineSeconds+recommended*LocalPeriodConnectionRules.ProperDungeonSeconds);
            doc["OnlineSeconds"]=updated;
            doc["ReachedMask"]=LocalPeriodConnectionRules.Reached(period with {OnlineSeconds=updated}).ReachedMask;
            WritePeriodDocument(sql,uid,doc);
        });
        if(recommended>0&&LocalFestivalCalendar.Active(2531))IgnoreDamaged(()=>
        {
            var now=OnlineClock.GetUtcNow();
            var (state,doc)=SupportDocument(sql,uid,now);
            if(!state.ReturnEvent(now.ToUnixTimeSeconds())||state.Attendance is not {} a)return;
            FillSupportPeriod(doc,state);
            doc["Extra"]!["EventDungeonPlayClears"]=(int)Math.Min(int.MaxValue,(long)a.DungeonClears+recommended);
            WriteActivityDocument(sql,uid,"return_system",doc);
        });
    }
    private void ChangeActivitySession(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot account,bool start)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,account.Account);
        IgnoreDamaged(()=>ChangePcRoomSession(sql,uid,account,start));
        IgnoreDamaged(()=>ChangeFestivalAttendanceSession(sql,uid,account,start));
        if(LocalFestivalCalendar.Active(389))IgnoreDamaged(()=>UpdateDanjin(sql,uid,account,[],start));
        if(_activityCatalog!=null)IgnoreDamaged(()=>UpdateMileageObjectives(sql,uid,account,[],start));
        IgnoreDamaged(()=>
        {
            var state=ReadWise(sql,uid,account);
            if(!start&&state.OnlineThrough is null)return;
            var doc=ActivityDocument(AdventureDoc(sql,uid,WiseDomain));
            PatchWise(doc,state);
            if(start)doc["S9Online"]=new JsonObject {["Owner"]=account.OwnerGuid.ToString("N"),["Epoch"]=account.Epoch,
                ["From"]=OnlineClock.GetTimestamp()};
            else doc.Remove("S9Online");
            WriteActivityDocument(sql,uid,WiseDomain,doc);
        });
        if(!start)return;
        if(LocalFestivalCalendar.Active(374))IgnoreDamaged(()=>ApplyProperDungeonClear(sql,uid,account,0));
        IgnoreDamaged(()=>WriteFissure(sql,uid,ReadFissure(sql,uid)));
        IgnoreDamaged(()=>WriteWeekly(sql,uid,LocalWeeklyMissionRules.Visit(StoredWeekly(sql,uid),OnlineClock.GetUtcNow())));
    }
    private static void IgnoreDamaged(Action action)
    {
        try{action();}
        catch(InvalidDataException){}
    }

    private LocalWiseDnfLifeState ReadWise(Db sql,long uid,LocalAccountSnapshot account)
    {
        string? raw=AdventureDoc(sql,uid,WiseDomain);
        var doc=ActivityDocument(raw);
        var state=Parse(()=>
        {
            var result=new LocalWiseDnfLifeState
            {
                Level=(byte)Math.Clamp(Number(doc,"Level",1),0,255),Experience=checked((int)Number(doc,"Exp")),
                Gifts=Flags(doc["LevelRewardClaimed"] as JsonArray),WeeklyExperience=checked((int)Number(doc,"WeeklyExpEarned")),
                Day=Number(doc,"DailyDay"),Week=Number(doc,"WeeklyWeek"),LastLoginDay=Number(doc,"LastLoginDay"),
                GuideFlags=checked((int)Number(doc,"GuideFlags")),ActiveBuff=checked((byte)Number(doc,"ActiveBuffType")),
                SelectedSet=checked((int)Number(doc,"SelectedEpicSetCode")),Version=Version(uid,raw),
                Missions=(doc["Missions"] as JsonObject??[]).ToImmutableSortedDictionary(row=>int.Parse(row.Key),row=>new LocalWiseDnfLifeMission(
                    checked((int)Number(row.Value as JsonObject,"Progress")),checked((int)Number(row.Value as JsonObject,"ClaimedState"))))
            };
            if(doc["BuffCounts"]?.GetValue<string>() is {Length:>0} buffs)
                result=result with {BuffCounts=Convert.FromBase64String(buffs).ToImmutableArray()};
            LocalWiseDnfLifeRules.Validate(result);
            return result;
        },WiseDomain);
        long online=0;
        // 每次选角重新起算，离线时间不计入。
        if(doc["S9Online"] is JsonObject anchor&&anchor["Owner"]?.GetValue<string>()==account.OwnerGuid.ToString("N")
            &&anchor["Epoch"]?.GetValue<long>()==account.Epoch&&anchor["From"]?.GetValue<long>() is {} from)
        {
            online=Math.Max(0,(OnlineClock.GetTimestamp()-from)/OnlineClock.TimestampFrequency);
            state=state with {OnlineThrough=from+online*OnlineClock.TimestampFrequency};
        }
        return LocalWiseDnfLifeRules.Visit(state,OnlineClock.GetUtcNow(),online);

        static ulong Flags(JsonArray? values)
        {
            ulong mask=0;
            for(int i=0;i<(values?.Count??0)&&i<64;i++)if(values![i]?.GetValue<bool>()==true)mask|=1UL<<i;
            return mask;
        }
    }
    private static void SaveWise(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalWiseDnfLifePlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(Version(uid,AdventureDoc(sql,uid,WiseDomain))!=plan.Before.Version)throw new LocalEntryLeaseException();
        WriteWise(sql,uid,plan.After);
    }
    private static void WriteWise(Db sql,long uid,LocalWiseDnfLifeState state)
    {
        var doc=ActivityDocument(AdventureDoc(sql,uid,WiseDomain));
        PatchWise(doc,state);
        if(state.OnlineThrough is {} through&&doc["S9Online"] is JsonObject anchor)anchor["From"]=through;
        WriteActivityDocument(sql,uid,WiseDomain,doc);
    }
    private static void PatchWise(JsonObject doc,LocalWiseDnfLifeState state)
    {
        LocalWiseDnfLifeRules.Validate(state);
        doc["Level"]=state.Level;doc["Exp"]=state.Experience;doc["WeeklyExpEarned"]=state.WeeklyExperience;
        doc["LevelRewardClaimed"]=new JsonArray(Enumerable.Range(0,LocalWiseDnfLifeRules.MaximumLevel)
            .Select(i=>(JsonNode?)JsonValue.Create((state.Gifts>>i&1)!=0)).ToArray());
        doc["DailyDay"]=state.Day;doc["WeeklyWeek"]=state.Week;doc["LastLoginDay"]=state.LastLoginDay;
        doc["Missions"]=new JsonObject(state.Missions.Select(row=>KeyValuePair.Create(row.Key.ToString(),(JsonNode?)new JsonObject
            {["Progress"]=row.Value.Progress,["ClaimedState"]=row.Value.Claimed})));
        doc["GuideFlags"]=state.GuideFlags;doc["BuffCounts"]=Convert.ToBase64String(state.BuffCounts.AsSpan());
        doc["ActiveBuffType"]=state.ActiveBuff;doc["SelectedEpicSetCode"]=state.SelectedSet;
    }

    private LocalFissureWatcherState ReadFissure(Db sql,long uid)
    {
        string? raw=AdventureDoc(sql,uid,FissureDomain);
        var doc=ActivityDocument(raw);
        var state=Parse(()=>
        {
            var result=new LocalFissureWatcherState
            {
                Day=Number(doc,"DailyDay"),Week=Number(doc,"WeeklyWeek"),CountedDay=Number(doc,"DailyAccumulatedDay"),
                Progress=(doc["Progress"] as JsonObject??[]).ToImmutableSortedDictionary(row=>int.Parse(row.Key),row=>row.Value!.GetValue<int>()),
                Claimed=(doc["Claimed"] as JsonArray??[]).Select(row=>row!.GetValue<int>()).ToImmutableSortedSet(),Version=Version(uid,raw)
            };
            LocalFissureWatcherRules.Validate(result);
            return result;
        },FissureDomain);
        return LocalFissureWatcherRules.Visit(state,OnlineClock.GetUtcNow());
    }
    private static void SaveFissure(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalFissureWatcherPlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(Version(uid,AdventureDoc(sql,uid,FissureDomain))!=plan.Before.Version)throw new LocalEntryLeaseException();
        WriteFissure(sql,uid,plan.After);
    }
    private static void WriteFissure(Db sql,long uid,LocalFissureWatcherState state)
    {
        LocalFissureWatcherRules.Validate(state);
        var doc=ActivityDocument(AdventureDoc(sql,uid,FissureDomain));
        doc["DailyDay"]=state.Day;doc["WeeklyWeek"]=state.Week;doc["DailyAccumulatedDay"]=state.CountedDay;
        doc["Progress"]=new JsonObject(state.Progress.Select(row=>KeyValuePair.Create(row.Key.ToString(),(JsonNode?)row.Value)));
        doc["Claimed"]=new JsonArray(state.Claimed.Select(id=>(JsonNode?)JsonValue.Create(id)).ToArray());
        WriteActivityDocument(sql,uid,FissureDomain,doc);
    }

    private LocalWeeklyMissionState ReadWeekly(Db sql,long uid)
        =>LocalWeeklyMissionRules.CurrentWeek(StoredWeekly(sql,uid),OnlineClock.GetUtcNow());

    public static LocalWeeklyMissionState WeeklyForEdit(SqliteConnection db,SqliteTransaction tx,long uid,DateTimeOffset now)
        =>LocalWeeklyMissionRules.CurrentWeek(StoredWeekly(new Db(db,tx),uid),now);
    public static void SetWeeklyBindings(SqliteConnection db,SqliteTransaction tx,long uid,LocalWeeklyMissionState state)
        =>WriteWeekly(new Db(db,tx),uid,state);

    private static LocalWeeklyMissionState StoredWeekly(Db sql,long uid)
    {
        string? raw=AdventureDoc(sql,uid,WeeklyDomain);
        var doc=ActivityDocument(raw);
        var state=Parse(()=>
        {
            var result=new LocalWeeklyMissionState
            {
                Week=Number(doc,"Week"),LoginDay=Number(doc,"LoginDay"),Version=Version(uid,raw),
                Progress=(doc["Progress"] as JsonObject??[]).ToImmutableSortedDictionary(row=>int.Parse(row.Key),row=>row.Value!.GetValue<int>()),
                Claimers=(doc["Claimers"] as JsonArray??[]).Select(row=>new LocalWeeklyMissionClaimer(row!["Character"]!.GetValue<ushort>(),
                    row["Name"]!.GetValue<string>(),row["Grades"]!.GetValue<byte>())).ToImmutableArray()
            };
            LocalWeeklyMissionRules.Validate(result);
            return result;
        },WeeklyDomain);
        return state;
    }
    private void SaveWeekly(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,LocalWeeklyMissionPlan plan)
    {
        var sql=new Db(db,tx);
        long uid=AdventureUid(sql,current.Account);
        if(LocalOculusEntryRules.Periods(OnlineClock.GetUtcNow()).Week!=plan.Before.Week
            ||Version(uid,AdventureDoc(sql,uid,WeeklyDomain))!=plan.Before.Version)throw new LocalEntryLeaseException();
        WriteWeekly(sql,uid,plan.After);
    }
    private static void WriteWeekly(Db sql,long uid,LocalWeeklyMissionState state)
    {
        LocalWeeklyMissionRules.Validate(state);
        var doc=ActivityDocument(AdventureDoc(sql,uid,WeeklyDomain));
        doc["Week"]=state.Week;doc["LoginDay"]=state.LoginDay;
        doc["Progress"]=new JsonObject(state.Progress.Select(row=>KeyValuePair.Create(row.Key.ToString(),(JsonNode?)row.Value)));
        doc["Claimers"]=new JsonArray(state.Claimers.Select(row=>(JsonNode?)new JsonObject
            {["Character"]=row.Character,["Name"]=row.Name,["Grades"]=row.Grades}).ToArray());
        WriteActivityDocument(sql,uid,WeeklyDomain,doc);
    }

    private static JsonObject ActivityDocument(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return [];
        try{return JsonNode.Parse(raw) as JsonObject??throw new InvalidDataException("Activity document is not an object");}
        catch(JsonException ex){throw new InvalidDataException("Invalid activity document",ex);}
    }
    private static long Number(JsonObject? doc,string name,long fallback=0)=>doc?[name] is {} node?node.GetValue<long>():fallback;
    private static T Parse<T>(Func<T> read,string domain)
    {
        try{return read();}
        catch(Exception ex) when(ex is InvalidOperationException or FormatException or OverflowException or ArgumentException or NullReferenceException)
        {throw new InvalidDataException("Invalid activity document: "+domain,ex);}
    }
    private static void WriteActivityDocument(Db sql,long uid,string domain,JsonObject doc)
    {
        string payload=doc.ToJsonString();
        sql.Execute("""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(account_id,domain) DO UPDATE SET payload=excluded.payload,updated_utc=excluded.updated_utc
            """,uid,domain,payload,DateTimeOffset.UtcNow.ToString("O"));
        if(AdventureDoc(sql,uid,domain)!=payload)throw new InvalidDataException("Activity write was not retained");
    }
}
