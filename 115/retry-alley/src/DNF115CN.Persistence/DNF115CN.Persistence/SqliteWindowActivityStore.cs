#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record WindowOutcome(bool Ok,string Message,bool Refresh=false,string? Code=null,int Value=0);
public sealed record WindowQuiz(int Tier,int Offset,int Revision);
public sealed record AppearanceDraft(string Code,int Mode,long Instance,uint Source,short Slot,long Until);

// Local 56.2.17.0 economy. The request audit tables are deliberately not balances or receipts.
public sealed partial class SqliteWindowActivityStore(SqliteConnectionFactory factory)
{
    internal static void Migrate(SqliteConnection db,SqliteTransaction tx,bool create)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        if(create)
        {
            cmd.CommandText="""
                CREATE TABLE local_illusion_quiz(
                    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                    tier INTEGER NOT NULL CHECK(tier BETWEEN 1 AND 4),offset_index INTEGER NOT NULL CHECK(offset_index>=0),
                    revision INTEGER NOT NULL CHECK(revision>=1));
                CREATE TABLE local_epic_collection(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    item_id INTEGER NOT NULL CHECK(item_id>0),PRIMARY KEY(character_id,item_id));
                CREATE TABLE local_epic_award(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    milestone INTEGER NOT NULL CHECK(milestone>0),item_id INTEGER NOT NULL,quantity INTEGER NOT NULL CHECK(quantity>0),
                    PRIMARY KEY(character_id,milestone));
                CREATE TABLE local_appearance_preview(
                    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                    code TEXT NOT NULL,mode INTEGER NOT NULL CHECK(mode IN(1,2)),source_instance INTEGER NOT NULL,
                    source_item INTEGER NOT NULL,slot INTEGER NOT NULL,valid_until INTEGER NOT NULL);
                CREATE TABLE local_appearance_book(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    source_item INTEGER NOT NULL,mode INTEGER NOT NULL CHECK(mode IN(1,2)),material INTEGER NOT NULL,
                    result_item INTEGER NOT NULL,source_instance INTEGER NOT NULL,PRIMARY KEY(character_id,source_item,mode));
                """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText="""
            SELECT (SELECT COUNT(*) FROM pragma_table_info('local_illusion_quiz'))=4
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_collection'))=2
                AND (SELECT COUNT(*) FROM pragma_table_info('local_epic_award'))=4
                AND (SELECT COUNT(*) FROM pragma_table_info('local_appearance_preview'))=7
                AND (SELECT COUNT(*) FROM pragma_table_info('local_appearance_book'))=6;
            """;
        if(Convert.ToInt64(cmd.ExecuteScalar())!=1)throw new InvalidDataException("Incomplete V110 local activity schema");
    }

    public WindowOutcome Run(long account,long character,Action selected,Func<Session,WindowOutcome> operation)
    {
        selected();using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);
        using var owner=db.CreateCommand();owner.Transaction=tx;
        owner.CommandText="SELECT 1 FROM character WHERE account_id=$a AND character_id=$c AND tutorial_completed=1";
        owner.Parameters.AddWithValue("$a",account);owner.Parameters.AddWithValue("$c",character);
        if(owner.ExecuteScalar()==null)return new(false,"角色不可用");
        var session=new Session(db,tx,character);
        var outcome=operation(session);
        if(outcome.Ok)
        {
            selected();
            if(!session.PaymentsStillValid())return new(false,"材料期限已变化，未扣除");
            tx.Commit();
        }
        return outcome;
    }

    public sealed partial class Session
    {
        private readonly SqliteConnection db;
        private readonly SqliteTransaction tx;
        private readonly long character;
        internal Session(SqliteConnection db,SqliteTransaction tx,long character)
            =>(this.db,this.tx,this.character)=(db,tx,character);

        private SqliteCommand Query(string sql,params object[] args)
        {
            var q=db.CreateCommand();q.Transaction=tx;q.CommandText=sql;
            q.Parameters.AddWithValue("$c",character);
            for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$p"+i,args[i]);
            return q;
        }
        private int Change(string sql,params object[] args){using var q=Query(sql,args);return q.ExecuteNonQuery();}
        private int Count(string sql,params object[] args){using var q=Query(sql,args);return Convert.ToInt32(q.ExecuteScalar());}
        public IReadOnlyList<InventoryItemRecord> Inventory()
        {
            using var q=Query("SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c ORDER BY space,slot");
            var items=new List<InventoryItemRecord>();
            using(var r=q.ExecuteReader())while(r.Read())
            {
                var item=SqliteInventoryStore.Read(r);
                if(!SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space))items.Add(item);
            }
            long account=Account();
            items.AddRange(SqliteAccountCommonItemStore.Preview(db,tx,account,44));
            items.AddRange(SqliteAccountCommonItemStore.Preview(db,tx,account,45));
            return items;
        }
        private long Account()
        {
            using var q=Query("SELECT account_id FROM character WHERE character_id=$c");
            return Convert.ToInt64(q.ExecuteScalar()??throw new InvalidDataException("Missing activity owner"));
        }
        public WindowQuiz Quiz()
        {
            Change("INSERT OR IGNORE INTO local_illusion_quiz VALUES($c,1,0,1)");
            using var q=Query("SELECT tier,offset_index,revision FROM local_illusion_quiz WHERE character_id=$c");
            using var r=q.ExecuteReader();if(!r.Read())throw new InvalidDataException("Missing local quiz");
            return new(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2));
        }
        public bool Advance(WindowQuiz initial,bool nextTier,int nextOffset,int price)
        {
            if(price<0 || nextOffset<0 || initial.Tier>=4 || initial.Revision==int.MaxValue)return false;
            if(price>0 && Change("UPDATE character_wallet SET gold=gold-$p0 WHERE character_id=$c AND gold>=$p0",price)!=1)return false;
            return Change("UPDATE local_illusion_quiz SET tier=$p0,offset_index=$p1,revision=revision+1 WHERE character_id=$c AND revision=$p2",
                initial.Tier+(nextTier?1:0),nextOffset,initial.Revision)==1;
        }
        public int Collect(IReadOnlySet<uint> targets)
        {
            var ids=Inventory().Where(row=>row.Address.Space==0 && row.State.Length==212 && targets.Contains(row.Item)
                && BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))==row.Item).Select(row=>row.Item).Distinct();
            foreach(uint id in ids)Change("INSERT OR IGNORE INTO local_epic_collection VALUES($c,$p0)",id);
            return Count("SELECT COUNT(*) FROM local_epic_collection WHERE character_id=$c");
        }
        public bool MarkAward(int target,uint item,uint quantity) =>
            Change("INSERT INTO local_epic_award VALUES($c,$p0,$p1,$p2) ON CONFLICT(character_id,milestone) DO NOTHING",target,item,quantity)==1;
        public int Awards()=>Count("SELECT COUNT(*) FROM local_epic_award WHERE character_id=$c");
        public AppearanceDraft? Draft()
        {
            using var q=Query("SELECT code,mode,source_instance,source_item,slot,valid_until FROM local_appearance_preview WHERE character_id=$c");
            using var r=q.ExecuteReader();return !r.Read()?null:new(r.GetString(0),r.GetInt32(1),r.GetInt64(2),checked((uint)r.GetInt64(3)),r.GetInt16(4),r.GetInt64(5));
        }
        public void Preview(AppearanceDraft p)=>Change("INSERT OR REPLACE INTO local_appearance_preview VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5)",p.Code,p.Mode,p.Instance,p.Source,p.Slot,p.Until);
        public bool Clear(string code)=>Change("DELETE FROM local_appearance_preview WHERE character_id=$c AND code=$p0",code)==1;
        public bool Owned(uint source,int mode)=>Count("SELECT COUNT(*) FROM local_appearance_book WHERE character_id=$c AND source_item=$p0 AND mode=$p1",source,mode)>0;
        public bool Register(AppearanceDraft draft,uint material,uint result)=>Clear(draft.Code) &&
            Change("INSERT INTO local_appearance_book VALUES($c,$p0,$p1,$p2,$p3,$p4) ON CONFLICT(character_id,source_item,mode) DO NOTHING",draft.Source,draft.Mode,material,result,draft.Instance)==1;
        public int Looks()=>Count("SELECT count(*) FROM local_appearance_book WHERE character_id=$c");

        private List<Func<bool>>? paymentChecks;
        internal bool PaymentsStillValid()=>paymentChecks==null || paymentChecks.All(check=>check());
        public bool Consume(IReadOnlyList<uint> materials,int firstSlot,int lastSlot,Func<InventoryItemRecord,bool>? current=null)
        {
            long account=Account();
            SqliteAccountCommonItemStore.NormalizeAll(db,tx,account);
            var inventory=Inventory();
            foreach(var request in materials.GroupBy(x=>x))
            {
                int left=request.Count();
                foreach(var row in inventory.Where(i=>i.Item==request.Key && ((i.Address.Space==0 && i.Address.Slot>=firstSlot && i.Address.Slot<=lastSlot)
                    || SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space))))
                {
                    if(row.State.Length!=212 || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2))!=row.Item) return false;
                    if(current!=null)
                    {
                        if(!current(row))continue;
                        (paymentChecks??=[]).Add(()=>current(row));
                    }
                    uint have=BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6));if(have is 0 or >int.MaxValue)return false;
                    uint taken=Math.Min((uint)left,have);
                    if(SqliteAccountCommonItemStore.IsAccountSpace(row.Address.Space))
                    {
                        byte[]? remaining=null;
                        if(have!=taken){remaining=row.State.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),have-taken);}
                        if(!SqliteAccountCommonItemStore.Replace(db,tx,account,row,remaining))return false;
                    }
                    else if(have==taken)
                    {
                        if(Change("DELETE FROM character_item WHERE character_id=$c AND instance_id=$p0 AND state=$p1",row.Instance,row.State)!=1)return false;
                    }
                    else
                    {
                        var state=(byte[])row.State.Clone();BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6),have-taken);
                        if(Change("UPDATE character_item SET state=$p0 WHERE character_id=$c AND instance_id=$p1 AND state=$p2",state,row.Instance,row.State)!=1)return false;
                    }
                    left-=(int)taken;if(left==0)break;
                }
                if(left!=0)return false;
            }
            return true;
        }
        public bool Deliver(string key,uint item,uint quantity,CashShopDelivery[] grants,InventoryStackUpdate[] updates)
        {
            InventoryStackUpdates.Validate(updates);
            long account=Account();
            long total=0;
            foreach(var g in grants)
            {
                if(g.Item!=item || g.State.Length!=212 || (g.Address.Space!=0 && !SqliteAccountCommonItemStore.IsAccountSpace(g.Address.Space))
                    || BinaryPrimitives.ReadUInt32LittleEndian(g.State.AsSpan(2))!=item)return false;
                if(SqliteAccountCommonItemStore.IsAccountSpace(g.Address.Space) && (g.Address.Slot<0 || g.Address.Slot>SqliteAccountCommonItemStore.MaximumSlot(g.Address.Space)
                    || g.Sockets.Length!=0 || g.Auxiliary.Length!=0 || BinaryPrimitives.ReadUInt32LittleEndian(g.State.AsSpan(6)) is 0 or >int.MaxValue))return false;
                total+=BinaryPrimitives.ReadUInt32LittleEndian(g.State.AsSpan(6));
            }
            foreach(var upd in updates)
            {
                if(upd.Before.Item!=item || (upd.Before.Address.Space!=0 && !SqliteAccountCommonItemStore.IsAccountSpace(upd.Before.Address.Space)))return false;
                total+=BinaryPrimitives.ReadUInt32LittleEndian(upd.After.AsSpan(6))-BinaryPrimitives.ReadUInt32LittleEndian(upd.Before.State.AsSpan(6));
            }
            if(quantity==0 || total!=quantity)return false;
            SqliteAccountCommonItemStore.NormalizeAll(db,tx,account);
            foreach(var upd in updates.Where(u=>SqliteAccountCommonItemStore.IsAccountSpace(u.Before.Address.Space)))
                if(!SqliteAccountCommonItemStore.Replace(db,tx,account,upd.Before,upd.After))return false;
            if(!InventoryStackUpdates.Apply(db,tx,character,updates.Where(u=>!SqliteAccountCommonItemStore.IsAccountSpace(u.Before.Address.Space)).ToArray()))return false;
            int i=0;
            foreach(var g in grants)
                if(Change("INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($c,$p0,$p1,$p2,$p3,$p4,$p5,$p6)",
                    key+":"+(i++),item,g.Address.Space,g.Address.Slot,g.State,g.Sockets,g.Auxiliary)!=1)return false;
            // Project shared-account rewards in this same activity transaction.
            // Capacity or consistency failure leaves the receipt and every grant uncommitted.
            try { SqliteAccountCommonItemStore.NormalizeAll(db,tx,account); }
            catch(InvalidDataException) { return false; }
            return true;
        }
    }
}
