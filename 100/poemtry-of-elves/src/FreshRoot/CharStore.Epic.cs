using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Bag = System.Collections.Generic.List<(int Slot,long ItemId,long Count)>;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const int PieceSetting = -1140;
    private static bool EpicLocked(JsonObject root,int slot) =>
        new[]{"sort_lock","equipment_lock","inventory_locks"}.Any(k =>
            root[k]!=null && (root[k] is not JsonObject map || map.ContainsKey(slot.ToString())));

    private static bool EpicSpend(JsonObject root,Bag bag,int slot,long item,int amount)
    {
        if (amount<=0 || slot<3 || slot>374 || EpicLocked(root,slot) ||
            bag.Count(x=>x.Slot==slot)!=1 || !ConsumeCraft(bag,slot,item,amount)) return false;
        if (!bag.Any(i=>i.Slot==slot))
            foreach (var key in new[]{"durability","equipment_craft","unsealed","change_ability"})
                (root[key] as JsonObject)?.Remove(slot.ToString());
        return true;
    }

    private static string EpicOutput(CharRow row,JsonObject root,Bag bag,long item,int qty,bool gear)
    {
        if (item!=0)
        {
            var range=gear ? (Start:9,End:64) : CategoryRange(item);
            int end=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row));
            int index=gear ? -1 : bag.FindIndex(i=>i.ItemId==item && !EpicLocked(root,i.Slot));
            if(index>=0)
            {
                var old=bag[index];
                if(old.Count>int.MaxValue-qty)return null;
                bag[index]=(old.Slot,item,old.Count+qty);
            }
            else
            {
                int slot=FirstFreeSlot(bag.Select(i=>i.Slot).ToHashSet(),range.Start,end);
                if(slot<0 || EpicLocked(root,slot))return null;
                bag.Add((slot,item,qty));
                if(gear)
                {
                    foreach(var key in new[]{"durability","unsealed","change_ability"})
                        (root[key] as JsonObject)?.Remove(slot.ToString());
                    var attrs=root["equipment_craft"]??=new JsonObject();
                    attrs[slot.ToString()]=JsonSerializer.SerializeToNode(new CraftState(item,Quality:DungeonRewards.NewQuality()));
                    int max=RepairCatalog.MaxDurability((int)item);
                    if(max>0)(root["durability"]??=new JsonObject())[slot.ToString()]=max;
                }
            }
        }
        return WithInventory(root.ToJsonString(),bag);
    }

    private static Dictionary<uint,int> LoadPieces(NpgsqlConnection db,NpgsqlTransaction tx,string account)
    {
        using var read=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=@k",db,tx);
        read.Parameters.AddWithValue("a",account);
        read.Parameters.AddWithValue("k",PieceSetting);
        var bytes=(byte[])read.ExecuteScalar();
        return bytes==null ? new() : JsonSerializer.Deserialize<Dictionary<uint,int>>(bytes)
            ?? throw new JsonException("Invalid epic fragment ledger");
    }

    public Dictionary<uint,int> EpicPieces(string account)
    {
        if(!PostgresUp)
        {
            lock(_gate)return new(_file.EpicPieces.GetValueOrDefault(account)??new Dictionary<uint,int>());
        }
        using var db=new NpgsqlConnection(_cfg.ConnectionString);
        db.Open();
        return LoadPieces(db,null,account);
    }

    // A disassembly may update an unrelated shop owner as well as the customer's account.
    private CharRow CommitPieces(CharRow row,string state,Dictionary<uint,int> delta,CharRow owner=null,CharRow vendor=null)
    {
        if(state==null || state==row.StateJson || delta.Count==0)return null;
        var updated=row with {StateJson=EnsureMythOptions(state)};
        var pairs=new List<(CharRow Before,CharRow After)>{(row,updated)};
        if(owner!=null)pairs.Add((owner,vendor));
        bool Adjust(Dictionary<uint,int> pieces)
        {
            foreach(var (key,change) in delta)
            {
                long total=(long)pieces.GetValueOrDefault(key)+change;
                if(key==0 || total<0 || total>int.MaxValue)return false;
                if(total==0)pieces.Remove(key);else pieces[key]=(int)total;
            }
            return true;
        }
        if(!PostgresUp)
        {
            lock(_gate)
            {
                var slots=pairs.Select(p=>_file.Characters.FindIndex(c=>c.Id==p.Before.Id &&
                    c.AccountId==p.Before.AccountId && c.StateJson==p.Before.StateJson)).ToArray();
                if(slots.Any(i=>i<0))return null;
                var old=_file.EpicPieces.GetValueOrDefault(row.AccountId);
                var next=EpicPieces(row.AccountId);
                if(!Adjust(next))return null;
                _file.EpicPieces[row.AccountId]=next;
                for(int i=0;i<slots.Length;i++)_file.Characters[slots[i]]=pairs[i].After;
                if(WriteStoreFileAtomicLocked())return updated;
                for(int i=0;i<slots.Length;i++)_file.Characters[slots[i]]=pairs[i].Before;
                if(old==null)_file.EpicPieces.Remove(row.AccountId);else _file.EpicPieces[row.AccountId]=old;
                return null;
            }
        }
        try
        {
            using var db=new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var tx=db.BeginTransaction();
            using var guard=new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE",db,tx);
            guard.Parameters.AddWithValue("a",row.AccountId);
            if(guard.ExecuteScalar()==null)return null;
            var pieces=LoadPieces(db,tx,row.AccountId);
            if(!Adjust(pieces))return null;
            foreach(var (before,after) in pairs.OrderBy(p=>p.Before.Id))
            {
                using var update=new NpgsqlCommand("UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@i AND account_id=@a AND state_json=@old",db,tx);
                update.Parameters.AddWithValue("n",after.StateJson);
                update.Parameters.AddWithValue("i",before.Id);
                update.Parameters.AddWithValue("a",before.AccountId);
                update.Parameters.AddWithValue("old",before.StateJson);
                if(update.ExecuteNonQuery()!=1)return null;
            }
            using var save=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,@k,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",db,tx);
            save.Parameters.AddWithValue("a",row.AccountId);
            save.Parameters.AddWithValue("k",PieceSetting);
            save.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(pieces));
            save.ExecuteNonQuery();
            tx.Commit();
            return updated;
        }
        catch(Exception ex){_log.Write("epic transaction failed "+ex.Message);return null;}
    }

    public CharRow MakeCatalogEpic(CharRow row,uint item)
    {
        var recipe=EpicPieceCN.For(item);
        if(recipe.Piece==0)return null;
        var bag=GetInventory(row);
        var root=JsonNode.Parse(row.StateJson).AsObject();
        if(!EpicSpend(root,bag,FixedCubeSlot(10099775),10099775,recipe.Legendary) ||
           !EpicSpend(root,bag,FixedCubeSlot(10158124),10158124,recipe.Epic))return null;
        return CommitPieces(row,EpicOutput(row,root,bag,item,1,true),new(){{recipe.Piece,-1000}});
    }
}
