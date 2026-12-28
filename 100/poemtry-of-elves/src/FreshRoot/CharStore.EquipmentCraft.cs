using System;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Text.Json.Nodes;using System.IO.Compression;
namespace FreshRoot;
public static class EquipmentCraftCatalog {
 public sealed record Config(Dictionary<long,int[]> Books,Dictionary<long,int> Purify,Dictionary<long,int[]> Tickets,float[][] Rows,float[] Type,float[] Rarity,float[] Rarity100,float[] Cost,float[] Cost100,float[] Bonus);
 public static readonly Lazy<Config> Data=new(()=>{using var f=PvfAssetCache.Open("FreshRoot.equipment-craft.json.gz");using var z=new GZipStream(f,CompressionMode.Decompress);return JsonSerializer.Deserialize<Config>(z)!;});
}
public sealed partial class CharStore {
 // 强化券：PVF 脚本为 [equipment reinforcement ticket] <等级> <成功率> `fixed` <-1>，
 // 这里只登记服务端会发放的几种。`fixed` 表示成功后把强化等级直接设为 <等级>（覆盖原强化等级），
 // 失败则保持不变。这几种券都没有 [check usable itemlevel] 等级限制。
 public static readonly System.Collections.ObjectModel.ReadOnlyDictionary<long,(int Level,int Percent)> ReinforceTickets=new(new Dictionary<long,(int,int)>{{10305815L,(10,100)},{10316114L,(10,90)},{10316123L,(10,10)}});
 public sealed record CraftState(long Item,int Type=0,int Value=0,int Upgrade=0,uint Quality=0,string Myth="",string Gems="",uint[]? Emblems=null,uint EnchantCard=0,uint TitleRoll=0,int Forge=0,ushort TitleTable=0,ushort TitleOption=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Inherited=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] FusionPart? Fusion=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool BoundByWear=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte EnchantStage=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool NoDisassembly=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool NoEpicExchange=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long GrowthUntil=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte PrivilegeLease=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool PurifiedSoul=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Reinforce11=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Reinforce12=0,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long QuestSource=0);
 public sealed record FusionPart(uint Item,CraftState? Source,int? Durability,string? Unsealed,string? Options);
 public static Dictionary<int,CraftState> GetCraftState(CharRow row){if(row==null)return new();var values=JsonNode.Parse(row.StateJson)?["equipment_craft"]?.Deserialize<Dictionary<int,CraftState>>()??new();
 foreach(var (key,c) in values.ToArray())if(c.TitleRoll!=0)values[key]=c with{TitleTable=(ushort)c.TitleRoll,TitleOption=(ushort)(c.TitleRoll>>16),TitleRoll=0};
 return values;}
 private static string WithCraftState(string state,Dictionary<int,CraftState> values){var root=JsonNode.Parse(state)!.AsObject();root["equipment_craft"]=JsonSerializer.SerializeToNode(values);return root.ToJsonString();}
 private static string ForgetMissingCraft(string state,List<(int Slot,long ItemId,long Count)> inv){var row=new CharRow(0,"",0,"",1,0,state);var all=GetCraftState(row);foreach(var key in all.Keys.Where(k=>k<65536&&!inv.Any(i=>i.Slot==k&&i.ItemId==all[k].Item)).ToArray())all.Remove(key);return WithCraftState(state,all);}
 private static string MoveCraftRecords(string state,int src,int dst,bool swap){var row=new CharRow(0,"",0,"",1,0,state);var all=GetCraftState(row);all.TryGetValue(src,out var a);all.TryGetValue(dst,out var b);all.Remove(src);all.Remove(dst);if(a!=null)all[dst]=a;if(swap&&b!=null)all[src]=b;state=WithCraftState(state,all);var ca=GetChangeAbility(row);ca.TryGetValue(src,out var caA);ca.TryGetValue(dst,out var caB);if(caA!=null||caB!=null){state=WithoutChangeAbility(WithoutChangeAbility(state,src),dst);if(caA!=null)state=WithChangeAbility(state,dst,caA.Item,caA.Packed);if(swap&&caB!=null)state=WithChangeAbility(state,src,caB.Item,caB.Packed);}return state;}
 private static bool ConsumeCraft(List<(int Slot,long ItemId,long Count)> inv,int slot,long item,int count){int at=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==item&&i.Count>=count);if(at<0)return false;var old=inv[at];inv.RemoveAt(at);if(old.Count>count)inv.Add((old.Slot,item,old.Count-count));return true;}
 public sealed record CraftOutcome(CharRow Row,int BookSlot,long Remaining,int TargetSlot,CraftState State,byte Previous=0,byte Result=0,List<(ushort Slot,uint Item,uint Count)> Returns=null);
 public CraftOutcome UseAmplifyBook(CharRow expected,byte action,int targetSlot,uint targetItem,int bookSlot,uint bookItem,byte choice){
  if(expected==null)return null;
  var cfg=EquipmentCraftCatalog.Data.Value;
  bool targeted=action==2&&TargetedAmplifyBooks.Contains(bookItem);
  var rule=System.Array.Empty<int>();
  if(!targeted&&(!cfg.Books.TryGetValue(bookItem,out rule)||action!=rule[0]))return null;
  var inv=GetInventory(expected);if(!inv.Any(i=>i.Slot==targetSlot&&i.ItemId==targetItem&&i.Count==1)||EquipmentMetadata.Level(targetItem)<55||EquipmentMetadata.Rarity(targetItem)<2||WornSlotForEquipment(targetItem) is <11 or 17 or >23)return null;
  var states=GetCraftState(expected);var old=states.GetValueOrDefault(targetSlot)??new CraftState(targetItem);if(old.Item!=targetItem || RemodelCN.CanRemodel(targetItem) || !GearSlotsOpen(expected,targetSlot,bookSlot))return null;
  if(targeted){
   // 黄金增幅书系列（定向扭转）：choice=1..4 必须与原有属性不同；未净化的异界气息装备(Type>=128)不可使用；
   // 覆盖原有强化/增幅等级，按 PVF [amplification random value] 权重随机增幅等级。
   if(choice is <1 or >4||old.Type is <0 or >4||old.Type==choice||!ConsumeCraft(inv,bookSlot,bookItem,1))return null;
   var targetedNext=old with{Type=choice,Upgrade=TargetedAmplifyBooks.Roll(bookItem)};states[targetSlot]=targetedNext;
   var targetedRow=CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),states));
   return targetedRow==null?null:new(targetedRow,bookSlot,inv.Where(i=>i.Slot==bookSlot).Sum(i=>i.Count),targetSlot,targetedNext);
  }
  if(action==0&&(old.Type!=0||old.Upgrade!=0)||action==1&&(old.Type is <1 or >4||old.Upgrade>rule[3]))return null;
  int type=rule[1]==5?choice:rule[1]==6?System.Security.Cryptography.RandomNumberGenerator.GetInt32(1,5):rule[1];if(type is <1 or >4||type==old.Type)return null;
  if(rule[1] is >=1 and <=4&&choice!=0&&choice!=type)return null;
  if(!ConsumeCraft(inv,bookSlot,bookItem,rule[2]))return null;var next=old with{Type=type};states[targetSlot]=next;
  var row=CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),states));return row==null?null:new(row,bookSlot,inv.Where(i=>i.Slot==bookSlot).Sum(i=>i.Count),targetSlot,next);
 }
 public CraftOutcome UseReinforceTicket(CharRow expected,byte list,int targetSlot,uint targetItem,int materialSlot){
  if(expected==null||list is not (0 or 3))return null;int internalSlot=list==3?InternalSlotForActorSlot(targetSlot):targetSlot;int key=list==3?65536+internalSlot:targetSlot;
  var inv=GetInventory(expected);bool exists=list==0?inv.Any(i=>i.Slot==targetSlot&&i.ItemId==targetItem&&i.Count==1):GetEquipment(expected).Any(i=>i.EquipSlot==internalSlot&&i.ItemId==targetItem);if(!exists)return null;
  var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);if(!ReinforceTickets.TryGetValue(material.ItemId,out var rule)){
   var ticket=PortableCraft.Rules.Value.Items.GetValueOrDefault(material.ItemId);
   if(ticket==null||ticket[0]!=6||ticket[3]>31||!PortableCraft.Applies(ticket,EquipmentMetadata.Level(targetItem)))return null;
   rule=(ticket[3],ticket[4]);
  }
  if(EquipmentMetadata.Level(targetItem)<=0||WornSlotForEquipment(targetItem) is <11 or 17 or >23)return null;
  var states=GetCraftState(expected);var old=states.GetValueOrDefault(key)??new CraftState(targetItem);if(old.Item!=targetItem || RemodelCN.CanRemodel(targetItem) || !GearSlotsOpen(expected,key,materialSlot))return null;
  // Do not amplify, overwrite cursed equipment or downgrade existing upgrades.
  if(old.Type!=0 || old.Upgrade>=rule.Level)return null;
  if(!ConsumeCraft(inv,materialSlot,material.ItemId,1))return null;
  bool success=rule.Percent>=100||System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)<rule.Percent;
  var next=success?old with{Upgrade=rule.Level}:old;if(success)states[key]=next;
  var row=CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),states));return row==null?null:new(row,materialSlot,inv.Where(i=>i.Slot==materialSlot).Sum(i=>i.Count),targetSlot,next,(byte)old.Upgrade,success?(byte)0:(byte)1,null);
 }
 public CraftOutcome PurifyEquipment(CharRow expected,int targetSlot,uint targetItem,int materialSlot){
  var inv=GetInventory(expected);if(!inv.Any(i=>i.Slot==targetSlot&&i.ItemId==targetItem&&i.Count==1))return null;var states=GetCraftState(expected);var old=states.GetValueOrDefault(targetSlot);if(!GearSlotsOpen(expected,targetSlot,materialSlot)||old==null||old.Item!=targetItem||old.Type is <129 or >132)return null;
  var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);if(!EquipmentCraftCatalog.Data.Value.Purify.TryGetValue(material.ItemId,out int count)||!ConsumeCraft(inv,materialSlot,material.ItemId,count))return null;
  var next=old with{Type=old.Type&127};states[targetSlot]=next;var row=CommitCharacterState(expected,WithCraftState(WithInventory(expected.StateJson,inv),states));return row==null?null:new(row,materialSlot,inv.Where(i=>i.Slot==materialSlot).Sum(i=>i.Count),targetSlot,next);
 }
 private static float rarityWeight(int rarity)=>rarity switch{2=>1f,3=>1.2f,4 or 7=>1.5f,5=>1f,6=>1.3f,_=>0f};
 public CraftOutcome AmplifyEquipment(CharRow expected,byte method,byte list,int targetSlot,uint targetItem,int materialSlot,int protection=-1){
  if(expected==null||list is not (0 or 3))return null;int internalSlot=list==3?InternalSlotForActorSlot(targetSlot):targetSlot;int key=list==3?65536+internalSlot:targetSlot;
  var inv=GetInventory(expected);bool exists=list==0?inv.Any(i=>i.Slot==targetSlot&&i.ItemId==targetItem&&i.Count==1):GetEquipment(expected).Any(i=>i.EquipSlot==internalSlot&&i.ItemId==targetItem);if(!exists)return null;
  var states=GetCraftState(expected);var old=states.GetValueOrDefault(key)??new CraftState(targetItem);if(old.Item!=targetItem || RemodelCN.CanRemodel(targetItem) || !GearSlotsOpen(expected,key,materialSlot,protection))return null;if(method>1||old.Upgrade>=31||old.Upgrade<0||(method==1?old.Type is <1 or >4:old.Type!=0))return null;
  var normal=PortableCraft.Rules.Value;
  int equipLevel=EquipmentMetadata.Level(targetItem);
  if(WornSlotForEquipment(targetItem) is <11 or >23 || equipLevel is <1 or >100)return null;
  var guard=inv.FirstOrDefault(i=>i.Slot==protection);
  if(protection!=-1 && (protection<0||!normal.Items.TryGetValue(guard.ItemId,out var pr)||pr[0]!=3+method||!PortableCraft.Applies(pr,equipLevel)))return null;
  var cfg=EquipmentCraftCatalog.Data.Value;var material=inv.FirstOrDefault(i=>i.Slot==materialSlot);int nextLevel=old.Upgrade;int gold=0;byte result=0;bool destroyed=false;var returns=new List<(ushort Slot,uint Item,uint Count)>();
  if(method==1&&cfg.Tickets.TryGetValue(material.ItemId,out var ticket)){if(EquipmentMetadata.Level(targetItem)<ticket[2]||EquipmentMetadata.Level(targetItem)>ticket[3]||ticket[0]<=old.Upgrade)return null;if(!ConsumeCraft(inv,materialSlot,material.ItemId,1))return null;bool success=System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)<ticket[1];nextLevel=success?ticket[0]:old.Upgrade;result=success?(byte)0:(byte)1;}
  else {
   var rule=method==0?normal.Rows[old.Upgrade]:cfg.Rows[old.Upgrade];int slot=list==3?internalSlot:WornSlotForEquipment(targetItem);int typeIndex=slot==24?0:ActorSlotForEquipSlot(slot)-(ActorSlotForEquipSlot(slot)>24?13:12);int rarity=EquipmentMetadata.Rarity(targetItem),level=EquipmentMetadata.Level(targetItem);bool high=level>=96;int costIndex=high?level-96:(RepairCatalog.Rule((int)targetItem)?.Grade??-1);var costs=method==0?(high?normal.Cost100:normal.Cost):(high?cfg.Cost100:cfg.Cost);if(costIndex<0||costIndex>=costs.Length||typeIndex<0||typeIndex>=cfg.Type.Length||rarity<0||rarity>=8)return null;
   int Round(float f)=>(int)(f+0.5f);gold=Round(costs[costIndex]*(method==0?normal.Type:cfg.Type)[typeIndex]);
   gold=Round(gold*(method==0?(high?normal.Rarity100:normal.Rarity):(high?cfg.Rarity100:cfg.Rarity))[rarity]);
   if(method==0)gold=Round(gold*normal.Weights[3*Math.Min(old.Upgrade,normal.Weights.Length/3-1)+(slot==11?1:2)]);
   if(normal.Items.TryGetValue(material.ItemId,out var tool)){
    if(tool[0]!=method||!PortableCraft.Applies(tool,level)||old.Upgrade<tool[3]||old.Upgrade>tool[4]||!ConsumeCraft(inv,materialSlot,material.ItemId,1))return null;
    gold=0;
   }else{
   if(gold<=0||GetGold(expected)<gold)return null;
   uint item=(uint)rule[14];int count=(int)rule[15];if(materialSlot>=0&&material.ItemId!=item)return null;if(inv.Where(i=>i.ItemId==item).Sum(i=>i.Count)<count)return null;
   var locks=JsonNode.Parse(expected.StateJson).AsObject();
   int left=count;foreach(var m in inv.Where(i=>i.ItemId==item && !EpicLocked(locks,i.Slot)).OrderBy(i=>i.Slot==materialSlot?0:1).ThenBy(i=>i.Slot).ToArray()){int n=(int)Math.Min(left,m.Count);if(n<=0 || !ConsumeCraft(inv,m.Slot,item,n))return null;left-=n;if(left==0)break;}if(left!=0)return null;
   }
   if(protection==-1 && rule[slot==11?10:12]==3 &&
      (old.Fusion!=null || old.NoDisassembly || ProjectSkillSwitch(expected).Rows.Any(x=>x.List==list && x.Slot==targetSlot)))return null;
   if(protection!=-1&&rule[slot==11?10:12]!=3)return null;
   if(old.Upgrade>=10&&protection==-1){int empty=0;foreach(uint r in new uint[]{3243,3244})if(inv.All(i=>i.ItemId!=r)){var range=CategoryRange(r);if(FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End)<0)return null;empty++;}if(empty>0){var range=CategoryRange(3243);if(Enumerable.Range(range.Start,range.End-range.Start+1).Count(i=>inv.All(x=>x.Slot!=i))<empty)return null;}}
   bool weapon=slot==11;int failure=(int)rule[weapon?8:9];bool success=System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000)>=failure;if(success)nextLevel++;
   else {int penalty=(int)rule[weapon?10:12],loss=(int)rule[weapon?11:13];if(penalty==3&&protection!=-1){
     if(!ConsumeCraft(inv,protection,guard.ItemId,1))return null;
     penalty=2;loss=old.Upgrade;
    }
    destroyed=penalty==3;nextLevel=destroyed?0:penalty==2?Math.Max(0,old.Upgrade-loss):old.Upgrade;result=destroyed?(byte)3:penalty==2?(byte)2:(byte)1;}
  }
  var next=old with{Upgrade=nextLevel};if(destroyed)states.Remove(key);else states[key]=next;
  var equipment=GetEquipment(expected).ToList();if(destroyed){if(list==0)inv.RemoveAll(i=>i.Slot==targetSlot);else equipment.RemoveAll(i=>i.EquipSlot==internalSlot);
   int attempted=old.Upgrade+1;float weight=rarityWeight(EquipmentMetadata.Rarity(targetItem));int quantity=(int)((attempted-10)*(attempted-10)*weight);
   if(attempted>10&&quantity>0)foreach(uint item in new uint[]{3243,3244}){int at=inv.FindIndex(i=>i.ItemId==item);int slot;if(at>=0){var m=inv[at];slot=m.Slot;inv[at]=(slot,item,m.Count+quantity);}else{var range=CategoryRange(item);slot=FirstFreeSlot(inv.Select(i=>i.Slot).ToHashSet(),range.Start,range.End);if(slot<0)return null;inv.Add((slot,item,quantity));}returns.Add(((ushort)slot,item,(uint)quantity));}
  }
  var root=JsonNode.Parse(expected.StateJson).AsObject();
  if(destroyed)ClearBagPosition(root,expected,key,false);
  string state=WithGold(WithCraftState(WithInventory(WithEquipment(root.ToJsonString(),equipment),inv),states),GetGold(expected)-gold);var saved=CommitCharacterState(expected,state);return saved==null?null:new(saved,materialSlot,inv.Where(i=>i.Slot==materialSlot).Sum(i=>i.Count),targetSlot,next,(byte)old.Upgrade,result,returns);
 }
}
