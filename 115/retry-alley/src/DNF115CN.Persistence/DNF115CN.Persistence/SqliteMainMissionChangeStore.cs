#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record MainMissionChangeResult(bool Applied,int Previous,int Mission,int Changes,uint Gold,int Cost);

public sealed partial class SqliteMainMissionStore
{
    // [SERVER_POLICY V5-MM-2] A private local request chooses an eligible authored replacement.
    // The identity, current binding, fee, single-slot replacement and receipt commit together.
    public MainMissionChangeResult Change(long account,long character,MainMissionPeriod period,long nowMs,
        int minimumLevel,int cycle,int position,int target,string key,int freeChanges,Func<int,int> price,
        Func<int,int,int,bool> eligible,Action ensureCurrent)
    {
        if(account<=0 || character<=0 || minimumLevel<=0 || cycle is <0 or >1 || position is <0 or >3 || target<0 ||
            freeChanges<0 || string.IsNullOrWhiteSpace(key) || key.Length>384 || nowMs<0)
            throw new ArgumentException("Invalid mission change request");
        ArgumentNullException.ThrowIfNull(price);ArgumentNullException.ThrowIfNull(eligible);
        ensureCurrent();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);CheckSchema(db,tx);
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$a",account);cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$day",period.Day);cmd.Parameters.AddWithValue("$cycle",cycle);
        cmd.Parameters.AddWithValue("$period",cycle==0?period.Day:period.Week);cmd.Parameters.AddWithValue("$position",position);
        cmd.Parameters.AddWithValue("$target",target);cmd.Parameters.AddWithValue("$key",key);
        cmd.CommandText="SELECT c.level FROM character c JOIN main_mission_binding b ON b.account_id=c.account_id AND b.character_id=c.character_id WHERE c.account_id=$a AND c.character_id=$c AND b.day=$day";
        int level=Convert.ToInt32(cmd.ExecuteScalar()??throw new InvalidDataException("A current mission binding is required"));
        if(level<minimumLevel)throw new InvalidDataException("Mission owner level is insufficient");
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS main_mission_change_receipt(
              account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,day INTEGER NOT NULL,request_key TEXT NOT NULL,
              cycle INTEGER NOT NULL,period INTEGER NOT NULL,position INTEGER NOT NULL,previous INTEGER NOT NULL,
              mission INTEGER NOT NULL,changes INTEGER NOT NULL,gold INTEGER NOT NULL,cost INTEGER NOT NULL,recorded_at INTEGER NOT NULL,
              PRIMARY KEY(account_id,character_id,day,request_key),
              FOREIGN KEY(account_id,character_id,day) REFERENCES main_mission_binding(account_id,character_id,day));
            """;cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT cycle,position,mission,previous,changes,gold,cost,period FROM main_mission_change_receipt WHERE account_id=$a AND character_id=$c AND day=$day AND request_key=$key";
        MainMissionChangeResult? prior=null;
        using(var rd=cmd.ExecuteReader())if(rd.Read())
        {
            if(rd.GetInt32(0)!=cycle || rd.GetInt32(1)!=position || rd.GetInt32(2)!=target || rd.GetInt32(7)!=(cycle==0?period.Day:period.Week))
                throw new InvalidDataException("Mission change key was reused with different content");
            prior=new(false,rd.GetInt32(3),target,rd.GetInt32(4),checked((uint)rd.GetInt64(5)),rd.GetInt32(6));
        }
        if(prior!=null){ensureCurrent();tx.Commit();return prior;}
        cmd.CommandText="SELECT s.mission,s.completed,s.claimed,p.changes,COALESCE(w.gold,0) FROM main_mission_slot s JOIN main_mission_page p USING(account_id,character_id,cycle,period) LEFT JOIN character_wallet w ON w.character_id=s.character_id WHERE s.account_id=$a AND s.character_id=$c AND s.cycle=$cycle AND s.period=$period AND s.position=$position";
        int previous,changes;uint gold;
        using(var rd=cmd.ExecuteReader())
        {
            if(!rd.Read())throw new InvalidDataException("Mission slot was not found");
            previous=rd.GetInt32(0);changes=rd.GetInt32(3);gold=checked((uint)rd.GetInt64(4));
            if(rd.GetBoolean(1)||rd.GetBoolean(2))throw new InvalidDataException("A completed mission cannot be changed");
        }
        if(previous==target || !eligible(level,previous,target))throw new InvalidDataException("Replacement mission is not eligible for this slot");
        cmd.CommandText="SELECT COUNT(*) FROM main_mission_slot WHERE account_id=$a AND character_id=$c AND cycle=$cycle AND period=$period AND mission=$target";
        if(Convert.ToInt32(cmd.ExecuteScalar())!=0)throw new InvalidDataException("Replacement mission is already assigned");
        int cost=changes<freeChanges?0:price(checked(changes-freeChanges+1));
        if(cost<0 || gold<(uint)cost)throw new InvalidDataException("Insufficient mission change gold");
        if(cost>0)
        {
            cmd.Parameters.AddWithValue("$cost",cost);
            cmd.CommandText="UPDATE character_wallet SET gold=gold-$cost WHERE character_id=$c AND gold>=$cost AND EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
            if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission change wallet changed");
        }
        cmd.CommandText="UPDATE main_mission_slot SET mission=$target,progress=0,secondary=0,completed=0,claimed=0 WHERE account_id=$a AND character_id=$c AND cycle=$cycle AND period=$period AND position=$position AND completed=0 AND claimed=0";
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission change owner changed");
        cmd.CommandText="UPDATE main_mission_page SET changes=changes+1 WHERE account_id=$a AND character_id=$c AND cycle=$cycle AND period=$period";
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("Mission change page was not found");
        cmd.Parameters.Clear();
        cmd.CommandText="INSERT INTO main_mission_change_receipt VALUES($a,$c,$day,$key,$cycle,$period,$position,$previous,$target,$changes,$gold,$cost,$now)";
        foreach(var pair in new (string,object)[]{("$a",account),("$c",character),("$day",period.Day),("$key",key),("$cycle",cycle),("$period",cycle==0?period.Day:period.Week),("$position",position),("$previous",previous),("$target",target),("$changes",checked(changes+1)),("$gold",(long)gold-cost),("$cost",cost),("$now",nowMs)})cmd.Parameters.AddWithValue(pair.Item1,pair.Item2);
        cmd.ExecuteNonQuery();ensureCurrent();tx.Commit();return new(true,previous,target,checked(changes+1),checked(gold-(uint)cost),cost);
    }
}