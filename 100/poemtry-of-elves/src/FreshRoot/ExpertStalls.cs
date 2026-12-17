using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    public record Stall(int Id,string Name,int Job,int Level,int Fee,int Durability,string Token);
    public static Stall ReadStall(CharRow owner)
    {
        var root=JsonNode.Parse(owner.StateJson)!.AsObject();
        int job=root["expert_job_type"]?.GetValue<int>()??0;
        int durability=root["expert_job_durability"]?.GetValue<int>()??0;
        if(job is not (1 or 3)||durability<1||root["expert_stall"] is not JsonObject shop)return null;
        return new(owner.Id,owner.Name,job,job==3?ExpertJobs.MachineLevel(root):root["expert_job_level"]?.GetValue<int>()??1,
            shop["fee"]!.GetValue<int>(),durability,shop["token"]!.GetValue<string>());
    }

    public CharRow SetStall(CharRow row,bool open,int fee)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(open)
        {
            if(fee<0||fee>10000)return null;
            root["expert_stall"]=new JsonObject{["fee"]=fee,["token"]=Guid.NewGuid().ToString("N")};
            if(ReadStall(row with{StateJson=root.ToJsonString()})==null)return null;
        }
        else if(!root.Remove("expert_stall"))return null;
        return CommitCharacterState(row,root.ToJsonString());
    }

    public CharRow UseStall(CharRow buyer,CharRow owner,string token,int source,int list,int target,long gear)
    {
        if(owner==null||owner.Id==buyer.Id||owner.AccountId==buyer.AccountId)return null;
        var shop=ReadStall(owner);
        if(shop==null||shop.Token!=token||GetGold(buyer)<shop.Fee||GetGold(owner)>int.MaxValue-shop.Fee)return null;
        var expert=JsonNode.Parse(owner.StateJson)!.AsObject();
        string next;
        if(shop.Job==1)
        {
            var material=GetInventory(buyer).FirstOrDefault(i=>i.Slot==source);
            var catalog=Professions.Catalog.Value;
            if(!catalog.Cards.TryGetValue((int)material.ItemId,out var card))return null;
            int recipe=catalog.Recipes.FirstOrDefault(r=>r.Value.Job==1&&r.Value.Output.Length==0&&r.Value.Grade==card.Rarity).Key;
            if(recipe==0)return null;
            next=PlanEnchantment(buyer,source,list,target,0,recipe,expert);
        }
        else
        {
            if(list!=0||target<9||target>64||gear<=0||WornSlotForEquipment(gear) is <11 or >23 ||
               !GetInventory(buyer).Any(x=>x.Slot==target&&x.ItemId==gear&&x.Count==1))return null;
            var rewards=GameServer.DisassemblyRewards((uint)gear,Random.Shared,out bool known);
            if(!known)return null;
            var inv=GetInventory(buyer);
            inv.RemoveAll(x=>x.Slot==target);
            foreach(var entry in rewards)
                if(!ReceiveProduct(buyer,inv,(int)entry.ItemId,(int)entry.Qty))return null;
            var state=JsonNode.Parse(WithInventory(buyer.StateJson,inv))!.AsObject();
            foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})
                if(state[key] is JsonObject attrs)attrs.Remove(target.ToString());
            next=state.ToJsonString();
        }
        if(next==null)return null;
        Professions.Gain(expert,owner.Level,1);
        expert["expert_job_durability"]=shop.Durability-1;
        if(shop.Durability==1)expert.Remove("expert_stall");
        expert["gold"]=GetGold(owner)+shop.Fee;
        var updated=buyer with{StateJson=WithGold(next,GetGold(buyer)-shop.Fee)};
        var vendor=owner with{StateJson=expert.ToJsonString()};
        return SaveServicePair(buyer,updated,owner,vendor)?updated:null;
    }

    private bool SaveServicePair(CharRow buyer,CharRow updated,CharRow owner,CharRow vendor)
    {
        lock(_gate)
        {
            if(PostgresUp)
            {
                using var db=new NpgsqlConnection(_cfg.ConnectionString);
                db.Open();
                using var tx=db.BeginTransaction();
                foreach(var (before,after) in new[]{(buyer,updated),(owner,vendor)}.OrderBy(v=>v.Item1.Id))
                {
                    using var cmd=new NpgsqlCommand("UPDATE characters SET state_json=@newState,revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@oldState",db,tx);
                    cmd.Parameters.AddWithValue("id",before.Id);cmd.Parameters.AddWithValue("account",before.AccountId);
                    cmd.Parameters.AddWithValue("oldState",before.StateJson);cmd.Parameters.AddWithValue("newState",after.StateJson);
                    if(cmd.ExecuteNonQuery()!=1)return false;
                }
                tx.Commit();return true;
            }
            int a=_file.Characters.IndexOf(buyer),b=_file.Characters.IndexOf(owner);
            if(a<0||b<0)return false;
            string temp=_filePath+".service-"+Guid.NewGuid().ToString("N");
            try
            {
                _file.Characters[a]=updated;_file.Characters[b]=vendor;
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(output,_file);output.Flush(true);}
                File.Move(temp,_filePath,true);
                return true;
            }
            catch
            {
                _file.Characters[a]=buyer;_file.Characters[b]=owner;
                if(File.Exists(temp))File.Delete(temp);
                throw;
            }
        }
    }
}
