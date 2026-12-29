#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record StampTourView(int Edition,int Logins,int Stamps,bool GiftReceived,bool ExtraReceived,string Outcome);
public sealed record StampTourPrize(int Goal,uint Item,uint Quantity,int Stamps);
public sealed class SqliteStampTourStore(SqliteConnectionFactory factory)
{
    // [SERVER_POLICY V5-ST-1] An account starts a 56-day local edition on its first selected login.
    public const int Length=56;
    public StampTourDetail Run(long owner,long character,DateOnly day,int week,long unix,bool login,
        IReadOnlyList<StampTourMission> definitions,IReadOnlyList<StampTourGroup> groups,
        StampTourOperation? operation,IReadOnlyList<StampTourSignal>? signals,
        Func<uint,uint,IReadOnlyList<MailAttachment>?> planner,Action check)
    {
        check();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);
        using var q=db.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("$a",owner);q.Parameters.AddWithValue("$c",character);
        void P(string key,object value){if(q.Parameters.Contains(key))q.Parameters[key].Value=value;else q.Parameters.AddWithValue(key,value);}
        int Scalar(string sql){q.CommandText=sql;return Convert.ToInt32(q.ExecuteScalar());}
        int Update(string sql){q.CommandText=sql;return q.ExecuteNonQuery();}
        if(Scalar("SELECT count(*) FROM character WHERE account_id=$a AND character_id=$c")!=1)throw new InvalidDataException("Stamp ownership changed");
        Update("""
            CREATE TABLE IF NOT EXISTS stamp_tour_account(account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,first_day INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS stamp_tour_visit(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,game_day INTEGER NOT NULL,first_character INTEGER NOT NULL,PRIMARY KEY(account_id,game_day));
            CREATE INDEX IF NOT EXISTS ix_stamp_visit ON stamp_tour_visit(account_id,edition);
            CREATE TABLE IF NOT EXISTS stamp_tour_prize(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,prize INTEGER NOT NULL,character_id INTEGER NOT NULL,item_id INTEGER NOT NULL,quantity INTEGER NOT NULL,stamps INTEGER NOT NULL CHECK(stamps>=0),request_id TEXT NOT NULL UNIQUE,claimed_at INTEGER NOT NULL,PRIMARY KEY(account_id,edition,prize));
            CREATE TABLE IF NOT EXISTS stamp_tour_progress(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,mission INTEGER NOT NULL,progress INTEGER NOT NULL CHECK(progress>=0),PRIMARY KEY(account_id,edition,mission));
            CREATE TABLE IF NOT EXISTS stamp_tour_event(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,event_key TEXT NOT NULL,fingerprint TEXT NOT NULL,PRIMARY KEY(account_id,edition,event_key));
            CREATE TABLE IF NOT EXISTS stamp_tour_limit(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,mission INTEGER NOT NULL,cycle INTEGER NOT NULL,period INTEGER NOT NULL,used INTEGER NOT NULL CHECK(used>=0),PRIMARY KEY(account_id,edition,mission,cycle,period));
            CREATE TABLE IF NOT EXISTS stamp_tour_spend(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,mission INTEGER NOT NULL,character_id INTEGER NOT NULL,spent INTEGER NOT NULL CHECK(spent=1),used_at INTEGER NOT NULL,PRIMARY KEY(account_id,edition,mission));
            CREATE TABLE IF NOT EXISTS stamp_tour_group(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,group_id INTEGER NOT NULL,character_id INTEGER NOT NULL,claimed_at INTEGER NOT NULL,PRIMARY KEY(account_id,edition,group_id));
            CREATE TABLE IF NOT EXISTS stamp_tour_buff(account_id INTEGER NOT NULL REFERENCES stamp_tour_account(account_id) ON DELETE CASCADE,edition INTEGER NOT NULL,buff INTEGER NOT NULL,group_id INTEGER NOT NULL,PRIMARY KEY(account_id,edition,buff));
            """);
        P("$d",day.DayNumber);P("$w",week);P("$now",unix);
        if(login)Update("INSERT INTO stamp_tour_account VALUES($a,$d) ON CONFLICT(account_id) DO NOTHING");
        int anchor=Scalar("SELECT coalesce((SELECT first_day FROM stamp_tour_account WHERE account_id=$a),-1)");
        if(anchor<0 || anchor>day.DayNumber || Scalar("SELECT coalesce(max(game_day),-1) FROM stamp_tour_visit WHERE account_id=$a")>day.DayNumber)throw new InvalidDataException("Stamp calendar unavailable");
        var first=DateOnly.FromDayNumber(anchor+(day.DayNumber-anchor)/Length*Length);
        int edition=first.Year*10000+first.Month*100+first.Day;P("$e",edition);
        if(login)Update("INSERT INTO stamp_tour_visit VALUES($a,$e,$d,$c) ON CONFLICT(account_id,game_day) DO NOTHING");
        int visits=Scalar("SELECT count(*) FROM stamp_tour_visit WHERE account_id=$a AND edition=$e");
        int Progress(StampTourMission m)
        {
            if(m.Type=="daily_login")return Math.Min(visits,m.Goal);
            P("$m",m.Key);return Scalar("SELECT coalesce((SELECT progress FROM stamp_tour_progress WHERE account_id=$a AND edition=$e AND mission=$m),0)");
        }
        bool Claimed(int key){P("$pr",key);return Scalar("SELECT count(*) FROM stamp_tour_prize WHERE account_id=$a AND edition=$e AND prize=$pr")==1;}
        int Balance()=>Scalar("SELECT (SELECT coalesce(sum(stamps),0) FROM stamp_tour_prize WHERE account_id=$a AND edition=$e)-(SELECT coalesce(sum(spent),0) FROM stamp_tour_spend WHERE account_id=$a AND edition=$e)");
        foreach(var signal in signals??Array.Empty<StampTourSignal>())
        {
            if(signal.Day!=0 && (signal.Day<edition || signal.Day>day.Year*10000+day.Month*100+day.Day))continue;
            var factDay=signal.Day==0?day:new DateOnly(signal.Day/10000,signal.Day/100%100,signal.Day%100);
            var factThursday=factDay.AddDays(-(((int)factDay.DayOfWeek-(int)DayOfWeek.Thursday+7)%7));
            int factWeek=signal.Day==0?week:factThursday.Year*10000+factThursday.Month*100+factThursday.Day;
            if(signal.Count<1 || signal.Count>100000 || string.IsNullOrWhiteSpace(signal.Key) || signal.Key.Length>180)throw new InvalidDataException("Invalid stamp fact");
            P("$key",signal.Key);P("$hash",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{signal.Type}|{signal.Count}|{signal.Value}"))));
            q.CommandText="SELECT fingerprint FROM stamp_tour_event WHERE account_id=$a AND edition=$e AND event_key=$key";
            var old=q.ExecuteScalar() as string;if(old!=null && old!=q.Parameters["$hash"].Value as string)throw new InvalidDataException("Stamp fact changed");
            if(old==null)
            {
                Update("INSERT INTO stamp_tour_event VALUES($a,$e,$key,$hash)");
                foreach(var m in definitions.Where(m=>m.Type==signal.Type && (m.Conditions.Count==0 || m.Conditions.Contains(signal.Value))))
                {
                    int amount=Math.Min(signal.Count,m.Goal-Progress(m));
                    P("$m",m.Key);
                    int Limit(int cycle,int period,int limit)
                    {
                        if(limit<1)return amount;P("$cycle",cycle);P("$period",period);
                        int used=Scalar("SELECT coalesce((SELECT used FROM stamp_tour_limit WHERE account_id=$a AND edition=$e AND mission=$m AND cycle=$cycle AND period=$period),0)");
                        return Math.Min(amount,Math.Max(0,limit-used));
                    }
                    amount=Limit(0,factDay.DayNumber,m.DailyLimit);amount=Limit(1,factWeek,m.WeeklyLimit);
                    if(amount<=0)continue;P("$n",amount);
                    Update("INSERT INTO stamp_tour_progress VALUES($a,$e,$m,$n) ON CONFLICT(account_id,edition,mission) DO UPDATE SET progress=progress+$n");
                    foreach(var cap in new[]{(0,factDay.DayNumber,m.DailyLimit),(1,factWeek,m.WeeklyLimit)})
                    {
                        if(cap.Item3<=0)continue;P("$cycle",cap.Item1);P("$period",cap.Item2);
                        Update("INSERT INTO stamp_tour_limit VALUES($a,$e,$m,$cycle,$period,$n) ON CONFLICT(account_id,edition,mission,cycle,period) DO UPDATE SET used=used+$n");
                    }
                }
            }
        }
        string outcome="进度";
        StampTourActionStatus actionStatus=StampTourActionStatus.None;
        void Outcome(string value,StampTourActionStatus status){outcome=value;actionStatus=status;}
        void Grant(int key,StampTourPrize reward)
        {
            string identity=FormattableString.Invariant($"stamp-2622:{owner}:{edition}:{key}");
            var request=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0,16));
            if(reward.Item!=0)
            {
                var mail=planner(reward.Item,reward.Quantity);
                if(mail is not {Count:1} || mail[0].Item!=reward.Item || mail[0].Quantity!=reward.Quantity ||
                    !SqliteInventoryStore.QueueMail(db,tx,owner,character,request,"虎虎新春集图章",mail,unix,checked(unix+30L*86400),"虎虎新春集图章奖励"))throw new InvalidDataException("Stamp mail unavailable");
            }
            P("$pr",key);P("$item",reward.Item);P("$n",reward.Quantity);P("$stamps",reward.Stamps);P("$request",request.ToString("N"));
            if(Update("INSERT INTO stamp_tour_prize VALUES($a,$e,$pr,$c,$item,$n,$stamps,$request,$now)")!=1)throw new InvalidDataException("Stamp prize conflict");
            Outcome(reward.Item!=0?"礼包已发信":"追加图章已领取",StampTourActionStatus.Applied);
        }
        if(operation!=null && operation.Kind!="view")
        {
            var m=definitions.SingleOrDefault(x=>x.Group==operation.Group && x.Id==operation.Mission);
            if(operation.Edition!=edition)Outcome("期次已变更",StampTourActionStatus.WrongEdition);
            else if(operation.Kind is "claim" or "stamp")
            {
                if(m==null)Outcome("任务不存在",StampTourActionStatus.InvalidMission);
                else if(Claimed(m.Key))Outcome("已领取",StampTourActionStatus.Replayed);
                else if(operation.Kind=="stamp" && m.Group==3)Outcome("追加任务不可补章",StampTourActionStatus.InvalidOperation);
                else if(operation.Kind=="stamp" && Balance()<1)Outcome("图章不足",StampTourActionStatus.NoStamps);
                else if(operation.Kind=="claim" && Progress(m)<m.Goal)Outcome("进度不足",StampTourActionStatus.NotEligible);
                else
                {
                    if(operation.Kind=="stamp")
                    {
                        P("$m",m!.Key);P("$n",m.Goal);
                        Update("INSERT INTO stamp_tour_spend VALUES($a,$e,$m,$c,1,$now)");
                        Update("INSERT INTO stamp_tour_progress VALUES($a,$e,$m,$n) ON CONFLICT(account_id,edition,mission) DO UPDATE SET progress=$n");
                    }
                    Grant(m!.Key,m.Prize);
                }
            }
            else if(operation.Kind=="group")
            {
                var g=groups.SingleOrDefault(x=>x.Group==operation.Group);P("$g",operation.Group);
                if(g==null || g.Buffs.Count==0)Outcome("组奖励不存在",StampTourActionStatus.InvalidMission);
                else if(Scalar("SELECT count(*) FROM stamp_tour_group WHERE account_id=$a AND edition=$e AND group_id=$g")!=0)Outcome("已领取",StampTourActionStatus.Replayed);
                else if(!definitions.Where(x=>x.Group==g.Group).All(x=>Claimed(x.Key)))Outcome("进度不足",StampTourActionStatus.NotEligible);
                else
                {
                    Update("INSERT INTO stamp_tour_group VALUES($a,$e,$g,$c,$now)");
                    foreach(int buff in g.Buffs){P("$buff",buff);Update("INSERT INTO stamp_tour_buff VALUES($a,$e,$buff,$g)");}
                    Outcome("组奖励已生效",StampTourActionStatus.Applied);
                }
            }
            else if(operation.Kind=="final")
            {
                if(Claimed(100))Outcome("已领取",StampTourActionStatus.Replayed);
                else if(Scalar("SELECT count(*) FROM stamp_tour_group WHERE account_id=$a AND edition=$e AND group_id IN(0,1,2)")!=3)Outcome("进度不足",StampTourActionStatus.NotEligible);
                else Grant(100,new(1,490024939,1,0));
            }
            else Outcome("操作无效",StampTourActionStatus.InvalidOperation);
        }
        bool gift=Claimed(0),extra=Claimed(32),complete=Claimed(100);int balance=Balance();
        if(balance<0)throw new InvalidDataException("Stamp balance invalid");
        var progress=definitions.Select(m=>new StampTourProgress(m.Group,m.Id,m.Type,Progress(m),m.Goal,Claimed(m.Key))).ToArray();
        var claimedGroups=new List<int>();q.CommandText="SELECT group_id FROM stamp_tour_group WHERE account_id=$a AND edition=$e ORDER BY group_id";
        using(var reader=q.ExecuteReader()){while(reader.Read())claimedGroups.Add(reader.GetInt32(0));}
        var buffs=new List<int>();q.CommandText="SELECT buff FROM stamp_tour_buff WHERE account_id=$a AND edition=$e ORDER BY buff";
        using(var reader=q.ExecuteReader()){while(reader.Read())buffs.Add(reader.GetInt32(0));}
        check();tx.Commit();return new(new(edition,visits,balance,gift,extra,outcome),progress,claimedGroups,complete,buffs){ActionStatus=actionStatus};
    }
}
