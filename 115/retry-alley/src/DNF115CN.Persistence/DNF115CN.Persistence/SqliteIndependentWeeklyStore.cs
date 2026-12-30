#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Weekly96Definition(int Id,int Target,uint Item,uint Quantity)
{
    public int RequiredCharacterQuest { get; init; }
}
public sealed record Weekly96Assignment(int Category,int[] Missions);
public sealed record Weekly96Fact(string Key,string Fingerprint,IReadOnlyDictionary<int,int> Deltas)
{
    public IReadOnlyDictionary<int,int> Maxima {get;init;}=new Dictionary<int,int>();
}
// A raid clear identifies the paid run and its final phase, never a synthetic dungeon ID.
public sealed record Weekly96CompletedRaid(SpecialDungeonOwner Owner,int Raid,int Mode,int Phase,int SettlementWeek);
public sealed record Weekly96CompletedFloor(SpecialDungeonOwner Owner,string Key,int Floor);
public sealed record Weekly96CompletedContent(SpecialDungeonOwner Owner,string Key,string Content,int Mode,uint Dungeon)
{
    public int? SettlementWeek { get; init; }
}
public sealed record Weekly96Slot(int Slot,int Mission,int Progress,int Target,bool Claimed);
public sealed record Weekly96View(int Week,int Category,bool Enabled,string Outcome,IReadOnlyList<Weekly96Slot> Slots);

// [SERVER_POLICY V5-W96-1] Explicit per-character opt-in. Four authored missions are fixed
// for one game week. A reward is unique per selected character, week and position.
// This policy does not assert that the native 8734/event2548 entrance is reachable.
public sealed partial class SqliteIndependentWeeklyStore(SqliteConnectionFactory factory)
{
    public Weekly96View Run(long owner,long character,int week,long unix,int minimumLevel,
        IReadOnlyDictionary<int,Weekly96Definition> definitions,Weekly96Assignment? start,int claim,
        Weekly96Fact? fact,Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,Action check,
        SqliteConnection? ambient=null,SqliteTransaction? transaction=null)
    {
        if(week<20000101 || minimumLevel<1 || claim<0 || claim>4 || unix<0 || definitions.Count!=37)
            throw new InvalidDataException("Invalid independent weekly request");
        if((ambient==null)!=(transaction==null))throw new ArgumentException("Weekly ambient transaction mismatch");
        check();using var opened=ambient==null?factory.Open():null;var db=ambient??opened!;
        using var started=transaction==null?db.BeginTransaction(deferred:false):null;var tx=transaction??started!;
        using var q=db.CreateCommand();q.Transaction=tx;
        void P(string key,object value){if(q.Parameters.Contains(key))q.Parameters[key].Value=value;else q.Parameters.AddWithValue(key,value);}
        P("$a",owner);P("$c",character);P("$w",week);P("$now",unix);
        int Scalar(string sql){q.CommandText=sql;return Convert.ToInt32(q.ExecuteScalar());}
        int Update(string sql){q.CommandText=sql;return q.ExecuteNonQuery();}
        if(Scalar("SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c")!=1)
            throw new InvalidDataException("Independent weekly owner changed");
        if(Scalar("SELECT level FROM character WHERE account_id=$a AND character_id=$c")<minimumLevel)
            {check();started?.Commit();return new(week,0,false,"等级不足",Array.Empty<Weekly96Slot>());}
        Update(Schema);
        // Reject inconsistent historical ownership even if the current character row is valid.
        foreach(string table in new[]{"independent_weekly96_selection","independent_weekly96_slot","independent_weekly96_event","independent_weekly96_reward"})
            if(Scalar($"SELECT count(*) FROM {table} WHERE character_id=$c AND account_id<>$a")!=0)
                throw new InvalidDataException("Independent weekly persisted owner changed");

        if(Scalar("SELECT coalesce(max(week),0) FROM independent_weekly96_selection WHERE character_id=$c")>week)
            throw new InvalidDataException("Independent weekly clock moved backwards");
        int category=0;bool enabled=Scalar("SELECT count(*) FROM independent_weekly96_selection WHERE character_id=$c AND week=$w")==1;
        string outcome="进度";
        if(start!=null)
        {
            if(start.Category<1 || start.Missions.Length!=4 || start.Missions.Distinct().Count()!=4 ||
                start.Missions.Any(id=>!definitions.ContainsKey(id)))throw new InvalidDataException("Invalid independent weekly assignment");
            if(enabled)outcome="本周已启用，不可重选";
            else
            {
                P("$cat",start.Category);
                Update("INSERT INTO independent_weekly96_selection VALUES($a,$c,$w,$cat,$now)");
                for(int i=0;i<4;i++)
                {
                    var m=definitions[start.Missions[i]];
                    if(m.Target<1 || m.Item==0 || m.Quantity==0)throw new InvalidDataException("Invalid independent weekly definition");
                    P("$s",i+1);P("$m",m.Id);P("$goal",m.Target);P("$item",m.Item);P("$n",m.Quantity);
                    Update("INSERT INTO independent_weekly96_slot VALUES($a,$c,$w,$s,$m,0,$goal,$item,$n,0)");
                }
                enabled=true;outcome="已启用";
            }
        }
        if(enabled)
        {
            category=Scalar("SELECT category FROM independent_weekly96_selection WHERE character_id=$c AND week=$w");
            if(fact!=null)
            {
                if(string.IsNullOrWhiteSpace(fact.Key) || fact.Key.Length>200 || fact.Fingerprint.Length!=64 ||
                    fact.Fingerprint.Any(c=>!Uri.IsHexDigit(c)) || fact.Deltas.Concat(fact.Maxima).Any(d=>!definitions.ContainsKey(d.Key)||d.Value<0||d.Value>100000))
                    throw new InvalidDataException("Invalid independent weekly business fact");
                P("$key",fact.Key);P("$hash",fact.Fingerprint);
                q.CommandText="SELECT fingerprint FROM independent_weekly96_event WHERE character_id=$c AND event_key=$key";
                var old=q.ExecuteScalar() as string;
                if(old!=null && old!=fact.Fingerprint)throw new InvalidDataException("Independent weekly business fact changed");
                if(old==null)
                {
                    Update("INSERT INTO independent_weekly96_event VALUES($a,$c,$w,$key,$hash,$now)");
                    foreach(var d in fact.Deltas.Where(d=>d.Value>0))
                    {
                        int gate=definitions[d.Key].RequiredCharacterQuest;
                        if(gate>0)
                        {
                            // Check the confirmed episode at the first award of this run, on the same
                            // transaction as the event. Replaying an older clear cannot award it later.
                            P("$gate",gate);
                            if(Scalar("SELECT count(*) FROM character_finished_quest WHERE character_id=$c AND quest_id=$gate")!=1)continue;
                        }
                        P("$m",d.Key);P("$delta",d.Value);
                        Update("UPDATE independent_weekly96_slot SET progress=min(target,progress+$delta) WHERE character_id=$c AND week=$w AND mission=$m AND claimed=0");
                    }
                    foreach(var d in fact.Maxima.Where(d=>d.Value>0))
                    {
                        P("$m",d.Key);P("$max",d.Value);
                        Update("UPDATE independent_weekly96_slot SET progress=max(progress,min(target,$max)) WHERE character_id=$c AND week=$w AND mission=$m AND claimed=0");
                    }
                }
            }
            if(claim>0)
            {
                P("$s",claim);
                q.CommandText="SELECT mission,progress,target,item,quantity,claimed FROM independent_weekly96_slot WHERE character_id=$c AND week=$w AND slot=$s";
                int mission,progress,target,claimed;uint item,quantity;
                using(var r=q.ExecuteReader())
                {
                    if(!r.Read())throw new InvalidDataException("Independent weekly slot missing");
                    mission=r.GetInt32(0);progress=r.GetInt32(1);target=r.GetInt32(2);item=checked((uint)r.GetInt64(3));quantity=checked((uint)r.GetInt64(4));claimed=r.GetInt32(5);
                }
                if(claimed==1)outcome="奖励已领取";
                else if(progress<target)outcome="进度不足";
                else
                {
                    var m=definitions[mission];
                    if(m.Target!=target || m.Item!=item || m.Quantity!=quantity)throw new InvalidDataException("Independent weekly pinned definition changed");
                    string identity=FormattableString.Invariant($"weekly96:{owner}:{character}:{week}:{claim}:{mission}");
                    var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0,16));
                    var mail=planner(item,quantity);
                    if(mail is not {Count:1} || mail[0].Item!=item || mail[0].Quantity!=quantity ||
                        !SqliteInventoryStore.QueueMail(db,tx,owner,character,request,"独立96级周任务",mail,unix,checked(unix+30L*86400),"单机兼容周任务奖励"))
                        throw new InvalidDataException("Independent weekly reward unavailable");
                    P("$request",request.ToString("N"));P("$m",mission);P("$item",item);P("$n",quantity);
                    Update("INSERT INTO independent_weekly96_reward VALUES($a,$c,$w,$s,$m,$item,$n,$request,$now)");
                    if(Update("UPDATE independent_weekly96_slot SET claimed=1 WHERE character_id=$c AND week=$w AND slot=$s AND claimed=0")!=1)
                        throw new InvalidDataException("Independent weekly reward conflict");
                    outcome="奖励已发至邮件";
                }
            }
        }
        else outcome="未启用";
        var slots=new List<Weekly96Slot>();
        q.CommandText="SELECT slot,mission,progress,target,claimed FROM independent_weekly96_slot WHERE character_id=$c AND week=$w ORDER BY slot";
        using(var r=q.ExecuteReader()){while(r.Read())slots.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),r.GetInt32(4)==1));}
        if(enabled && slots.Count!=4)throw new InvalidDataException("Independent weekly assignment incomplete");
        check();started?.Commit();return new(week,category,enabled,outcome,slots);
    }

    // Both producers emit only verified committed gameplay transitions.
    public void AttachFloorSettlements(Func<SpecialDungeonOwner,(int Week,long Unix)> clock,int minimumLevel,
        IReadOnlyDictionary<int,Weekly96Definition> definitions,Func<int,IReadOnlyDictionary<int,int>> maxima,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,
        Func<Weekly96CompletedContent,IReadOnlyDictionary<int,int>>? contentDeltas=null,
        Func<Weekly96CompletedRaid,IReadOnlyDictionary<int,int>>? raidDeltas=null)
    {
        if(factory.IndependentWeeklySettlement!=null)throw new InvalidOperationException("Duplicate independent weekly settlement");
        factory.IndependentWeeklySettlement=(db,tx,state)=>
        {
            void Apply(SpecialDungeonOwner owner,string key,string identity,IReadOnlyDictionary<int,int> deltas,IReadOnlyDictionary<int,int>? maximum=null,int? settlementWeek=null)
            {
                if(owner.Account<=0 || owner.Character<=0 || string.IsNullOrWhiteSpace(key))throw new InvalidDataException("Invalid verified weekly owner or key");
                using var q=db.CreateCommand();q.Transaction=tx;
                q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='independent_weekly96_selection'";
                if(Convert.ToInt32(q.ExecuteScalar())!=1)return;
                var now=clock(owner);
                // A late settlement may grant its frozen economy, never credit a different weekly roster.
                if(settlementWeek is int expected && expected!=now.Week)return;
                q.CommandText="SELECT count(*) FROM independent_weekly96_selection WHERE account_id=$a AND character_id=$c AND week=$w";
                q.Parameters.AddWithValue("$a",owner.Account);q.Parameters.AddWithValue("$c",owner.Character);q.Parameters.AddWithValue("$w",now.Week);
                if(Convert.ToInt32(q.ExecuteScalar())!=1)return;
                string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                var fact=new Weekly96Fact(key,hash,deltas){Maxima=maximum??new Dictionary<int,int>()};
                Run(owner.Account,owner.Character,now.Week,now.Unix,minimumLevel,definitions,null,0,fact,planner,static()=>{},db,tx);
            }
            if(state.Weekly96Raids.Count!=0)
            {
                if(raidDeltas==null || state.ExpectedRevision<0 || state.Closed || state.Weekly96Content.Count!=0 || state.Weekly96Floor!=null ||
                   !Guid.TryParseExact(state.RunId,"N",out var raidRun) || raidRun==Guid.Empty || state.RunId!=raidRun.ToString("N") ||
                   state.Weekly96Raids.Select(e=>e.Owner).Distinct().Count()!=state.Weekly96Raids.Count ||
                   state.Weekly96Raids.Select(e=>(e.Raid,e.Mode,e.Phase,e.SettlementWeek)).Distinct().Count()!=1)
                    throw new InvalidDataException("Invalid weekly raid roster");
                foreach(var source in state.Weekly96Raids)
                {
                    if(state.Content!=FormattableString.Invariant($"legacy-raid:{source.Raid}") || source.SettlementWeek<=0 ||
                       (source.Raid,source.Mode,source.Phase) is not ((2,0 or 2,0) or (3,0 or 2,1) or (6,>=0 and <=3,1)))
                        throw new InvalidDataException("Invalid weekly raid settlement");
                    string identity=FormattableString.Invariant($"{state.Content}-clear:{source.Mode}:{source.Phase}:{source.SettlementWeek}");
                    Apply(source.Owner,"raid-final:"+state.RunId,identity,raidDeltas(source),settlementWeek:source.SettlementWeek);
                }
            }
            if(state.Weekly96Content.Select(x=>x.Owner).Distinct().Count()!=state.Weekly96Content.Count)throw new InvalidDataException("Duplicate verified weekly content owner");
            foreach(var source in state.Weekly96Content)
            {
                bool validSource = source.Content == state.Content && source.Content switch
                {
                    "semiraid:evildomwar" => (source.Mode,source.Dungeon) is (0,5416u) or (1,5422u) or (2,5436u) or (4,100000225u) or (6,100002670u)
                    && Guid.TryParseExact(state.RunId,"N",out var war) && war!=Guid.Empty
                    && source.Key=="evildom-clear:"+state.RunId && state.ExpectedRevision>=0 && !state.Closed && source.SettlementWeek is >0,
                "semiraid:exile" => (source.Mode,source.Dungeon) is (0,100000381u) or (2,100000386u)
                        && Guid.TryParseExact(state.RunId,"N",out var exileRun) && exileRun!=Guid.Empty
                        && source.Key=="exile-clear:"+state.RunId && state.ExpectedRevision>=0 && !state.Closed
                        && source.SettlementWeek is >0,
                    "oculus" => source.Mode >= 0,
                    "dazzlement" => source.Mode is >= 1 and <= 7 && Guid.TryParseExact(state.RunId,"N",out var run)
                        && run != Guid.Empty && source.Key == "dazzlement-deposit:" + state.RunId,
                    _ => false
                };
                if(!validSource || source.Dungeon==0 || contentDeltas==null)throw new InvalidDataException("Invalid verified weekly content");
                Apply(source.Owner,source.Key,FormattableString.Invariant($"{source.Content}-clear:{source.Mode}:{source.Dungeon}"),contentDeltas(source),settlementWeek:source.SettlementWeek);
            }
            if(state.Weekly96Floor is {} floor)
            {
                if(floor.Floor is <1 or >1000)throw new InvalidDataException("Invalid verified weekly floor");
                Apply(floor.Owner,floor.Key,FormattableString.Invariant($"ruby-floor:{floor.Floor}"),new Dictionary<int,int>(),maxima(floor.Floor));
            }
        };
    }

    public const string Schema="""
        CREATE TABLE IF NOT EXISTS independent_weekly96_selection(account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,week INTEGER NOT NULL,category INTEGER NOT NULL CHECK(category>0),created_at INTEGER NOT NULL,PRIMARY KEY(character_id,week));
        CREATE TABLE IF NOT EXISTS independent_weekly96_slot(account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,week INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 4),mission INTEGER NOT NULL,progress INTEGER NOT NULL CHECK(progress>=0 AND progress<=target),target INTEGER NOT NULL CHECK(target>0),item INTEGER NOT NULL CHECK(item>0),quantity INTEGER NOT NULL CHECK(quantity>0),claimed INTEGER NOT NULL CHECK(claimed IN(0,1)),PRIMARY KEY(character_id,week,slot),UNIQUE(character_id,week,mission),FOREIGN KEY(character_id,week) REFERENCES independent_weekly96_selection(character_id,week) ON DELETE CASCADE);
        CREATE TABLE IF NOT EXISTS independent_weekly96_event(account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,week INTEGER NOT NULL,event_key TEXT NOT NULL,fingerprint TEXT NOT NULL,recorded_at INTEGER NOT NULL,PRIMARY KEY(character_id,week,event_key),FOREIGN KEY(character_id,week) REFERENCES independent_weekly96_selection(character_id,week) ON DELETE CASCADE);
        CREATE TABLE IF NOT EXISTS independent_weekly96_reward(account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,week INTEGER NOT NULL,slot INTEGER NOT NULL,mission INTEGER NOT NULL,item INTEGER NOT NULL,quantity INTEGER NOT NULL,request_id TEXT NOT NULL UNIQUE,claimed_at INTEGER NOT NULL,PRIMARY KEY(character_id,week,slot),FOREIGN KEY(character_id,week,slot) REFERENCES independent_weekly96_slot(character_id,week,slot) ON DELETE CASCADE);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_independent_weekly96_fact ON independent_weekly96_event(character_id,event_key);
        """;
}
