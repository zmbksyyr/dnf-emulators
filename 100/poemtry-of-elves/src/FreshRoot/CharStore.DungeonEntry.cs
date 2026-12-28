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
 // V34 [material] only. Unopened boxes are never entry currency.
 private static readonly HashSet<long> WisdomConsumablePasses=new(){
  10314853,490014431,490014522,490014642,490015848,490016453,490016544,490016603,490016678,490016935,
  490016970,490017093,490017222,490017349,490017885,490017962,490018095,490018489,490018510,490018558,
  490018698,490019148,490019197,490019307,490019368,490019666,490019801,490019840,490019857,490019904,
  490019921,490020024,490020083,490020096,490020205,490020261,490020321,490020337,490020350,490020365,
  490020391,490020414,490020550,490020674,490020705,490020789,490021146,490021178,490021215,490021262,
  490021340,490021654,490021679,490021731,490021753,490021937,490025470,490705589,490705593,490705656,
  490705715,490705914,490706268,490706296,490706443,490706569,490706622,490706737,490706774,490706878,
  490706882,490707077,490707116,490707174,490707238,490707385,490707457,490707731,490707896,490707915,
  490707971,490708125,490708223,490708257,490708755,490708795,490708824,490710428,490710595,
 };
 private static (int Slot,long ItemId,long Count) GuidePass(List<(int Slot,long ItemId,long Count)> inv,bool wisdom)
 {
  return inv.Where(i=>i.Count>0 && (wisdom
      ? i.ItemId==490022683 || WisdomConsumablePasses.Contains(i.ItemId)
      : IsWatcherPass(i.ItemId)))
   .OrderByDescending(i=>i.ItemId==490022683 || IsWatcherReusablePass(i.ItemId))
   .ThenBy(i=>i.Slot).FirstOrDefault();
 }
 internal static bool HasWisdomPass(CharRow row)=>GuidePass(GetInventory(row),true).ItemId!=0;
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
  var pass=GuidePass(inv,false);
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
