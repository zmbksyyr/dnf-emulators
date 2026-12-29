#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record MainMissionSignal(string Key, string Kind, int Amount=1, uint Dungeon=0,
    int MonsterRank=-1, int Difficulty=-1, int PartySize=1, bool Proper=false, bool Higher=false)
{
    // Missing or malformed ratings do not count. Keep old fingerprints unchanged when absent.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte? ClearGrade { get; init; }
}
public sealed record MainMissionDelta(int Primary, int Secondary, int Target, int SecondaryTarget=0, bool Limit=false);
public sealed record MainMissionProgressResult(bool Applied, int Changed, int Completed);
public sealed record MainMissionLimitEntitlement(int Item,int Quantity);

public sealed partial class SqliteMainMissionStore
{
    private Func<long,long,string,int,int,long,(ActivityStateGrant? Event, ActivityStateGrant? Pass)>? completionActivity;

    public void AttachActivityCompletion(Func<long,long,string,int,int,long,ActivityStateGrant?> builder)
        => AttachActivityCompletion(builder, null);

    public void AttachActivityCompletion(Func<long,long,string,int,int,long,ActivityStateGrant?> builder,
        Func<long,long,string,int,int,long,ActivityStateGrant?>? pass)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (completionActivity != null) throw new InvalidOperationException("Duplicate mission completion activity registration");
        completionActivity = (account, character, key, daily, weekly, at) =>
            (builder(account, character, key, daily, weekly, at),
             daily == 0 ? null : pass?.Invoke(account, character, key, daily, weekly, at));
    }

    // An authoritative committed business event supplies the key. No packet or command may submit progress amounts.
    public MainMissionProgressResult Record(long account,long character,MainMissionPeriod period,long nowMs,
        int minimumLevel,MainMissionSignal signal,Func<int,int,MainMissionSignal,MainMissionDelta> evaluate,Action ensureCurrent,
        MainMissionLimitEntitlement? limitBonus=null,MainMissionWarp? warp=null)
    {
        ensureCurrent();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);
        var receipt=RecordInTransaction(db,tx,account,character,period,nowMs,minimumLevel,signal,evaluate,ensureCurrent,limitBonus,warp,completionActivity);
        tx.Commit();return receipt;
    }

    private static MainMissionProgressResult RecordInTransaction(SqliteConnection db,SqliteTransaction tx,long account,long character,
        MainMissionPeriod period,long nowMs,int minimumLevel,MainMissionSignal signal,Func<int,int,MainMissionSignal,MainMissionDelta> evaluate,
        Action ensureCurrent,MainMissionLimitEntitlement? limitBonus=null,MainMissionWarp? warp=null,
        Func<long,long,string,int,int,long,(ActivityStateGrant? Event, ActivityStateGrant? Pass)>? completionActivity=null)
    {
        ArgumentNullException.ThrowIfNull(signal);ArgumentNullException.ThrowIfNull(evaluate);
        if(account<=0 || character<=0 || period.Day<=0 || period.Week<=0 || nowMs<0 || minimumLevel<=0 ||
            string.IsNullOrWhiteSpace(signal.Key) || signal.Key.Length>384 || signal.Key.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(signal.Kind) || signal.Kind.Length>64 || signal.Amount<=0 || signal.Amount>1000000)
            throw new ArgumentException("Invalid mission business signal");
        if(signal.Kind is "clear limit bonus" or "clear limit mission" or "clear daily mission" or "use refresh point" ||
           limitBonus is { Item: <= 0 } or { Quantity: <= 0 })
            throw new InvalidDataException("Daily completion facts must be derived from persisted slots");
        if((signal.Kind=="use warp gate")!=(warp!=null) || (warp!=null && signal.Amount!=1))
            throw new InvalidDataException("World warp requires a single committed movement");
        CheckSchema(db,tx);using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$day",period.Day);cmd.Parameters.AddWithValue("$week",period.Week);
        cmd.Parameters.AddWithValue("$minimum",minimumLevel);
        cmd.CommandText="SELECT COUNT(*) FROM character c JOIN main_mission_binding b ON b.account_id=c.account_id AND b.character_id=c.character_id WHERE c.account_id=$a AND c.character_id=$c AND b.day=$day AND c.level >= $minimum";
        if(Convert.ToInt32(cmd.ExecuteScalar())!=1){ensureCurrent();return new(false,0,0);}
        // Lazy creation keeps databases without a bound participant free of event writes.
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS main_mission_event(
              account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,day INTEGER NOT NULL,event_key TEXT NOT NULL,
              fingerprint BLOB NOT NULL,recorded_at INTEGER NOT NULL,
              PRIMARY KEY(account_id,character_id,day,event_key),
              FOREIGN KEY(account_id,character_id,day) REFERENCES main_mission_binding(account_id,character_id,day));
            """;cmd.ExecuteNonQuery();
        string canonical=warp==null ? System.Text.Json.JsonSerializer.Serialize(signal)
            : System.Text.Json.JsonSerializer.Serialize(new{signal,warp.Point,warp.Destination});
        byte[] fingerprint=SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        cmd.Parameters.AddWithValue("$key",signal.Key);cmd.Parameters.AddWithValue("$fingerprint",fingerprint);
        cmd.Parameters.AddWithValue("$now",nowMs);
        cmd.CommandText="SELECT fingerprint FROM main_mission_event WHERE account_id=$a AND character_id=$c AND day=$day AND event_key=$key";
        if(cmd.ExecuteScalar() is byte[] existing)
        {
            if(!existing.AsSpan().SequenceEqual(fingerprint))throw new InvalidDataException("Mission business event key was reused");
            ensureCurrent();return new(false,0,0);
        }
        cmd.CommandText="""
            SELECT cycle,period,position,mission,progress,secondary,completed FROM main_mission_slot
            WHERE account_id=$a AND character_id=$c AND ((cycle=0 AND period=$day) OR (cycle=1 AND period=$week))
            ORDER BY cycle,position;
            """;
        if(warp!=null)MoveToWarpPoint(db,tx,account,character,warp);
        var slots=new List<(int Cycle,int Period,int Position,int Mission,int Primary,int Secondary,bool Complete)>();
        using(var rd=cmd.ExecuteReader())while(rd.Read())slots.Add((rd.GetInt32(0),rd.GetInt32(1),rd.GetInt32(2),rd.GetInt32(3),rd.GetInt32(4),rd.GetInt32(5),rd.GetBoolean(6)));
        if(slots.Count!=8)throw new InvalidDataException("Incomplete current mission pages");
        int changed=0,completed=0,dailyCompleted=0,limitCompleted=0,bonusEarned=0;
        foreach(var s in slots)
        {
            var d=evaluate(s.Cycle,s.Mission,signal);
            if(s.Cycle==1)
            {
                foreach(var (kind,amount) in new[]{("clear daily mission",dailyCompleted),("clear limit mission",limitCompleted),("clear limit bonus",bonusEarned)})
                {
                    if(amount==0)continue;
                    var derived=evaluate(s.Cycle,s.Mission,new MainMissionSignal(signal.Key,kind,amount));
                    d=d with{Primary=checked(d.Primary+derived.Primary),Secondary=checked(d.Secondary+derived.Secondary)};
                }
            }
            if(d.Primary<0 || d.Secondary<0 || d.Target<=0 || d.SecondaryTarget<0 || (d.SecondaryTarget==0 && d.Secondary!=0))throw new InvalidDataException("Invalid mission event delta");
            if(s.Primary>d.Target || s.Secondary>d.SecondaryTarget)throw new InvalidDataException("Invalid stored mission progress");
            if(s.Complete)continue;
            int primary=(int)Math.Min(d.Target,(long)s.Primary+d.Primary);
            int secondary=(int)Math.Min(d.SecondaryTarget,(long)s.Secondary+d.Secondary);
            // [SERVER_POLICY V5-MM-1] Limit alternatives complete when either authored bar reaches its target.
            bool done=primary==d.Target || (d.SecondaryTarget>0 && secondary==d.SecondaryTarget);
            if(primary==s.Primary && secondary==s.Secondary && !done)continue;
            using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE main_mission_slot SET progress=$p,secondary=$s,completed=$done WHERE account_id=$a AND character_id=$c AND cycle=$cycle AND period=$period AND position=$position AND mission=$mission AND completed=0";
            update.Parameters.AddWithValue("$p",primary);update.Parameters.AddWithValue("$s",secondary);update.Parameters.AddWithValue("$done",done?1:0);
            update.Parameters.AddWithValue("$a",account);update.Parameters.AddWithValue("$c",character);update.Parameters.AddWithValue("$cycle",s.Cycle);
            update.Parameters.AddWithValue("$period",s.Period);update.Parameters.AddWithValue("$position",s.Position);update.Parameters.AddWithValue("$mission",s.Mission);
            if(update.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission owner changed");
            changed++;
            if(!done)continue;
            completed++;
            if(s.Cycle!=0)continue;
            dailyCompleted++;
            if(!d.Limit)continue;
            limitCompleted++;
            if(limitBonus==null)continue;
            // [SERVER_POLICY V5-MM-5] The first daily Limit completion on an eligible
            // game day earns one claimable bonus. Award delivery belongs to the claim
            // transaction. Never count a tab view or a retry as a completion.
            if(s.Position!=3 || bonusEarned!=0)throw new InvalidDataException("Invalid daily limit slot");
            using var earn=db.CreateCommand();earn.Transaction=tx;
            earn.CommandText="""
                CREATE TABLE IF NOT EXISTS main_mission_limit_bonus(
                  account_id INTEGER NOT NULL, character_id INTEGER NOT NULL, day INTEGER NOT NULL,
                  cycle INTEGER NOT NULL DEFAULT 0 CHECK(cycle=0), position INTEGER NOT NULL CHECK(position=3),
                  mission INTEGER NOT NULL, item_id INTEGER NOT NULL CHECK(item_id>0),
                  quantity INTEGER NOT NULL CHECK(quantity>0), earned_at INTEGER NOT NULL,
                  claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN (0,1)),
                  PRIMARY KEY(account_id,character_id,day),
                  FOREIGN KEY(account_id,character_id,cycle,day,position)
                    REFERENCES main_mission_slot(account_id,character_id,cycle,period,position) ON DELETE CASCADE);
                INSERT INTO main_mission_limit_bonus(account_id,character_id,day,position,mission,item_id,quantity,earned_at)
                VALUES($a,$c,$day,$pos,$mission,$item,$qty,$at);
                """;
            earn.Parameters.AddWithValue("$a",account);earn.Parameters.AddWithValue("$c",character);
            earn.Parameters.AddWithValue("$day",period.Day);earn.Parameters.AddWithValue("$pos",s.Position);
            earn.Parameters.AddWithValue("$mission",s.Mission);earn.Parameters.AddWithValue("$item",limitBonus.Item);
            earn.Parameters.AddWithValue("$qty",limitBonus.Quantity);earn.Parameters.AddWithValue("$at",nowMs);
            earn.ExecuteNonQuery();bonusEarned++;

        }
        cmd.CommandText="INSERT INTO main_mission_event(account_id,character_id,day,event_key,fingerprint,recorded_at) VALUES($a,$c,$day,$key,$fingerprint,$now)";
        cmd.ExecuteNonQuery();
        if (completed > 0 && completionActivity is not null)
        {
            var (activity, pass) = completionActivity(account,character,signal.Key,dailyCompleted,completed-dailyCompleted,nowMs);
            if (activity != null && !SqliteActivityEventStore.Apply(db,tx,account,activity,nowMs / 1000))
                throw new InvalidDataException("Mission completion activity could not be committed");
            if (pass != null && (activity?.Event == pass.Event || !SqliteActivityEventStore.Apply(db,tx,account,pass,nowMs / 1000)))
                throw new InvalidDataException("Daily pass completion could not be committed");
        }
        ensureCurrent();return new(true,changed,completed);
    }
}