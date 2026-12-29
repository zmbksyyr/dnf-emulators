#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// Only inventory-backed entries can be withdrawn. Legacy observation rows are never convertible to items.
public sealed partial class SqliteWindowActivityStore
{
    internal static void MigrateEscrow(SqliteConnection db,SqliteTransaction tx,bool create)
    {
        using var q=db.CreateCommand();q.Transaction=tx;
        if(create)
        {
            q.CommandText="""
               CREATE TABLE local_collect_escrow(
                  character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                  box INTEGER NOT NULL CHECK(box>0),position INTEGER NOT NULL CHECK(position>=0),
                  original_instance INTEGER,original_slot INTEGER NOT NULL,grant_key TEXT NOT NULL,
                  item_id INTEGER NOT NULL CHECK(item_id>0),state BLOB NOT NULL CHECK(length(state)=212),
                  sockets BLOB NOT NULL,auxiliary BLOB NOT NULL,
                  PRIMARY KEY(character_id,box,position),UNIQUE(character_id,grant_key));
               """;
            q.ExecuteNonQuery();
        }
        q.CommandText="SELECT count(*) FROM pragma_table_info('local_collect_escrow')";
        if(Convert.ToInt32(q.ExecuteScalar())!=10)throw new InvalidDataException("Incomplete collection escrow schema");
    }

    // Read a committed escrow snapshot, never the legacy observation table or an item list.
    public IReadOnlyList<(long Owner,int Box,int Position,uint Item)> CollectionDeposits(long account,long character)
    {
        using var db=factory.Open();using var q=db.CreateCommand();
        q.CommandText="""
            SELECT e.character_id,e.box,e.position,e.item_id,e.state
            FROM character AS target JOIN character AS owner ON owner.account_id=target.account_id
            JOIN local_collect_escrow AS e ON e.character_id=owner.character_id
            WHERE target.account_id=$a AND target.character_id=$c
              AND e.box BETWEEN 1 AND 2147483647 AND e.position BETWEEN 0 AND 2147483647
              AND e.item_id BETWEEN 1 AND 4294967295 AND typeof(e.state)='blob' AND length(e.state)=212
              AND typeof(e.item_id)='integer' AND typeof(e.position)='integer' AND typeof(e.box)='integer';
            """;
        q.Parameters.AddWithValue("$a",account);q.Parameters.AddWithValue("$c",character);
        using var r=q.ExecuteReader();var result=new List<(long,int,int,uint)>();
        while(r.Read())
        {
            uint item=checked((uint)r.GetInt64(3));var state=(byte[])r[4];
            if(BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2))!=item ||
               BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6))!=1)continue;
            result.Add((r.GetInt64(0),r.GetInt32(1),r.GetInt32(2),item));
        }
        return result;
    }

    public sealed partial class Session
    {
        public IReadOnlyDictionary<int,uint> Deposits(int box)
        {
            using var q=Query("SELECT position,item_id FROM local_collect_escrow WHERE character_id=$c AND box=$p0 ORDER BY position",box);
            using var r=q.ExecuteReader();Dictionary<int,uint> items=new();
            while(r.Read())items.Add(r.GetInt32(0),checked((uint)r.GetInt64(1)));
            return items;
        }
        private static bool Matches(byte[] state,uint item)=>state.Length==212 && BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2))==item;
        public bool Deposit(int box,int position,short sourceSlot,uint item)
        {
            using var q=Query("""
                SELECT instance_id,grant_key,state,sockets,auxiliary FROM character_item
                WHERE character_id=$c AND space=0 AND slot=$p0 AND item_id=$p1 AND length(fusion)=0 AND avatar_suffix=0;
                """,sourceSlot,item);
            long instance;string key;byte[] state,sockets,auxiliary;
            using(var r=q.ExecuteReader())
            {
                if(!r.Read())return false;
                instance=r.GetInt64(0);key=r.GetString(1);state=(byte[])r[2];sockets=(byte[])r[3];auxiliary=(byte[])r[4];
            }
            if(!Matches(state,item))return false;
            uint quantity=BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
            if(quantity is 0 or >int.MaxValue)return false;
            if(quantity==1)
            {
                if(Change("DELETE FROM character_item WHERE character_id=$c AND instance_id=$p0 AND state=$p1",instance,state)!=1)return false;
            }
            else
            {
                byte[] remaining=(byte[])state.Clone();BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),quantity-1);
                if(Change("UPDATE character_item SET state=$p0 WHERE character_id=$c AND instance_id=$p1 AND state=$p2",remaining,instance,state)!=1)return false;
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),1);key="collect-split:"+Guid.NewGuid().ToString("N");
            }
            return Change("""
                INSERT INTO local_collect_escrow VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8)
                ON CONFLICT(character_id,box,position) DO NOTHING;
                """,box,position,quantity==1?(object)instance:DBNull.Value,sourceSlot,key,item,state,sockets,auxiliary)==1;
        }
        public bool Withdraw(int box,int position,uint item,short first,short last)
        {
            using var q=Query("SELECT original_instance,original_slot,grant_key,state,sockets,auxiliary FROM local_collect_escrow WHERE character_id=$c AND box=$p0 AND position=$p1 AND item_id=$p2",box,position,item);
            object instance;int slot;string key;byte[] state,sockets,auxiliary;
            using(var r=q.ExecuteReader())
            {
                if(!r.Read())return false;
                instance=r[0];slot=r.GetInt32(1);key=r.GetString(2);state=(byte[])r[3];sockets=(byte[])r[4];auxiliary=(byte[])r[5];
            }
            if(!Matches(state,item)||BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6))!=1 || first<0 || last<first)return false;
            bool Free(int n)=>Count("SELECT count(*) FROM character_item WHERE character_id=$c AND space=0 AND slot=$p0",n)==0;
            if(slot<first || slot>last || !Free(slot))
            {
                slot=first;while(slot<=last&&!Free(slot))slot++;
                if(slot>last)return false;
            }
            if(Change("""
                INSERT INTO character_item(instance_id,character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
                    VALUES($p0,$c,$p1,$p2,0,$p3,$p4,$p5,$p6) ON CONFLICT DO NOTHING;
                """,instance,key,item,slot,state,sockets,auxiliary)!=1)return false;
            return Change("DELETE FROM local_collect_escrow WHERE character_id=$c AND box=$p0 AND position=$p1 AND item_id=$p2",box,position,item)==1;
        }
    }
}
