#nullable enable
using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// No independent currency: this receipt and bag mutation share the room-fatigue transaction.
public sealed record EndkeeperAdmission(uint Dungeon, int Level, uint Item, int Cost, int FreeAfter, short FirstSlot, short LastSlot)
{
    public System.Collections.Generic.IReadOnlyList<uint> OmenPool {get;init;} = Array.Empty<uint>();
}
public sealed record EndkeeperLedger(int Entries, int Clears, int PaidClears, int FreeEntries, int Spent);

public sealed class SqliteEndkeeperAdmission(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db, SqliteTransaction tx, bool create)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        if(create)
        {
            q.CommandText="""
                CREATE TABLE endkeeper_admission(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    run_id TEXT NOT NULL CHECK(length(run_id) BETWEEN 1 AND 64),
                    dungeon_id INTEGER NOT NULL CHECK(dungeon_id IN (100005014,400002341)),
                    item_id INTEGER NOT NULL CHECK(item_id=10362429),
                    nominal INTEGER NOT NULL CHECK(nominal>0),
                    charged INTEGER NOT NULL CHECK(charged=0 OR charged=nominal),
                    free_after INTEGER NOT NULL CHECK(free_after>0),
                    PRIMARY KEY(character_id,run_id));
                CREATE INDEX ix_endkeeper_dungeon ON endkeeper_admission(character_id,dungeon_id);
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText="SELECT character_id,run_id,dungeon_id,item_id,nominal,charged,free_after FROM endkeeper_admission LIMIT 0";
        using var reader=q.ExecuteReader();
        if(reader.FieldCount!=7)throw new InvalidDataException("Invalid Endkeeper admission schema");
    }

    public EndkeeperLedger? Read(long account,long character,uint dungeon)
    {
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:true);
        return Ledger(db,tx,account,character,dungeon);
    }

    // A clear is earned only by the existing settlement transaction, never by entering or abandoning.
    private static EndkeeperLedger? Ledger(SqliteConnection db,SqliteTransaction tx,long account,long character,uint dungeon)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            SELECT count(a.run_id), count(d.run_id), sum(CASE WHEN d.run_id IS NOT NULL AND a.charged>0 THEN 1 ELSE 0 END),
                   sum(CASE WHEN a.charged=0 THEN 1 ELSE 0 END),coalesce(sum(a.charged),0)
            FROM character c LEFT JOIN endkeeper_admission a ON a.character_id=c.character_id AND a.dungeon_id=$d
            LEFT JOIN character_dungeon_run d ON d.character_id=a.character_id AND d.run_id=a.run_id AND d.dungeon_id=a.dungeon_id
            WHERE c.character_id=$c AND c.account_id=$a GROUP BY c.character_id
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$d",dungeon);
        using var r=q.ExecuteReader();return r.Read()?new(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),r.GetInt32(4)):null;
    }

    internal static bool Apply(SqliteConnection db,SqliteTransaction tx,long account,long character,string run,EndkeeperAdmission rule,bool replay)
    {
        if(!Guid.TryParseExact(run,"N",out _) || rule.Dungeon is not (100005014u or 400002341u) || rule.Level!=115 || rule.Item!=10362429 ||
           rule.Cost!=(rule.Dungeon==100005014u?49:98) || rule.FreeAfter!=30 || rule.FirstSlot<1 || rule.FirstSlot>rule.LastSlot) return false;
        using var q=db.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("$c",character);q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$r",run);
        q.Parameters.AddWithValue("$d",rule.Dungeon);q.Parameters.AddWithValue("$i",rule.Item);q.Parameters.AddWithValue("$n",rule.Cost);
        q.Parameters.AddWithValue("$f",rule.FreeAfter);q.Parameters.AddWithValue("$l",rule.Level);
        if(replay)
        {
            q.CommandText="SELECT 1 FROM endkeeper_admission JOIN character USING(character_id) WHERE account_id=$a AND character_id=$c AND run_id=$r AND dungeon_id=$d AND item_id=$i AND nominal=$n AND free_after=$f";
            return q.ExecuteScalar()!=null;
        }
        q.CommandText="SELECT 1 FROM character WHERE character_id=$c AND account_id=$a AND level>=$l AND tutorial_completed=1 AND NOT EXISTS(SELECT 1 FROM character_dungeon_run WHERE character_id=$c AND run_id=$r)";
        if(q.ExecuteScalar()==null)return false;
        var totals=Ledger(db,tx,account,character,rule.Dungeon);
        if(totals==null)return false;
        // [SERVER_POLICY] Each 30 paid clears earns one future material waiver per character and variant.
        int charge=totals.PaidClears/rule.FreeAfter>totals.FreeEntries?0:rule.Cost;
        if(charge>0 && !new SqliteWindowActivityStore.Session(db,tx,character).Consume(Enumerable.Repeat(rule.Item,charge).ToArray(),rule.FirstSlot,rule.LastSlot))return false;
        q.CommandText="INSERT INTO endkeeper_admission(character_id,run_id,dungeon_id,item_id,nominal,charged,free_after,omen_required) VALUES($c,$r,$d,$i,$n,$x,$f,1)";
        q.Parameters.AddWithValue("$x",charge);
        return q.ExecuteNonQuery()==1 && new SqliteWindowActivityStore.Session(db,tx,character).AdmitOmen(run,rule.Dungeon,rule.OmenPool);
    }
}
