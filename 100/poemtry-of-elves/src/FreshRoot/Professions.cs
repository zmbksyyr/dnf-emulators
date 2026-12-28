using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static class Professions
{
    public record Card(int[] Slots, int Rarity);
    public record Bead(int Card, int Min, int Max, int[] Levels, int[] Targets, int[] Cost);
    public record Recipe(string Name, int Job, int Level, int[] Cost, int[] Output, int[] Extra, int Grade);
    public record Extract(int Item,double Ratio);
    public record Tool(int Job,int Level,Dictionary<int,Extract> Results);
    public record Rules(Dictionary<int,Card> Cards, Dictionary<int,Bead> Beads, Dictionary<int,Recipe> Recipes,
        Dictionary<int,int[]> Auto,Dictionary<int,Tool> Tools,Dictionary<int,int> BeadOutput,
        Dictionary<int,int[]> Remove,Dictionary<int,int> Stacks,HashSet<int> Trade,Dictionary<int,string> Names);
    public static readonly Lazy<Rules> Catalog = new(() => {
        using var data = PvfAssetCache.Open("FreshRoot.professions.json.gz");
        using var gzip = new GZipStream(data,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Rules>(gzip)!;
    });

    // character/expertjob.etc and character/expertjob/*.exj
    static readonly int[] Exp = [20,133,246,359,472,585,698,811,939,1067,1195];
    internal static readonly int[] Upgrades=[0,30000,50000,100000,150000,200000,250000,300000,400000,500000,600000];
    internal static readonly int[] Repairs=[10000,15000,20000,25000,30000,40000,50000,50000,50000,60000,60000];
    internal static int Maximum(int level)=>level<=7?300:300+(level-7)*100;

    public static HashSet<int> Learned(JsonObject state)
    {
        var learned=state["expert_recipes"]?.Deserialize<HashSet<int>>()??new();
        int job=state["expert_job_type"]?.GetValue<int>()??0;
        int level=state["expert_job_level"]?.GetValue<int>()??1;
        if(Catalog.Value.Auto.TryGetValue(job,out var rules))
            for(int i=0;i<rules.Length;i+=2)if(level>=rules[i])learned.Add(rules[i+1]);
        return learned;
    }
    internal static void Gain(JsonObject state,int level,int amount)
    {
        int cap=Math.Clamp(level/10*2-2,1,11);
        int exp=Math.Min(Exp[cap-1],checked((state["expert_job_exp"]?.GetValue<int>()??0)+amount));
        state["expert_job_exp"]=exp;
        state["expert_job_level"]=Math.Min(cap,1+Exp.Count(e=>e<=exp));
        state["expert_recipes"]=JsonSerializer.SerializeToNode(Learned(state));
    }
}

public sealed partial class CharStore
{
    private static bool PayMaterials(List<(int Slot,long ItemId,long Count)> inv,int[] costs,int quantity=1)
    {
        if(costs.Length%2!=0)return false;
        for(int i=0;i<costs.Length;i+=2)
        {
            long left=(long)costs[i+1]*quantity;
            if(left<=0||costs[i]<=0)return false;
            foreach(var src in inv.Where(x=>x.ItemId==costs[i] && x.Count>0).ToArray())
            {
                long take=Math.Min(left,src.Count);
                inv.Remove(src);
                if(src.Count>take)inv.Add((src.Slot,src.ItemId,src.Count-take));
                left-=take;
                if(left==0)break;
            }
            if(left!=0)return false;
        }
        return true;
    }

    public CharRow? EnchantEquipment(CharRow row,int source,int list,int target,uint context,int scroll=0)
    {
        // scroll==0：272 宝珠附魔统一走 EnchantCatalog（EquipmentEnchant.cs）；
        // scroll!=0：附魔师制作卡片/宝珠的卷轴路径仍走职业配方数据。
        if(scroll==0)return EnchantWithBead(row,source,list,target,context,out _);
        var state=PlanEnchantment(row,source,list,target,context,scroll,null);
        return state==null?null:CommitCharacterState(row,state);
    }

    // Both cards and their crafted beads store the upgrade on the individual bag slot.
    // Resolve the stage against the original card, never against a bead template.
    private static bool ReadEnchantStage(CharRow row,Dictionary<int,CraftState> states,
        (int Slot,long ItemId,long Count) source,long card,out byte stage)
    {
        stage=0;
        if(!GearSlotsOpen(row,source.Slot))return false;
        if(!states.TryGetValue(source.Slot,out var meta))return true;
        if(meta.Item!=source.ItemId || meta.EnchantCard!=0)return false;
        stage=meta.EnchantStage;
        return stage==0 || source.Count==1 && ReadUpgradeCard(card) is {} def && stage<=def.maximum;
    }

    private static string PlanEnchantment(CharRow row,int source,int list,int target,uint context,int scroll,JsonObject provider)
    {
        if(context!=0 || list is not (0 or 3) || (list==0 && (target<9||target>64||source==target)))return null;
        var inv=GetInventory(row);
        var src=inv.FirstOrDefault(x=>x.Slot==source && x.Count>0);
        if(src.ItemId<=0||src.ItemId>int.MaxValue)return null;
        int part=list==3?InternalSlotForActorSlot(target):-1;
        if(list==3 && (part<11||part>23||ActorSlotForEquipSlot(part)!=target))return null;
        long item=list==3?GetEquipment(row).FirstOrDefault(e=>e.EquipSlot==part).ItemId:
            inv.FirstOrDefault(x=>x.Slot==target&&x.Count==1).ItemId;
        if(item<=0)return null;
        int slot=WornSlotForEquipment(item);
        if(list==3 && slot!=part)return null;
        var db=Professions.Catalog.Value;
        int card;int[] costs;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(scroll==0)
        {
            if(!db.Beads.TryGetValue((int)src.ItemId,out var rule)||row.Level<rule.Min||row.Level>rule.Max||
                (rule.Targets.Length>0&&!rule.Targets.Contains((int)item)))return null;
            int level=EquipmentMetadata.Level(item);
            if(rule.Levels.Length!=0 && (rule.Levels.Length!=2||level<rule.Levels[0]||level>rule.Levels[1]))return null;
            card=rule.Card;costs=rule.Cost;
        }
        else
        {
            var artisan=provider??root;
            card=(int)src.ItemId;
            if(!db.Recipes.TryGetValue(scroll,out var recipe)||recipe.Output.Length!=0||recipe.Job!=1||
               artisan["expert_job_type"]?.GetValue<int>()!=1||(artisan["expert_job_level"]?.GetValue<int>()??0)<recipe.Level||
               !Professions.Learned(artisan).Contains(scroll)||
               !db.Cards.TryGetValue(card,out var data)||data.Rarity!=recipe.Grade||!db.BeadOutput.ContainsKey(card))return null;
            costs=recipe.Cost;
            if(provider==null)Professions.Gain(root,row.Level,1);
        }
        if(!db.Cards.TryGetValue(card,out var info)||!info.Slots.Contains(slot))return null;
        var states=GetCraftState(row);
        int key=list==3?65536+part:target;
        var old=states.GetValueOrDefault(key)??new CraftState(item);
        if(old.Item!=item || !GearSlotsOpen(row,key) || !ReadEnchantStage(row,states,src,card,out byte stage)
            || old.EnchantCard==card && old.EnchantStage==stage)return null;
        if(src.Count==1)states.Remove(source);
        inv.Remove(src);
        if(src.Count>1)inv.Add((source,src.ItemId,src.Count-1));
        if(!PayMaterials(inv,costs))return null;
        states[key]=old with {EnchantCard=(uint)card,EnchantStage=stage,TitleTable=0,TitleOption=0};
        return WithCraftState(WithInventory(root.ToJsonString(),inv),states);
    }

    private static bool ReceiveProduct(CharRow row,List<(int Slot,long ItemId,long Count)> inv,int output,int count)
    {
        if(output<=0||count<=0)return false;
        var range=CategoryRange(output);
        if(range.Start==9)return false;
        int limit=output is >=3033 and <=3037 ? int.MaxValue : Professions.Catalog.Value.Stacks.GetValueOrDefault(output,999);
        if(limit<1)return false;
        var craft=GetCraftState(row);
        foreach(var old in inv.Where(x=>x.ItemId==output&&x.Count<limit && !(craft.GetValueOrDefault(x.Slot)?.EnchantStage>0)).ToArray())
        {
            int add=(int)Math.Min(limit-old.Count,count);
            inv.Remove(old);inv.Add((old.Slot,output,old.Count+add));
            count-=add;if(count==0)return true;
        }
        int end=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row));
        var used=inv.Select(x=>x.Slot).ToHashSet();
        while(count>0)
        {
            int slot=FirstFreeSlot(used,range.Start,end);
            if(slot<0||!used.Add(slot))return false;
            int take=Math.Min(limit,count);inv.Add((slot,output,take));count-=take;
        }
        return true;
    }

    public CharRow? MakeBead(CharRow row,int scroll,int source)
    {
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        var inv=GetInventory(row);
        var card=inv.FirstOrDefault(x=>x.Slot==source&&x.Count>0);
        var db=Professions.Catalog.Value;
        if(state["expert_job_type"]?.GetValue<int>()!=1||!Professions.Learned(state).Contains(scroll)||
           !db.Recipes.TryGetValue(scroll,out var r)||r.Job!=1||r.Output.Length!=0||
           (state["expert_job_level"]?.GetValue<int>()??0)<r.Level||
           !db.Cards.TryGetValue((int)card.ItemId,out var spec)||spec.Rarity!=r.Grade||
           !db.BeadOutput.TryGetValue((int)card.ItemId,out int item))return null;
        var states=GetCraftState(row);
        if(!ReadEnchantStage(row,states,card,card.ItemId,out byte stage))return null;
        inv.Remove(card);
        if(card.Count>1)inv.Add((source,card.ItemId,card.Count-1));
        else states.Remove(source);
        if(!PayMaterials(inv,r.Cost)||!PayMaterials(inv,r.Extra))return null;
        if(stage==0)
        {
            if(!ReceiveProduct(row,inv,item,1))return null;
        }
        else
        {
            var range=CategoryRange(item);
            int end=Math.Min(range.End,range.Start+23+GetExpansionExtraSlots(row));
            int dest=FirstFreeSlot(inv.Select(x=>x.Slot).Concat(states.Keys).ToHashSet(),range.Start,end);
            if(range.Start==9 || dest<0 || EpicLocked(state,dest))return null;
            inv.Add((dest,item,1));
            states[dest]=new CraftState(item,EnchantStage:stage);
        }
        Professions.Gain(state,row.Level,1);
        return CommitCharacterState(row,WithCraftState(WithInventory(state.ToJsonString(),inv),states));
    }

    public CharRow? ExtractExpert(CharRow row,int source,int target,long expectedItem)
    {
        var state=JsonNode.Parse(row.StateJson)!.AsObject();
        var inv=GetInventory(row);
        var tool=inv.FirstOrDefault(i=>i.Slot==source&&i.Count>0);
        var gear=inv.FirstOrDefault(i=>i.Slot==target&&i.Count==1);
        if(target is <9 or >64||source==target||expectedItem<=0||gear.ItemId!=expectedItem||
           WornSlotForEquipment(gear.ItemId) is <11 or >23||
           !Professions.Catalog.Value.Tools.TryGetValue((int)tool.ItemId,out var spec)||
           state["expert_job_type"]?.GetValue<int>()!=spec.Job||
           (state["expert_job_level"]?.GetValue<int>()??0)<spec.Level||
           !spec.Results.TryGetValue(EquipmentMetadata.Rarity(gear.ItemId),out var result))return null;
        // Approximate yield from the PVF coefficient. Special rolls are not included.
        int count=Math.Max(1,(int)Math.Round(EquipmentMetadata.Level(gear.ItemId)*result.Ratio));
        inv.Remove(gear);
        if(!ReceiveProduct(row,inv,result.Item,count))return null;
        Professions.Gain(state,row.Level,1);
        foreach(string key in new[]{"unsealed","durability","equipment_craft","change_ability"})
            if(state[key] is JsonObject attrs)attrs.Remove(target.ToString());
        return CommitCharacterState(row,WithInventory(state.ToJsonString(),inv));
    }

    public CharRow? ProfessionAction(CharRow row,string action,int id,int quantity=1,int sourceSlot=-1)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        int job=root["expert_job_type"]?.GetValue<int>()??0;
        if(job is <1 or >4 || row.Level<20 || quantity is <1 or >100)return null;
        var inv=GetInventory(row);
        var learned=Professions.Learned(root);
        int level=Math.Clamp(root["expert_job_level"]?.GetValue<int>()??1,1,11);
        int machine=ExpertJobs.MachineLevel(root);
        int gold=GetGold(row);
        switch(action)
        {
            case "abandon":
                if(id!=job)return null;
                int times=Math.Clamp(root["expert_giveups"]?.GetValue<int>()??0,0,3);
                int fee=new[]{1000,10000,100000,1000000}[times];
                if(gold<fee)return null;
                root["gold"]=gold-fee;root["expert_giveups"]=times+1;
                inv.RemoveAll(x=>Professions.Catalog.Value.Remove[job].Contains((int)x.ItemId));
                root=JsonNode.Parse(WithInventory(root.ToJsonString(),inv))!.AsObject();
                (root["wisdom_map_ready"] as JsonObject)?.Remove(ExpertJobs.DisassemblyLesson.ToString());
                root.Remove("expert_machine_level");root.Remove("expert_stall");
                foreach(var field in new[]{"expert_job_type","expert_job_level","expert_job_exp","expert_job_durability","expert_recipes"})root.Remove(field);
                return CommitCharacterState(row,WithAcceptedQuests(WithCompletedQuests(root.ToJsonString(),
                    GetCompletedQuests(row).Where(q=>ExpertJobs.Branch(q)!=job).ToList()),
                    GetAcceptedQuests(row).Where(q=>ExpertJobs.Branch(q)!=job).ToList()));
            case "upgrade":
                if(job!=3||level<=machine||gold<Professions.Upgrades[machine])return null;
                root["expert_machine_level"]=machine+1;
                root["gold"]=gold-Professions.Upgrades[machine];
                root["expert_job_durability"]=Professions.Maximum(machine+1);
                break;
            case "repair":
                int durability=root["expert_job_durability"]?.GetValue<int>()??0;
                int rank=job==3?machine:level;
                int max=Professions.Maximum(rank);
                if(job is not (1 or 3)||durability<0||durability>=max)return null;
                int cost=((max-durability)*Professions.Repairs[rank-1]+max-1)/max;
                if(GetGold(row)<cost)return null;
                root["expert_job_durability"]=max;
                return CommitCharacterState(row,WithGold(root.ToJsonString(),GetGold(row)-cost));
            case "learn":
            case "craft":
                if(!Professions.Catalog.Value.Recipes.TryGetValue(id,out var r)||r.Job!=job||
                    (root["expert_job_level"]?.GetValue<int>()??1)<r.Level)return null;
                if(action=="learn")
                {
                    if(!learned.Add(id))return null;
                    if(sourceSlot<0){
                        if(!PayMaterials(inv,[id,1]))return null;
                    }else{
                        int index=inv.FindIndex(x=>x.Slot==sourceSlot&&x.ItemId==id&&x.Count>0);
                        if(index<0)return null;
                        var source=inv[index];
                        if(source.Count==1)inv.RemoveAt(index);
                        else inv[index]=(sourceSlot,id,source.Count-1);
                    }
                    root["expert_recipes"]=JsonSerializer.SerializeToNode(learned);
                }
                else
                {
                    if(!learned.Contains(id)||r.Output.Length!=2||!PayMaterials(inv,r.Cost,quantity))return null;
                    int output=r.Output[0],count=checked(r.Output[1]*quantity);
                    if(!ReceiveProduct(row,inv,output,count))return null;
                    Professions.Gain(root,row.Level,quantity);
                }
                break;
            default:return null;
        }
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),inv));
    }
}
