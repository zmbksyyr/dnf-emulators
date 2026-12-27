using System;using System.Collections.Generic;using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 // 裂缝注视者 / 终末的引导入场：27 个时间引导石，或 1 个裂缝注视者通行证（可重复使用的不消耗）；进场扣 8 疲劳，最低需 1 点。
 public const int WatcherEntryTicketCost=27;
 public const int WatcherEntryFatigue=8;
 public const int WatcherMinimumFatigue=1;
 public const int WatcherMinimumLevel=100;
 public const uint WatcherUnlockQuest=12483;
 private static readonly HashSet<long> WatcherReusablePasses=new(){
  490023670,490024918,490025194,490025380,490025679,490026291
 };
 private static readonly HashSet<long> WatcherConsumablePasses=new(){
  490023038,490023357,490023471,490023591,490023643,490024483,490024867,490025331,490025461,
  490709243,490709286,490709331,490709378,490709467,490709597,490709986,490709994,490710281,
  490710377,490710435,490710654,490710940
 };
 public static bool IsWatcherPass(long itemId)=>WatcherReusablePasses.Contains(itemId)||WatcherConsumablePasses.Contains(itemId);
 public static bool IsWatcherReusablePass(long itemId)=>WatcherReusablePasses.Contains(itemId);
 public sealed record WatcherEntrySpend(CharRow Row,string Source,long ItemId,long Count,bool Reusable);
 public static string? WatcherEntryBlockReason(CharRow? row){
  if(row==null)return "角色数据异常";
  if(row.Level<WatcherMinimumLevel)return "角色等级不足100级";
  if(!GetCompletedQuests(row).Contains(WatcherUnlockQuest))return "需要完成[裂缝注视者]被蚕食的裂缝任务";
  return null;
 }
 public WatcherEntrySpend? SpendWatcherEntry(CharRow expected){
  if(expected==null)return null;
  int fatigue=GetFatigue(expected);
  if(fatigue<WatcherMinimumFatigue)return null;
  var inv=GetInventory(expected);
  string source;long usedItem,usedCount;bool reusable=false;
  var pass=inv.Where(i=>IsWatcherPass(i.ItemId)&&i.Count>0).OrderBy(i=>i.Slot).FirstOrDefault();
  if(pass.ItemId!=0){
   if(WatcherReusablePasses.Contains(pass.ItemId)){source="pass-reusable";usedItem=pass.ItemId;usedCount=0;reusable=true;}
   else{
    int at=inv.IndexOf(pass);
    if(pass.Count<=1)inv.RemoveAt(at);else inv[at]=(pass.Slot,pass.ItemId,pass.Count-1);
    source="pass";usedItem=pass.ItemId;usedCount=1;
   }
  }else{
   if(inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)).Sum(i=>i.Count)<WatcherEntryTicketCost)return null;
   long left=WatcherEntryTicketCost;long firstItem=0;
   foreach(var item in inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)&&i.Count>0).OrderBy(i=>i.ItemId==10312874?1:0).ThenBy(i=>i.Slot).ToArray()){
    long take=Math.Min(left,item.Count);int at=inv.IndexOf(item);
    if(item.Count>take)inv[at]=(item.Slot,item.ItemId,item.Count-take);else inv.RemoveAt(at);
    if(firstItem==0)firstItem=item.ItemId;
    left-=take;if(left==0)break;
   }
   if(left!=0)return null;
   source="stones";usedItem=firstItem;usedCount=WatcherEntryTicketCost;
  }
  int after=ApplyFatigueCost(fatigue,WatcherEntryFatigue);
  string state=WithFatigue(WithInventory(expected.StateJson,inv),after);
  var saved=CommitCharacterState(expected,state);
  return saved==null?null:new WatcherEntrySpend(saved,source,usedItem,usedCount,reusable);
 }
}
