#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record WeeklySpecialDraw(uint Recipe, IReadOnlyList<MailAttachment> Attachments);

public sealed partial class SqliteIndependentWeeklyStore
{
    // Called only from the first successful ordinary clear, on the same connection and write transaction.
    // The earned special reward, its limit, and the weekly event either all persist or all roll back.
    public void ProjectSpecial(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string run, uint dungeon, byte difficulty, int counter, int dailyLimit, int mission, int prerequisite,
        int level, MainMissionPeriod period, long unix, IReadOnlyDictionary<int,Weekly96Definition> definitions,
        Func<WeeklySpecialDraw> draw, Func<uint,uint,IReadOnlyList<MailAttachment>?> planner, Action freshness)
    {
        if(tx.Connection!=db || !Guid.TryParseExact(run,"N",out var id) || id==Guid.Empty || account<=0 || character<=0 ||
           dungeon==0 || counter<=0 || dailyLimit<=0 || prerequisite<=0 || !definitions.ContainsKey(mission) || period.Day<period.Week)
            throw new InvalidDataException("Weekly special projection identity");
        bool trace=mission==25;
        if((trace || dungeon==9650 || counter==9650) && !(trace && dungeon==9650 && counter==9650 && difficulty==1 &&
            dailyLimit==15 && level==100 && prerequisite==12167 && definitions[25] is {Target:15,RequiredCharacterQuest:12167}))
            throw new InvalidDataException("Unexpected direct weekly reward route");
        using var q=db.CreateCommand();q.Transaction=tx;
        void P(string key,object v)=>q.Parameters.AddWithValue(key,v);
        long Count(string sql){q.CommandText=sql;return Convert.ToInt64(q.ExecuteScalar());}
        if(Count("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='independent_weekly96_slot'")==0)return;
        P("$a",account);P("$c",character);P("$w",period.Week);P("$day",period.Day);P("$m",mission);P("$min",level);
        P("$r",run);P("$d",dungeon);P("$counter",counter);P("$diff",difficulty);P("$pre",prerequisite);P("$now",unix);
        if(Count("""
            SELECT count(*) FROM independent_weekly96_slot s JOIN character c USING(character_id,account_id)
            WHERE s.character_id=$c AND s.account_id=$a AND s.week=$w AND s.mission=$m AND c.level>=$min
            AND EXISTS (SELECT 1 FROM character_finished_quest WHERE character_id=$c AND quest_id=$pre)
            """)!=1)return;
        if(Count("SELECT count(*) FROM character_dungeon_run WHERE character_id=$c AND run_id=$r AND dungeon_id=$d")!=1)
            throw new InvalidDataException("Weekly special requires a settled run");
        q.CommandText="""
            CREATE TABLE IF NOT EXISTS independent_weekly96_special(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                run_id TEXT NOT NULL,week INTEGER NOT NULL,day INTEGER NOT NULL,mission INTEGER NOT NULL,
                dungeon INTEGER NOT NULL,difficulty INTEGER NOT NULL,counter INTEGER NOT NULL,
                recipe INTEGER NOT NULL,request_id TEXT NOT NULL UNIQUE,attachments INTEGER NOT NULL CHECK(attachments>0),
                created_at INTEGER NOT NULL,PRIMARY KEY(character_id,run_id));
            CREATE INDEX IF NOT EXISTS ix_w96_special_day ON independent_weekly96_special(character_id,day,counter);
            """;q.ExecuteNonQuery();
        if(Count("SELECT count(*) FROM independent_weekly96_special WHERE character_id=$c AND run_id=$r")!=0)return;
        if(trace)
        {
            if(Count("SELECT count(*) FROM independent_weekly96_slot WHERE character_id=$c AND week=$w AND mission=25 AND claimed=0 AND progress<target AND target=15")!=1 ||
               Count("SELECT count(*) FROM independent_weekly96_special WHERE character_id=$c AND week=$w AND counter=$counter")>=dailyLimit)return;
        }
        else if(Count("SELECT count(*) FROM independent_weekly96_special WHERE character_id=$c AND day=$day AND counter=$counter")>=dailyLimit)return;
        freshness();var award=draw();var mail=award.Attachments;
        if(trace ? award.Recipe!=0 || mail is not [{Item:10312874,Quantity:1}] : award.Recipe==0)
            throw new InvalidDataException("Weekly special reward source mismatch");
        if(mail.Count is <1 or >100 || mail.Any(x=>x.Item==0 || x.Quantity==0 || x.TokenAmount!=0))
            throw new InvalidDataException("Weekly special reward is empty");
        // A full inbox must not eat the grant or the ordinary clear. No mail means no weekly credit.
        if(Count("SELECT count(*) FROM character_mail WHERE character_id=$c AND status=0 AND expires_at>$now")+mail.Count>100)return;
        string key="weekly96-special:"+run;
        string identity=FormattableString.Invariant($"{key}:{account}:{character}:{period.Week}:{period.Day}:{mission}:{counter}:{dungeon}:{difficulty}:{award.Recipe}");
        byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes(identity));var request=new Guid(hash.AsSpan(0,16));
        if(!SqliteInventoryStore.QueueMail(db,tx,account,character,request,"地下城特殊奖励",mail,unix,checked(unix+30L*86400),"单机兼容：独立周任务特殊奖励"))
            throw new InvalidDataException("Weekly special mail unavailable");
        P("$recipe",award.Recipe);P("$request",request.ToString("N"));P("$n",mail.Count);
        q.CommandText="""
            INSERT INTO independent_weekly96_special(account_id,character_id,run_id,week,day,mission,dungeon,difficulty,counter,recipe,request_id,attachments,created_at)
            VALUES($a,$c,$r,$w,$day,$m,$d,$diff,$counter,$recipe,$request,$n,$now)
            """;
        if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("Weekly special receipt missing");
        var fact=new Weekly96Fact(key,Convert.ToHexString(hash),new Dictionary<int,int>{{mission,1}});
        var view=Run(account,character,period.Week,unix,level,definitions,null,0,fact,planner,freshness,db,tx);
        if(!view.Enabled || view.Slots.Count(s=>s.Mission==mission)!=1)throw new InvalidDataException("Weekly assignment changed");
    }
}
