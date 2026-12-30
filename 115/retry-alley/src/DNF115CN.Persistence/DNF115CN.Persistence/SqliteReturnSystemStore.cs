#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteReturnSystemStore(SqliteConnectionFactory factory)
{
    public const string Schema = """
CREATE TABLE IF NOT EXISTS desktop_growth_state(
 account_id INTEGER NOT NULL, character_id INTEGER NOT NULL, edition TEXT NOT NULL,
 points INTEGER NOT NULL DEFAULT 0 CHECK(points>=0), box_claimed INTEGER NOT NULL DEFAULT 0,
 upgrade_claimed INTEGER NOT NULL DEFAULT 0, unlimited_claimed INTEGER NOT NULL DEFAULT 0,
 PRIMARY KEY(account_id,character_id,edition),
 FOREIGN KEY(character_id) REFERENCES character(character_id) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS desktop_growth_clear(
 account_id INTEGER NOT NULL, character_id INTEGER NOT NULL, edition TEXT NOT NULL,
 run_id TEXT NOT NULL, day TEXT NOT NULL, awarded INTEGER NOT NULL CHECK(awarded IN(0,1)),
 PRIMARY KEY(account_id,character_id,edition,run_id));
CREATE TABLE IF NOT EXISTS return_system_state(
 account_id INTEGER NOT NULL, edition TEXT NOT NULL, character_id INTEGER NOT NULL,
 enrolled_at INTEGER NOT NULL, expires_at INTEGER NOT NULL, welcome_claimed INTEGER NOT NULL DEFAULT 0,
 PRIMARY KEY(account_id,edition),
 FOREIGN KEY(character_id) REFERENCES character(character_id) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS return_system_mission(
 account_id INTEGER NOT NULL, edition TEXT NOT NULL, mission_id INTEGER NOT NULL,
 progress INTEGER NOT NULL DEFAULT 0 CHECK(progress>=0), claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN(0,1)),
 PRIMARY KEY(account_id,edition,mission_id),
 FOREIGN KEY(account_id,edition) REFERENCES return_system_state(account_id,edition) ON DELETE CASCADE);
CREATE TABLE IF NOT EXISTS return_system_receipt(
 account_id INTEGER NOT NULL, edition TEXT NOT NULL, receipt TEXT NOT NULL, created_at INTEGER NOT NULL,
 PRIMARY KEY(account_id,edition,receipt));
""";
    public sealed record Growth(int Points, bool Box, bool Upgrade, bool Unlimited);
    public sealed record Mission(int Id, int Progress, bool Claimed);
    public sealed record ReturnState(long Character, long Enrolled, long Expires, bool Welcome, IReadOnlyList<Mission> Missions);
    static SqliteCommand Command(SqliteConnection c, SqliteTransaction t, string sql, params (string,object)[] values)
    {
        var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText=sql;
        foreach(var (name,value) in values)cmd.Parameters.AddWithValue(name,value);
        return cmd;
    }
    static void Owner(SqliteConnection c,SqliteTransaction t,long account,long character)
    {
        using var cmd=Command(c,t,"SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c",("$a",account),("$c",character));
        if(Convert.ToInt64(cmd.ExecuteScalar())!=1)throw new InvalidDataException("Desktop character ownership mismatch");
    }
    static Growth ReadGrowth(SqliteConnection c,SqliteTransaction t,long account,long character,string edition)
    {
        using var cmd=Command(c,t,"SELECT points,box_claimed,upgrade_claimed,unlimited_claimed FROM desktop_growth_state WHERE account_id=$a AND character_id=$c AND edition=$e",("$a",account),("$c",character),("$e",edition));
        using var r=cmd.ExecuteReader();return r.Read()?new(r.GetInt32(0),r.GetBoolean(1),r.GetBoolean(2),r.GetBoolean(3)):new(0,false,false,false);
    }
    public Growth ReadGrowth(long account,long character,string edition)
    {
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);return ReadGrowth(c,t,account,character,edition);
    }
    public Growth ClaimGrowth(long account,long character,string edition,int choice,int cost,IReadOnlyList<MailAttachment> rewards,long now)
    {
        if(choice is <0 or >2 || cost<0 || rewards.Count==0)throw new InvalidDataException("Invalid growth claim");
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);
        var s=ReadGrowth(c,t,account,character,edition);
        if((choice==0&&s.Box)||(choice==1&&s.Upgrade)||(choice==2&&s.Unlimited))throw new InvalidDataException("Growth reward already claimed");
        if(choice!=0&&(!s.Box||s.Points<cost))throw new InvalidDataException("Growth point prerequisite not met");
        using(var init=Command(c,t,"INSERT OR IGNORE INTO desktop_growth_state(account_id,character_id,edition) VALUES($a,$c,$e)",("$a",account),("$c",character),("$e",edition)))init.ExecuteNonQuery();
        string column=choice switch {0=>"box_claimed",1=>"upgrade_claimed",_=>"unlimited_claimed"};
        using(var set=Command(c,t,$"UPDATE desktop_growth_state SET {column}=1,points=points-$p WHERE account_id=$a AND character_id=$c AND edition=$e",("$p",cost),("$a",account),("$c",character),("$e",edition)))set.ExecuteNonQuery();
        var id=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"desktop-growth|{account}|{character}|{edition}|{choice}")).AsSpan(0,16));
        if(!SqliteInventoryStore.QueueMail(c,t,account,character,id,"Growth reward",rewards,now,checked(now+2592000)))throw new InvalidDataException("Growth delivery failed");
        var result=ReadGrowth(c,t,account,character,edition);t.Commit();return result;
    }
    public bool RecordGrowthClear(long account,long character,string edition,string runId,long now,int dailyLimit,int maxPoints)
    {
        if(string.IsNullOrWhiteSpace(runId)||dailyLimit<=0||maxPoints<=0)throw new InvalidDataException("Invalid server growth clear receipt");
        string day=DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd");
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);
        using(var replay=Command(c,t,"SELECT COUNT(*) FROM desktop_growth_clear WHERE account_id=$a AND character_id=$c AND edition=$e AND run_id=$r",("$a",account),("$c",character),("$e",edition),("$r",runId)))if(Convert.ToInt64(replay.ExecuteScalar())!=0)return false;
        using var count=Command(c,t,"SELECT COALESCE(SUM(awarded),0) FROM desktop_growth_clear WHERE account_id=$a AND character_id=$c AND edition=$e AND day=$d",("$a",account),("$c",character),("$e",edition),("$d",day));
        var s=ReadGrowth(c,t,account,character,edition);
        int award=Convert.ToInt32(count.ExecuteScalar())<dailyLimit&&s.Points<maxPoints?1:0;
        using(var receipt=Command(c,t,"INSERT INTO desktop_growth_clear(account_id,character_id,edition,run_id,day,awarded) VALUES($a,$c,$e,$r,$d,$v)",("$a",account),("$c",character),("$e",edition),("$r",runId),("$d",day),("$v",award)))receipt.ExecuteNonQuery();
        using(var up=Command(c,t,"INSERT INTO desktop_growth_state(account_id,character_id,edition,points) VALUES($a,$c,$e,$v) ON CONFLICT(account_id,character_id,edition) DO UPDATE SET points=MIN($m,points+$v)",("$a",account),("$c",character),("$e",edition),("$v",award),("$m",maxPoints)))up.ExecuteNonQuery();
        t.Commit();return award==1;
    }
    static ReturnState? ReadReturn(SqliteConnection c,SqliteTransaction t,long account,string edition)
    {
        long character,enrolled,expires;bool welcome;
        using(var cmd=Command(c,t,"SELECT character_id,enrolled_at,expires_at,welcome_claimed FROM return_system_state WHERE account_id=$a AND edition=$e",("$a",account),("$e",edition)))
        {using var r=cmd.ExecuteReader();if(!r.Read())return null;character=r.GetInt64(0);enrolled=r.GetInt64(1);expires=r.GetInt64(2);welcome=r.GetBoolean(3);}
        var rows=new List<Mission>();
        using(var cmd=Command(c,t,"SELECT mission_id,progress,claimed FROM return_system_mission WHERE account_id=$a AND edition=$e ORDER BY mission_id",("$a",account),("$e",edition)))
        {using var r=cmd.ExecuteReader();while(r.Read())rows.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetBoolean(2)));}
        return new(character,enrolled,expires,welcome,rows);
    }
    public ReturnState? ReadReturn(long account,string edition)
    {using var c=factory.Open();using var t=c.BeginTransaction();return ReadReturn(c,t,account,edition);}
    public ReturnState Enroll(long account,long character,string edition,IReadOnlyList<int> missions,IReadOnlyList<MailAttachment> welcome,long now,int period)
    {
        if(period<=0||missions.Count is 0 or >100||missions.Distinct().Count()!=missions.Count||welcome.Count==0)throw new InvalidDataException("Invalid return rules");
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);
        var previous=ReadReturn(c,t,account,edition);
        if(previous is not null){if(previous.Character!=character)throw new InvalidDataException("Return system belongs to another character");return previous;}
        using(var cmd=Command(c,t,"INSERT INTO return_system_state(account_id,edition,character_id,enrolled_at,expires_at,welcome_claimed) VALUES($a,$e,$c,$n,$x,1)",("$a",account),("$e",edition),("$c",character),("$n",now),("$x",checked(now+period))))cmd.ExecuteNonQuery();
        foreach(int id in missions){using var cmd=Command(c,t,"INSERT INTO return_system_mission(account_id,edition,mission_id) VALUES($a,$e,$m)",("$a",account),("$e",edition),("$m",id));cmd.ExecuteNonQuery();}
        var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"return-welcome|{account}|{edition}")).AsSpan(0,16));
        if(!SqliteInventoryStore.QueueMail(c,t,account,character,request,"Return welcome",welcome,now,checked(now+2592000)))throw new InvalidDataException("Return welcome delivery failed");
        var result=ReadReturn(c,t,account,edition)!;t.Commit();return result;
    }
    public ReturnState Progress(long account,long character,string edition,int mission,int goal,string receipt,long now)
    {
        if(goal<=0||string.IsNullOrWhiteSpace(receipt))throw new InvalidDataException("Invalid return progress");
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);var s=ReadReturn(c,t,account,edition)??throw new InvalidDataException("Return system not enrolled");
        if(s.Character!=character||s.Expires<=now||!s.Missions.Any(m=>m.Id==mission))throw new InvalidDataException("Return mission is unavailable");
        using(var add=Command(c,t,"INSERT OR IGNORE INTO return_system_receipt(account_id,edition,receipt,created_at) VALUES($a,$e,$r,$n)",("$a",account),("$e",edition),("$r",receipt),("$n",now)))
        {if(add.ExecuteNonQuery()==1){using var up=Command(c,t,"UPDATE return_system_mission SET progress=MIN($g,progress+1) WHERE account_id=$a AND edition=$e AND mission_id=$m AND claimed=0",("$g",goal),("$a",account),("$e",edition),("$m",mission));up.ExecuteNonQuery();}}
        var result=ReadReturn(c,t,account,edition)!;t.Commit();return result;
    }
    public ReturnState Claim(long account,long character,string edition,int mission,int goal,IReadOnlyList<MailAttachment> rewards,long now)
    {
        using var c=factory.Open();using var t=c.BeginTransaction();Owner(c,t,account,character);var s=ReadReturn(c,t,account,edition)??throw new InvalidDataException("Return system not enrolled");
        var m=s.Missions.SingleOrDefault(m=>m.Id==mission)??throw new InvalidDataException("Unknown return mission");
        if(s.Character!=character||s.Expires<=now||m.Claimed||m.Progress<goal||goal<=0||rewards.Count==0)throw new InvalidDataException("Return reward prerequisite not met or already claimed");
        var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"return-mission|{account}|{edition}|{mission}")).AsSpan(0,16));
        if(!SqliteInventoryStore.QueueMail(c,t,account,character,request,"Return mission",rewards,now,checked(now+2592000)))throw new InvalidDataException("Return mission delivery failed");
        using(var up=Command(c,t,"UPDATE return_system_mission SET claimed=1 WHERE account_id=$a AND edition=$e AND mission_id=$m",("$a",account),("$e",edition),("$m",mission)))up.ExecuteNonQuery();
        var result=ReadReturn(c,t,account,edition)!;t.Commit();return result;
    }
}
