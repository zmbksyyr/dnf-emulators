#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record EndkeeperOmenBalance(int Held,int Settled,int Pending,long Ticket,uint Prize);
public delegate bool? EndkeeperOmenDelivery(SqliteWindowActivityStore.Session session,string key,uint item);

public sealed partial class SqliteWindowActivityStore
{
    internal static void MigrateOmen(SqliteConnection db,SqliteTransaction tx,bool create)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        if(create)
        {
            q.CommandText="""
                ALTER TABLE endkeeper_admission ADD COLUMN omen_required INTEGER NOT NULL DEFAULT 0 CHECK(omen_required IN (0,1));
                CREATE TABLE endkeeper_omen(
                  ticket INTEGER PRIMARY KEY AUTOINCREMENT,
                  character_id INTEGER NOT NULL,run_id TEXT NOT NULL,dungeon_id INTEGER NOT NULL CHECK(dungeon_id IN (100005014,400002341)),
                  at_entry INTEGER NOT NULL CHECK(at_entry BETWEEN 0 AND 4),
                  roll INTEGER NOT NULL CHECK(roll BETWEEN 0 AND 99),
                  candidate INTEGER NOT NULL CHECK(candidate IN (10417539,10417540,10417548,10417549,10416148)),
                  ordinal INTEGER,held_before INTEGER,held_after INTEGER,
                  award INTEGER NOT NULL DEFAULT 0 CHECK(award=0 OR award=candidate),
                  delivered INTEGER NOT NULL DEFAULT 0 CHECK(delivered=0 OR (delivered=1 AND award>0)),
                  UNIQUE(character_id,run_id),UNIQUE(character_id,dungeon_id,ordinal),
                  FOREIGN KEY(character_id,run_id) REFERENCES endkeeper_admission(character_id,run_id) ON DELETE CASCADE,
                  CHECK((ordinal IS NULL AND held_before IS NULL AND held_after IS NULL AND award=0) OR
                    (ordinal IS NOT NULL AND ordinal>0 AND held_before IS NOT NULL AND held_after IS NOT NULL AND
                     held_before BETWEEN 0 AND 4 AND held_after BETWEEN 0 AND 4 AND
                     ((award>0 AND held_before>0 AND held_after=0) OR
                      (award=0 AND held_before<4 AND held_after BETWEEN 1 AND 4 AND held_after IN (held_before,held_before+1)))))
                );
                CREATE INDEX ix_endkeeper_omen_pending ON endkeeper_omen(character_id,dungeon_id,ticket) WHERE award>0 AND delivered=0;
                """;
            q.ExecuteNonQuery();
        }
        q.CommandText="SELECT omen_required FROM endkeeper_admission LIMIT 0";
        using(var marker=q.ExecuteReader())if(marker.FieldCount!=1)throw new InvalidDataException("Missing omen admission marker");
        q.CommandText="SELECT ticket,character_id,run_id,dungeon_id,at_entry,roll,candidate,ordinal,held_before,held_after,award,delivered FROM endkeeper_omen LIMIT 0";
        using var r=q.ExecuteReader();if(r.FieldCount!=12)throw new InvalidDataException("Invalid Endkeeper omen schema");
    }

    public sealed partial class Session
    {
        public EndkeeperOmenBalance OmenBalance(uint dungeon)
        {
            if(dungeon is not (100005014u or 400002341u))throw new ArgumentOutOfRangeException(nameof(dungeon));
            int held=0,ordinal=0;
            using(var q=Query("SELECT held_after,ordinal FROM endkeeper_omen WHERE character_id=$c AND dungeon_id=$p0 AND ordinal IS NOT NULL ORDER BY ordinal DESC LIMIT 1",dungeon))
            using(var r=q.ExecuteReader())if(r.Read()){held=r.GetInt32(0);ordinal=r.GetInt32(1);}
            using var pending=Query("SELECT ticket,award,count(*) OVER() FROM endkeeper_omen WHERE character_id=$c AND dungeon_id=$p0 AND award>0 AND delivered=0 ORDER BY ticket LIMIT 1",dungeon);
            using var row=pending.ExecuteReader();
            return row.Read()?new(held,ordinal,row.GetInt32(2),row.GetInt64(0),checked((uint)row.GetInt64(1))):new(held,ordinal,0,0,0);
        }

        internal bool AdmitOmen(string run,uint dungeon,IReadOnlyList<uint> group)
        {
            if(!group.SequenceEqual(new uint[]{10417539,10417540,10417548,10417549,10416148}))return false;
            // Both draws are frozen with the paid/free room. A retry cannot re-roll a clear.
            var held=OmenBalance(dungeon).Held;
            return Change("INSERT INTO endkeeper_omen(character_id,run_id,dungeon_id,at_entry,roll,candidate) VALUES($c,$p0,$p1,$p2,$p3,$p4)",
                run,dungeon,held,RandomNumberGenerator.GetInt32(100),group[RandomNumberGenerator.GetInt32(group.Count)])==1;
        }

        // [SERVER_POLICY] First clear earns the first omen. At 1..3, award 10%, add 60%,
        // unchanged 30%. Four guarantees a reward per the current Chinese tooltip.
        public static (int Held,bool Award) OmenOutcome(int held,int roll)
        {
            if(held is <0 or >4 || roll is <0 or >99)throw new ArgumentOutOfRangeException();
            if(held==0)return (1,false);
            if(held==4 || roll<10)return (0,true);
            return (roll<70?held+1:held,false);
        }

        internal bool SettleOmen(string run,uint dungeon,EndkeeperOmenDelivery? deliver)
        {
            long ticket;int roll;uint item;
            using(var q=Query("""
                SELECT o.ticket,o.dungeon_id,o.roll,o.candidate,o.ordinal,a.dungeon_id,a.omen_required
                FROM endkeeper_admission a LEFT JOIN endkeeper_omen o USING(character_id,run_id)
                WHERE a.character_id=$c AND a.run_id=$p0
                """,run))
            using(var r=q.ExecuteReader())
            {
                // Do not consume a paid run under another dungeon, or clear without admission.
                if(!r.Read())return dungeon is not (100005014u or 400002341u);
                if(r.GetInt64(5)!=dungeon)return false;
                // Only receipts already present when migrating from V112 may lack a draw.
                if(r.GetInt32(6)==0)return r.IsDBNull(0);
                if(r.IsDBNull(0) || r.GetInt64(1)!=dungeon || !r.IsDBNull(4))return false;
                ticket=r.GetInt64(0);roll=r.GetInt32(2);item=checked((uint)r.GetInt64(3));
            }
            // Ordered by committed clears, never by admission. Two open runs cannot spend a guarantee twice.
            var prior=OmenBalance(dungeon);var result=OmenOutcome(prior.Held,roll);
            if(Change("""
                UPDATE endkeeper_omen SET ordinal=$p1,held_before=$p2,held_after=$p3,award=$p4
                WHERE character_id=$c AND ticket=$p0 AND ordinal IS NULL
                """,ticket,checked(prior.Settled+1),prior.Held,result.Held,result.Award?item:0u)!=1)return false;
            if(!result.Award || deliver==null)return true;
            // null means there was no placement plan. No partial mutation is allowed on a failed write.
            return ClaimOmen(ticket,deliver)!=false;
        }

        public bool? ClaimOmen(long ticket,EndkeeperOmenDelivery deliver)
        {
            if(ticket<=0)return false;
            uint prize;
            using(var q=Query("""
                SELECT o.award FROM endkeeper_omen o
                JOIN character_dungeon_run d USING(character_id,run_id,dungeon_id)
                JOIN endkeeper_admission a USING(character_id,run_id,dungeon_id)
                WHERE o.character_id=$c AND o.ticket=$p0 AND o.ordinal IS NOT NULL AND o.award>0 AND o.delivered=0
                """,ticket))
            using(var r=q.ExecuteReader())
            {
                if(!r.Read())return false;
                prize=checked((uint)r.GetInt64(0));
            }
            bool? sent=deliver(this,"endkeeper-omen:"+ticket,prize);
            if(sent!=true)return sent;
            return Change("UPDATE endkeeper_omen SET delivered=1 WHERE character_id=$c AND ticket=$p0 AND delivered=0 AND award=$p1",ticket,prize)==1;
        }
    }
}

public sealed partial class SqliteCharacterStore
{
    // A retained slot is created only by an actual +1 clear. Neither an admission,
    // a cancelled run nor a repeated clear can create an additional slot. Read both
    // variants in one snapshot; no secondary counter or reward write is needed.
    public IReadOnlyList<(uint Dungeon,uint[] Items)> ReadEndkeeperSlots(long account,long character,uint only=0)
    {
        if (only is not (0u or 100005014u or 400002341u)) throw new ArgumentOutOfRangeException(nameof(only));
        var snapshots=new List<(uint,uint[])>(2);
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:true);
        using var query=db.CreateCommand();query.Transaction=tx;
        query.CommandText="""
            SELECT o.held_before,o.held_after,o.candidate
            FROM endkeeper_omen o
            JOIN character c USING(character_id)
            JOIN character_dungeon_run d USING(character_id,run_id,dungeon_id)
            WHERE c.account_id=$account AND o.character_id=$character AND o.dungeon_id=$dungeon
              AND o.ordinal IS NOT NULL AND o.held_before<>o.held_after
            ORDER BY o.ordinal DESC LIMIT 4
            """;
        query.Parameters.AddWithValue("$account",account);query.Parameters.AddWithValue("$character",character);
        var variant=query.Parameters.Add("$dungeon",SqliteType.Integer);
        foreach(uint dungeon in new uint[]{100005014u,400002341u})
        {
            if (only!=0 && dungeon!=only) continue;
            variant.Value=(long)dungeon;
            using var r=query.ExecuteReader();
            if (!r.Read()) continue;
            int held=r.GetInt32(1);
            if (held is <0 or >4) throw new InvalidDataException("Invalid Endkeeper held count");
            var items=new uint[held];
            for(int i=held;i>0;i--)
            {
                if ((i<held && !r.Read()) || r.GetInt32(0)!=i-1 || r.GetInt32(1)!=i)
                    throw new InvalidDataException("Endkeeper clear sequence incomplete");
                items[i-1]=checked((uint)r.GetInt64(2));
            }
            snapshots.Add((dungeon,items));
        }
        return snapshots;
    }
}
