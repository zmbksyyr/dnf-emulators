using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Security.Cryptography;
namespace FreshRoot;
public sealed record PortableCraft(Dictionary<long,int[]> Items,float[][] Rows,float[] Type,float[] Rarity,float[] Rarity100,float[] Cost,float[] Cost100,float[] Weights,float[] Forge,float[] Grade,float[] Grade100,float[] ForgeRare,float[] ForgeRare100){
 public static readonly Lazy<PortableCraft> Rules=new(()=>{
  using var f=typeof(PortableCraft).Assembly.GetManifestResourceStream("FreshRoot.portable-craft.json");
  return JsonSerializer.Deserialize<PortableCraft>(f)!;
 });
 public static bool Applies(int[] rule,int level)=>rule!=null && level>=rule[1] && level<=rule[2];
}
public sealed partial class CharStore {
 public CraftOutcome ForgeWeapon(CharRow row,byte list,int slot,uint item,int source){
  if(row==null||list is not(0 or 3)||WornSlotForEquipment(item)!=11)return null;
  var inv=GetInventory(row);int key=list==3?65536+InternalSlotForActorSlot(slot):slot;
  if(list==3?!GetEquipment(row).Any(x=>x.EquipSlot==11&&key==65547&&x.ItemId==item):!inv.Any(x=>x.Slot==slot&&x.ItemId==item&&x.Count==1))return null;
  var states=GetCraftState(row);var old=states.GetValueOrDefault(key)??new CraftState(item);
  if(!GearSlotsOpen(row,key,source) || RemodelCN.CanRemodel(item) || old.Item!=item||old.Forge<0||old.Forge>=8||old.Type>=128)return null;
  var cfg=PortableCraft.Rules.Value;var mat=inv.FirstOrDefault(x=>x.Slot==source);
  var rule=cfg.Items.GetValueOrDefault(mat.ItemId);
  int level=EquipmentMetadata.Level(item), rarity=EquipmentMetadata.Rarity(item);
  if(level<1||level>100||rarity<0||rarity>7)return null;
  int chance=(int)cfg.Forge[old.Forge*4+2],target=old.Forge+1;
  if(rule!=null){
    if(rule[0] is not (2 or 5)||!PortableCraft.Applies(rule,level)||!ConsumeCraft(inv,source,mat.ItemId,1))return null;
    if(rule[0]==5){target=rule[3];chance=rule[4]*100;if(target<=old.Forge||target>8)return null;}
  }else{
    if(source>=0&&mat.ItemId!=3326)return null;
    int grade=level>=96?level:RepairCatalog.Rule((int)item)?.Grade??-1;
    var grades=level>=96?cfg.Grade100:cfg.Grade;
    int at=-1;
    for(int i=0;i+2<grades.Length;i+=3)if(grades[i]==grade){at=i;break;}
    if(at<0)return null;
    int left=Math.Max(1,(int)Math.Round(grades[at+2]*(level>=96?cfg.ForgeRare100:cfg.ForgeRare)[rarity]*cfg.Forge[old.Forge*4+3]));
    var locks=System.Text.Json.Nodes.JsonNode.Parse(row.StateJson).AsObject();
    foreach(var stack in inv.Where(x=>x.ItemId==3326 && !EpicLocked(locks,x.Slot)).OrderByDescending(x=>x.Slot==source).ToArray()){
      int take=(int)Math.Min(stack.Count,left);if(!ConsumeCraft(inv,stack.Slot,3326,take))return null;
      left-=take;if(left==0)break;
    }
    if(left>0)return null;
  }
  bool success=RandomNumberGenerator.GetInt32(10000)<chance;
  var next=old with{Forge=success?target:old.Forge};states[key]=next;
  var saved=CommitCharacterState(row,WithCraftState(WithInventory(row.StateJson,inv),states));
  return saved==null?null:new(saved,source,inv.FirstOrDefault(x=>x.Slot==source).Count,slot,next,(byte)old.Forge,success?(byte)0:(byte)1,null);
 }
}
