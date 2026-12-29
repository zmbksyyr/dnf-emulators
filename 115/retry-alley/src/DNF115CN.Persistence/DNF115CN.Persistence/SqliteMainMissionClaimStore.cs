#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record MainMissionPayout(int Points,bool Limit,IReadOnlyList<MailAttachment> Attachments);
public sealed record MainMissionClaimResult(int Claimed,int Points,int Rest,int Mails,bool Accumulated);
public sealed record MainMissionRestRules(int Maximum,int Cost);

public sealed partial class SqliteMainMissionStore
{
    // [SERVER_POLICY V5-MM-6] Only characters with an earlier bound day accrue rest.
    // A skipped day after that first binding contributes three unfinished ordinary slots.
    // Derive the balance from saved history. Neither previews nor relogins rotate a wallet.
    private static int RestBalance(SqliteConnection db,SqliteTransaction tx,long account,long character,int day,MainMissionRestRules rules)
    {
        static DateOnly ParseDay(int key)=>DateOnly.TryParseExact(key.ToString(CultureInfo.InvariantCulture),"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var value)
            ?value:throw new InvalidDataException("Invalid mission page date");
        if(rules.Maximum<=0 || rules.Cost<=0 || rules.Cost>rules.Maximum)throw new InvalidDataException("Invalid mission rest rules");
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='main_mission_claim'";
        bool receipts=Convert.ToInt32(q.ExecuteScalar())==1;
        string spent=receipts?"(SELECT coalesce(sum(x.rest_spent),0) FROM main_mission_claim x WHERE x.account_id=s.account_id AND x.character_id=s.character_id AND x.cycle=0 AND x.period=s.period)":"0";
        q.CommandText=$"""
            SELECT s.period,count(*),sum(CASE WHEN s.position<3 AND s.completed=0 THEN 1 ELSE 0 END),{spent}
            FROM main_mission_slot s WHERE s.account_id=$a AND s.character_id=$c AND s.cycle=0 AND s.period<=$day
            GROUP BY s.period ORDER BY s.period;
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$day",day);
        int balance=0,missing=0;DateOnly? previous=null;
        using var rd=q.ExecuteReader();
        while(rd.Read())
        {
            var date=ParseDay(rd.GetInt32(0));int used=rd.GetInt32(3);
            if(previous is DateOnly prior)balance=Math.Min(rules.Maximum,checked(balance+missing+3*(date.DayNumber-prior.DayNumber-1)));
            if(rd.GetInt32(1)!=4 || used<0 || used>balance || used%rules.Cost!=0)throw new InvalidDataException("Inconsistent mission rest history");
            previous=date;missing=rd.GetInt32(2);balance-=used;
        }
        if(previous!=ParseDay(day))throw new InvalidDataException("No current day for rest balance");
        return balance;
    }

    public MainMissionClaimResult Claim(long account,long character,MainMissionPeriod period,int cycle,int target,
        bool useRest,long now,int minimum,int cap,MainMissionRestRules rest,int restGoal,
        Func<int,int,int,int,MainMissionPayout> plan,Action current)
    {
        // target -1 is the cumulative reward, -2 claims all eligible slots and then the cumulative reward.
        if(account<=0 || character<=0 || cycle is <0 or >1 || target< -2 || now<0 || minimum<1 || cap<1 || restGoal<1 ||
           (useRest && (cycle!=0 || target<0)))throw new InvalidDataException("Invalid main mission claim");
        current();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);CheckSchema(db,tx);
        using var q=db.CreateCommand();q.Transaction=tx;
        int key=cycle==0?period.Day:period.Week;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$day",period.Day);
        q.Parameters.AddWithValue("$week",period.Week);q.Parameters.AddWithValue("$k",cycle);q.Parameters.AddWithValue("$p",key);
        q.CommandText="""
            SELECT c.level,p.points,p.accumulated_claimed FROM character c
            JOIN main_mission_binding b ON b.account_id=c.account_id AND b.character_id=c.character_id AND b.day=$day
            JOIN main_mission_page p ON p.account_id=c.account_id AND p.character_id=c.character_id AND p.cycle=$k AND p.period=$p
            WHERE c.account_id=$a AND c.character_id=$c;
            """;
        int points;bool cumulative;
        using(var rd=q.ExecuteReader())
        {
            if(!rd.Read() || rd.GetInt32(0)<minimum)throw new InvalidDataException("Claim requires an eligible bound character");
            points=rd.GetInt32(1);cumulative=rd.GetBoolean(2);
            if(points<0 || points>cap || (cumulative && points!=cap) || rd.Read())throw new InvalidDataException("Invalid mission points");
        }
        int available=RestBalance(db,tx,account,character,period.Day,rest);
        q.CommandText="SELECT position,mission,completed,claimed FROM main_mission_slot WHERE account_id=$a AND character_id=$c AND cycle=$k AND period=$p ORDER BY position";
        var slots=new List<(int Pos,int Mission,bool Done,bool Claimed)>();
        using(var rd=q.ExecuteReader())while(rd.Read())slots.Add((rd.GetInt32(0),rd.GetInt32(1),rd.GetBoolean(2),rd.GetBoolean(3)));
        if(slots.Count!=4 || (target>=0 && !slots.Any(v=>v.Mission==target)))throw new InvalidDataException("Mission is not assigned");
        int claimed=0,mails=0;
        q.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='main_mission_limit_bonus'";
        bool bonusTable=Convert.ToInt32(q.ExecuteScalar())!=0;
        void Deliver(int mission,int position,int spend)
        {
            int bonusItem=0,bonusCount=0;
            if(cycle==0 && position==3 && bonusTable)
            {
                q.CommandText="SELECT mission,item_id,quantity,claimed FROM main_mission_limit_bonus WHERE account_id=$a AND character_id=$c AND day=$day";
                using var rd=q.ExecuteReader();
                if(rd.Read())
                {
                    if(rd.GetInt32(0)!=mission || rd.GetBoolean(3))throw new InvalidDataException("Inconsistent daily bonus");
                    bonusItem=rd.GetInt32(1);bonusCount=rd.GetInt32(2);
                }
            }
            var pay=plan(mission,spend>0?2:1,bonusItem,bonusCount);
            if((mission<0?pay.Points!=0:pay.Points<=0) || pay.Limit!=(cycle==0 && position==3) || pay.Attachments.Count==0 ||
                (spend>0 && (pay.Limit || spend>available)))throw new InvalidDataException("Ineligible mission payout");
            string identity=FormattableString.Invariant($"mainmission-v1:{account}:{character}:{cycle}:{key}:{mission}");
            var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0,16));
            if(!SqliteInventoryStore.QueueMail(db,tx,account,character,request,"畅玩任务",pay.Attachments,now,checked(now+30L*86400),"畅玩任务奖励"))
                throw new InvalidDataException("Mission reward could not be delivered");
            using var add=db.CreateCommand();add.Transaction=tx;
            add.CommandText="""
                CREATE TABLE IF NOT EXISTS main_mission_claim(
                    account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,cycle INTEGER NOT NULL,period INTEGER NOT NULL,
                    mission INTEGER NOT NULL,request_id TEXT NOT NULL UNIQUE,rest_spent INTEGER NOT NULL CHECK(rest_spent>=0),
                    credited INTEGER NOT NULL CHECK(credited>=0),claimed_at INTEGER NOT NULL,
                    PRIMARY KEY(account_id,character_id,cycle,period,mission),
                    FOREIGN KEY(account_id,character_id,cycle,period) REFERENCES main_mission_page(account_id,character_id,cycle,period) ON DELETE CASCADE);
                INSERT INTO main_mission_claim VALUES($a,$c,$k,$p,$m,$r,$spent,$points,$now);
                """;
            int gain=Math.Min(pay.Points,cap-points);
            add.Parameters.AddWithValue("$a",account);add.Parameters.AddWithValue("$c",character);add.Parameters.AddWithValue("$k",cycle);
            add.Parameters.AddWithValue("$p",key);add.Parameters.AddWithValue("$m",mission);add.Parameters.AddWithValue("$r",request.ToString("N"));
            add.Parameters.AddWithValue("$spent",spend);add.Parameters.AddWithValue("$points",gain);add.Parameters.AddWithValue("$now",now);
            add.ExecuteNonQuery();
            if(mission>=0)
            {
                add.CommandText="UPDATE main_mission_slot SET claimed=1 WHERE account_id=$a AND character_id=$c AND cycle=$k AND period=$p AND mission=$m AND completed=1 AND claimed=0";
                if(add.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission claim changed");
            }
            if(bonusItem!=0)
            {
                q.CommandText="UPDATE main_mission_limit_bonus SET claimed=1 WHERE account_id=$a AND character_id=$c AND day=$day AND claimed=0";
                if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("Limit reward already delivered");
            }
            if(spend>0)
            {
                available-=spend;
                q.CommandText="""
                    UPDATE main_mission_slot SET progress=MIN($goal,progress+1),completed=CASE WHEN progress+1>=$goal THEN 1 ELSE 0 END
                    WHERE account_id=$a AND character_id=$c AND cycle=1 AND period=$week AND mission=70 AND completed=0 AND claimed=0;
                    """;
                q.Parameters.AddWithValue("$goal",restGoal);q.ExecuteNonQuery();
            }
            points+=gain;claimed++;mails+=pay.Attachments.Count;
        }
        foreach(var s in slots)
        {
            if(target!=-2 && target!=s.Mission)continue;
            if(s.Claimed)continue;
            if(!s.Done){if(target!=-2)throw new InvalidDataException("Mission not complete");continue;}
            Deliver(s.Mission,s.Pos,useRest?rest.Cost:0);
        }
        if(target==-1 && points<cap)throw new InvalidDataException("Cumulative reward not earned");
        if(target is -1 or -2 && points==cap && !cumulative){Deliver(-1,-1,0);cumulative=true;}
        if(claimed>0)
        {
            q.CommandText="UPDATE main_mission_page SET points=$points,accumulated_claimed=$done WHERE account_id=$a AND character_id=$c AND cycle=$k AND period=$p";
            q.Parameters.AddWithValue("$points",points);q.Parameters.AddWithValue("$done",cumulative?1:0);
            if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission page missing");
        }
        current();tx.Commit();return new(claimed,points,available,mails,cumulative);
    }
}
