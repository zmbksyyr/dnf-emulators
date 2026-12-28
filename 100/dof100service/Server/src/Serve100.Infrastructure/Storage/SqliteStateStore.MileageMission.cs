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

public sealed partial class SqliteStateStore:ILocalMileageStageStore
{
    private const string MileageMissionDomain="mileage_mission";

    // chn_mileageshopmission.etc 的十行目标。活动周期与积分消费日限是不同概念。
    private static readonly int[] MileageGoals=[3,2,15,10800,300,6,5000000,500,3,2];
    private Func<LocalAccountSnapshot,long,int>? _guildContribution;
    public void BindGuildContribution(Func<LocalAccountSnapshot,long,int> contribution)=>_guildContribution=contribution;
    private bool ProjectMileageGuild(LocalAccountSnapshot account,JsonObject doc,int[] values)
    {
        if(_guildContribution==null||values[7]>=MileageGoals[7])return false;
        long day=LocalBattlePassMissionRules.DailyPeriod(OnlineClock.GetUtcNow());
        long last=Parse(()=>Number(doc,"S9GuildDay"),MileageMissionDomain);
        if(day<last)return false;
        long credited=last==day?Parse(()=>Number(doc,"S9GuildAmount"),MileageMissionDomain):0;
        int earned=_guildContribution(account,day);
        if(credited<0||earned<=credited)return false;
        values[7]=(int)Math.Min(MileageGoals[7],values[7]+(long)earned-credited);
        doc["S9GuildDay"]=day;doc["S9GuildAmount"]=(long)earned;
        return true;
    }
    private static int[] MileageProgress(JsonObject doc)
    {
        if(doc["S9Progress"] is null)return new int[MileageGoals.Length];
        if(doc["S9Progress"] is not JsonArray {Count:10} rows)throw new InvalidDataException("Invalid mileage objective count");
        return Parse(()=>rows.Select((row,i)=>Math.Clamp(row!.GetValue<int>(),0,MileageGoals[i])).ToArray(),MileageMissionDomain);
    }
    private void UpdateMileageObjectives(Db db,long uid,LocalAccountSnapshot account,
        System.Collections.Immutable.ImmutableArray<LocalActivityFact> facts,bool? login=null)
    {
        var doc=ActivityDocument(AdventureDoc(db,uid,MileageMissionDomain));
        int[] values=MileageProgress(doc);
        bool changed=ProjectMileageGuild(account,doc,values);
        void Add(int id,long amount)
        {
            if(amount<=0||values[id-1]>=MileageGoals[id-1])return;
            values[id-1]=(int)Math.Min(MileageGoals[id-1],values[id-1]+amount);changed=true;
        }
        long tick=OnlineClock.GetTimestamp(),freq=OnlineClock.TimestampFrequency;
        if(login==true)
        {
            int day=LocalReturnAttendance.DayKeyOf(OnlineClock.GetUtcNow());
            if(Parse(()=>Number(doc,"S9LoginDay"),MileageMissionDomain)<day)
            {
                Add(1,1);doc["S9LoginDay"]=day;
            }
            doc["S9Online"]=new JsonObject {["Epoch"]=account.Epoch,["Owner"]=account.OwnerGuid.ToString("N"),["From"]=tick};
            changed=true;
        }
        else if(doc["S9Online"] is JsonObject anchor&&Parse(()=>anchor["Owner"]?.GetValue<string>()==account.OwnerGuid.ToString("N")
            &&Number(anchor,"Epoch")==account.Epoch,MileageMissionDomain))
        {
            long from=Parse(()=>Number(anchor,"From",tick),MileageMissionDomain);
            long elapsed=Math.Max(0,(tick-from)/freq);
            if(elapsed>0&&values[3]<MileageGoals[3])
            {
                Add(4,elapsed);anchor["From"]=from+elapsed*freq;
            }
            if(login==false){doc.Remove("S9Online");changed=true;}
        }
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
        ProjectMileageGuild(account,doc,values);
        return Parse(()=>new LocalMileageMissionState([..values],(int)Number(doc,"S9Claimed"),(int)Number(doc,"S9Stages")),MileageMissionDomain);
    }
    /// <summary>领取一个已完成任务的点数；未完成或已领返回 false。</summary>
    public async Task<bool> ClaimMileageMissionAsync(LocalAccountSnapshot account,int id,CancellationToken token)
    {
        if(_playersRoot is null||id<1||id>MileageGoals.Length)return false;
        try
        {
            using var db=await OpenLocal(token);
            using var tx=await db.BeginWriteAsync(token);
            var sql=new Db(db,tx);
            long uid=AdventureUid(sql,account.Account);
            var doc=ActivityDocument(AdventureDoc(sql,uid,MileageMissionDomain));
            var state=MileageState(account,doc);
            if(state.Progress[id-1]<MileageGoals[id-1]||(state.Claimed>>(id-1)&1)!=0)return false;
            doc["S9Progress"]=new JsonArray(state.Progress.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray());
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
            doc["S9Progress"]=new JsonArray(state.Progress.Select(n=>(JsonNode?)JsonValue.Create(n)).ToArray());
            doc["S9Stages"]=state.Stages|1<<stage;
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
