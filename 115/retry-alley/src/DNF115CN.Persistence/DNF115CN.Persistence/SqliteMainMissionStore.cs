#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum MainMissionAction { View, ConfirmBinding, CancelBinding, ViewRoster }
public enum MainMissionAccess { Unbound, Bound, LevelRequired, BindingLimit }
public sealed record MainMissionPeriod(int Day, int Week);
public sealed record MainMissionAssignment(int[] Daily, int[] Weekly);
public sealed record MainMissionSlot(int Position, int Mission, int Progress, int Secondary, bool Completed, bool Claimed);
public sealed record MainMissionPage(int Period, int Points, int Changes, bool AccumulatedClaimed, IReadOnlyList<MainMissionSlot> Slots);
public sealed record MainMissionSeat(int Position,long Character,string Name,int Level,int DailyPoints,
    int Completed,int Claimed,bool AccumulatedClaimed);
public sealed record MainMissionSnapshot(MainMissionAccess Access, int Level, int BindingCount, int? BindingSlot,
    MainMissionPeriod Period, MainMissionPage? Daily, MainMissionPage? Weekly)
{
    public int RestAvailable { get; init; }
    public IReadOnlyList<MainMissionSeat> Roster { get; init; } = Array.Empty<MainMissionSeat>();
}

/// <summary>Only an explicit confirmation acquires a binding. A view never creates or rotates progress.</summary>
public sealed partial class SqliteMainMissionStore(SqliteConnectionFactory factory)
{
    // [SERVER_POLICY] daily binding roster, with independent character-week progress.
    public const int RosterLimit = 5;
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS main_mission_binding(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          day INTEGER NOT NULL CHECK(day>0), seat INTEGER NOT NULL CHECK(seat BETWEEN 0 AND 4),
          bound_at INTEGER NOT NULL CHECK(bound_at>=0), PRIMARY KEY(account_id,day,seat),
          UNIQUE(account_id,day,character_id));
        CREATE TABLE IF NOT EXISTS main_mission_page(
          account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
          character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
          cycle INTEGER NOT NULL CHECK(cycle IN (0,1)), period INTEGER NOT NULL CHECK(period>0),
          points INTEGER NOT NULL DEFAULT 0 CHECK(points>=0), changes INTEGER NOT NULL DEFAULT 0 CHECK(changes>=0),
          accumulated_claimed INTEGER NOT NULL DEFAULT 0 CHECK(accumulated_claimed IN (0,1)),
          PRIMARY KEY(account_id,character_id,cycle,period));
        CREATE TABLE IF NOT EXISTS main_mission_slot(
          account_id INTEGER NOT NULL, character_id INTEGER NOT NULL, cycle INTEGER NOT NULL, period INTEGER NOT NULL,
          position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 3), mission INTEGER NOT NULL CHECK(mission>=0),
          progress INTEGER NOT NULL DEFAULT 0 CHECK(progress>=0), secondary INTEGER NOT NULL DEFAULT 0 CHECK(secondary>=0),
          completed INTEGER NOT NULL DEFAULT 0 CHECK(completed IN (0,1)),
          claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN (0,1) AND claimed<=completed),
          PRIMARY KEY(account_id,character_id,cycle,period,position), UNIQUE(account_id,character_id,cycle,period,mission),
          FOREIGN KEY(account_id,character_id,cycle,period) REFERENCES main_mission_page(account_id,character_id,cycle,period) ON DELETE CASCADE);
        """;

    internal static void CheckSchema(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT (SELECT COUNT(*) FROM pragma_table_info('main_mission_binding') WHERE name IN ('account_id','character_id','day','seat','bound_at'))
                 + (SELECT COUNT(*) FROM pragma_table_info('main_mission_page') WHERE name IN ('account_id','character_id','cycle','period','points','changes','accumulated_claimed'))
                 + (SELECT COUNT(*) FROM pragma_table_info('main_mission_slot') WHERE name IN ('account_id','character_id','cycle','period','position','mission','progress','secondary','completed','claimed'));
            """;
        if (Convert.ToInt32(cmd.ExecuteScalar()) != 22)
            throw new InvalidDataException("Incomplete V108 main mission schema");
    }

    public MainMissionSnapshot Open(long account, long character, MainMissionAction action, MainMissionPeriod period,
        long nowMs, int minimumLevel, Func<int, MainMissionAssignment> assign, Action ensureCurrent)
        => Open(account,character,action,period,nowMs,minimumLevel,assign,ensureCurrent,static snapshot=>snapshot);

    // Validate the actual panel (including a carried-over week) while the write is reversible.
    public T Open<T>(long account, long character, MainMissionAction action, MainMissionPeriod period,
        long nowMs, int minimumLevel, Func<int, MainMissionAssignment> assign, Action ensureCurrent,
        Func<MainMissionSnapshot,T> project,MainMissionRestRules? restRules=null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (account<=0 || character<=0 || nowMs<0 || minimumLevel<=0 || period.Day<=0 || period.Week<=0 || !Enum.IsDefined(action))
            throw new ArgumentException("Invalid main mission request");
        ensureCurrent();
        using var db = factory.Open();
        bool confirm = action == MainMissionAction.ConfirmBinding;
        using var tx = db.BeginTransaction(deferred: !confirm);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a",account);
        cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$day",period.Day);
        cmd.CommandText = "SELECT level FROM character WHERE account_id=$a AND character_id=$c";
        int level = Convert.ToInt32(cmd.ExecuteScalar() ?? throw new InvalidDataException("Main mission owner mismatch"));
        int? seat = null;
        var taken = new HashSet<int>();
        cmd.CommandText = "SELECT seat,character_id FROM main_mission_binding WHERE account_id=$a AND day=$day";
        using (var rd=cmd.ExecuteReader())
        {
            while (rd.Read())
            {
                int position=rd.GetInt32(0);
                if (position<0 || position>=RosterLimit || !taken.Add(position)) throw new InvalidDataException("Invalid binding roster");
                if (rd.GetInt64(1)==character) seat=position;
            }
        }
        T Finish(MainMissionAccess access, MainMissionPage? daily=null, MainMissionPage? weekly=null)
        {
            var snapshot=new MainMissionSnapshot(access,level,taken.Count,access==MainMissionAccess.Bound ? seat : null,period,daily,weekly);
            if (action == MainMissionAction.ViewRoster && access != MainMissionAccess.LevelRequired)
                snapshot=snapshot with { Roster=ReadRoster() };
            if(restRules!=null && access==MainMissionAccess.Bound)
                snapshot=snapshot with { RestAvailable=RestBalance(db,tx,account,character,period.Day,restRules) };
            T result=project(snapshot);
            ensureCurrent();
            tx.Commit();
            return result;
        }
        if (level<minimumLevel) return Finish(MainMissionAccess.LevelRequired);
        if (seat is null)
        {
            if (taken.Count>=RosterLimit) return Finish(MainMissionAccess.BindingLimit);
            if (!confirm) return Finish(MainMissionAccess.Unbound);
            MainMissionAssignment seed=assign(level);
            seat=Enumerable.Range(0,RosterLimit).First(i=>!taken.Contains(i));
            taken.Add(seat.Value);
            cmd.Parameters.AddWithValue("$seat",seat.Value);
            cmd.Parameters.AddWithValue("$stamp",nowMs);
            cmd.CommandText="INSERT INTO main_mission_binding(account_id,character_id,day,seat,bound_at) VALUES($a,$c,$day,$seat,$stamp)";
            cmd.ExecuteNonQuery();
            Seed(0,period.Day,seed.Daily);
            Seed(1,period.Week,seed.Weekly);
        }
        return Finish(MainMissionAccess.Bound,ReadPage(0,period.Day),ReadPage(1,period.Week));

        // Read only the selected account's current game day in this transaction.
        // Don't turn a missing owner, page or slot into a plausible empty seat.
        IReadOnlyList<MainMissionSeat> ReadRoster()
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$a",account);
            cmd.Parameters.AddWithValue("$day",period.Day);
            cmd.CommandText="""
                SELECT b.seat,c.character_id,c.name,c.level,p.points,p.accumulated_claimed,
                       count(s.position),sum(s.completed),sum(s.claimed)
                FROM main_mission_binding b
                JOIN character c ON c.account_id=b.account_id AND c.character_id=b.character_id
                JOIN main_mission_page p ON p.account_id=b.account_id AND p.character_id=b.character_id
                     AND p.cycle=0 AND p.period=b.day
                JOIN main_mission_slot s ON s.account_id=p.account_id AND s.character_id=p.character_id
                     AND s.cycle=p.cycle AND s.period=p.period
                WHERE b.account_id=$a AND b.day=$day
                GROUP BY b.seat,c.character_id,c.name,c.level,p.points,p.accumulated_claimed
                ORDER BY b.seat
                """;
            var rows=new List<MainMissionSeat>(taken.Count);
            using var rd=cmd.ExecuteReader();
            while(rd.Read())
            {
                if(rd.GetInt32(6)!=4 || !taken.Contains(rd.GetInt32(0)))
                    throw new InvalidDataException("Incomplete mission binding roster");
                rows.Add(new(rd.GetInt32(0),rd.GetInt64(1),rd.GetString(2),rd.GetInt32(3),rd.GetInt32(4),
                    rd.GetInt32(7),rd.GetInt32(8),rd.GetBoolean(5)));
            }
            if(rows.Count!=taken.Count) throw new InvalidDataException("Unresolved mission roster owner or day");
            return rows.AsReadOnly();
        }

        void Configure(int cycle,int key)
        {
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$a",account); cmd.Parameters.AddWithValue("$c",character);
            cmd.Parameters.AddWithValue("$cycle",cycle); cmd.Parameters.AddWithValue("$key",key);
        }
        void Seed(int cycle,int key,int[] indexes)
        {
            if(indexes.Length!=4 || indexes.Distinct().Count()!=4 || indexes.Any(i=>i<0))
                throw new InvalidDataException("Invalid main mission assignment");
            Configure(cycle,key);
            cmd.CommandText="INSERT INTO main_mission_page(account_id,character_id,cycle,period) VALUES($a,$c,$cycle,$key) ON CONFLICT(account_id,character_id,cycle,period) DO NOTHING";
            if(cmd.ExecuteNonQuery()==0) return; // Next day: keep the current week, including its progress.
            cmd.CommandText="INSERT INTO main_mission_slot(account_id,character_id,cycle,period,position,mission) VALUES($a,$c,$cycle,$key,$pos,$id)";
            var pos=cmd.Parameters.Add("$pos",SqliteType.Integer);
            var id=cmd.Parameters.Add("$id",SqliteType.Integer);
            for(int i=0;i<indexes.Length;i++) {pos.Value=i;id.Value=indexes[i];cmd.ExecuteNonQuery();}
        }
        MainMissionPage ReadPage(int cycle,int key)
        {
            Configure(cycle,key);
            cmd.CommandText="""
                SELECT p.points,p.changes,p.accumulated_claimed,s.position,s.mission,s.progress,s.secondary,s.completed,s.claimed
                FROM main_mission_page p JOIN main_mission_slot s USING(account_id,character_id,cycle,period)
                WHERE p.account_id=$a AND p.character_id=$c AND p.cycle=$cycle AND p.period=$key ORDER BY s.position
                """;
            using var rd=cmd.ExecuteReader();
            var slots=new List<MainMissionSlot>(4);
            int points=0,changes=0;bool claimed=false;
            while(rd.Read())
            {
                if(rd.GetInt32(3)!=slots.Count)throw new InvalidDataException("Invalid main mission position");
                points=rd.GetInt32(0);changes=rd.GetInt32(1);claimed=rd.GetBoolean(2);
                slots.Add(new(slots.Count,rd.GetInt32(4),rd.GetInt32(5),rd.GetInt32(6),rd.GetBoolean(7),rd.GetBoolean(8)));
            }
            if(slots.Count!=4) throw new InvalidDataException("Incomplete main mission page");
            return new(key,points,changes,claimed,slots);
        }
    }
}
