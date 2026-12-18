using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow SpendRevivalCoin(CharRow expected){
  var inv=GetInventory(expected);long coins=inv.Where(i=>i.ItemId==1).Sum(i=>i.Count);if(coins<=0)return null;
  inv.RemoveAll(i=>i.ItemId==1);if(coins>1)inv.Add((1,1,coins-1));
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 }
 // 时间引导石：永久 10312874 + 各活动 [期限] 变体（客户端入场条件按全部持有量合计，服务端必须一致）。
 private static readonly System.Collections.Generic.HashSet<long> WisdomStoneIds = new System.Collections.Generic.HashSet<long> {
  10312874,490014577,490014608,490014609,490014610,490014611,490014612,490014613,490014726,490014735,
  490016304,490016305,490016306,490016307,490016308,490016309,490016310,490016311,490016312,490016313,
  490016314,490016315,490016542,490016796,490016800,490016839,490017759,490018322,490018532,490018536,
  490018540,490018946,490018947,490018948,490018949,490018950,490018951,490018952,490018953,490018954,
  490018955,490018956,490019981,490020640,490020680,490020754,490021143,490021232,490021321,490021740,
  490021741,490021774,490022032,490022159,490022513,490022559,490022995,490023434,490023487,490023488,
  490023489,490023490,490023491,490023492,490023640,490023697,490023775,490024519,490024535,490024536,
  490024537,490024538,490024539,490024540,490024541,490024542,490024543,490024544,490024545,490025126,
  490025793,490705526,490705561,490705624,490705640,490705660,490706031,490706292,490706639,490706640,
  490707008,490708185,490709084,490709114,490709463,490709797,490710167,490710429
 };
 public static bool IsWisdomStone(long itemId)=>WisdomStoneIds.Contains(itemId);
 public static long WisdomStoneCount(CharRow row)=>GetInventory(row).Where(i=>WisdomStoneIds.Contains(i.ItemId)).Sum(i=>i.Count);
 public CharRow SpendWisdomStones(CharRow expected){
  var inv=GetInventory(expected);if(inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)).Sum(i=>i.Count)<18)return null;
  // 优先消耗期限石（非 10312874），再消耗永久石，避免浪费。
  long left=18;foreach(var item in inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)).OrderBy(i=>i.ItemId==10312874?1:0).ThenBy(i=>i.Slot).ToArray()){var take=System.Math.Min(left,item.Count);inv.Remove(item);if(item.Count>take)inv.Add((item.Slot,item.ItemId,item.Count-take));left-=take;if(left==0)break;}
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 }}