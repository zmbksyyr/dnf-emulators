using System.Collections.Generic;
using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 // 旧存档/旧礼包把道具 1（复活币）放进了普通背包槽；统一合并回 slot 1 的复活币货币行，
 // 否则 ItemMain13 会把它合成到 (1,1,总数) 而普通槽行不再下发，重选角色后图标消失。
 public CharRow NormalizeRevivalCoins(CharRow expected){
  var inv=GetInventory(expected);
  // 42（stackable/cash/coin_general.stk，使用后补充1个复活币）在本客户端不可右键使用，
  // 其他来源/旧存档可能把它发进普通背包槽；与道具 1 一样 1:1 合并成 slot 1 复活币余额。
  var rows=inv.Where(i=>i.ItemId==1||i.ItemId==42).ToArray();
  if(rows.Length==0)return expected;
  if(rows.Length==1&&rows[0].ItemId==1&&rows[0].Slot==1)return expected;
  long total=rows.Sum(i=>i.Count);
  inv.RemoveAll(i=>i.ItemId==1||i.ItemId==42);
  if(total>0)inv.Add((1,1,total));
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv))??expected;
 }
 public CharRow? UseRevivalCoinItem(CharRow expected,int slot,long itemId){
  if(itemId is not (1 or 42))return null;
  var inv=GetInventory(expected);int at=inv.FindIndex(i=>i.Slot==slot&&i.ItemId==itemId&&i.Count>0);if(at<0)return null;
  var item=inv[at];if(item.Count>1)inv[at]=(slot,itemId,item.Count-1);else inv.RemoveAt(at);
  long total=checked(inv.Where(i=>i.ItemId==1||i.ItemId==42).Sum(i=>i.Count)+1);
  inv.RemoveAll(i=>i.ItemId==1||i.ItemId==42);if(total>0)inv.Add((1,1,total));
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 }
 public CharRow SpendRevivalCoin(CharRow expected){
  var inv=GetInventory(expected);long coins=inv.Where(i=>i.ItemId==1).Sum(i=>i.Count);if(coins<=0)return null;
  inv.RemoveAll(i=>i.ItemId==1);if(coins>1)inv.Add((1,1,coins-1));
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 } // 时间引导石：永久 10312874 + 各活动 [期限] 变体（客户端入场条件按全部持有量合计，服务端必须一致）。
 private static readonly System.Collections.Generic.HashSet<long> WisdomStoneIds = new System.Collections.Generic.HashSet<long> {
  10312874,10314145,10314228,10315205,10315243,10315254,10315505,10315826,10315949,10317334,10318382,10318890,
  10319281,10319630,10320044,10320457,10320925,10320990,490014577,490014608,490014609,490014610,490014611,490014612,
  490014613,490014726,490014735,490014778,490016281,490016304,490016305,490016306,490016307,490016308,490016309,490016310,
  490016311,490016312,490016313,490016314,490016315,490016542,490016796,490016800,490016839,490017759,490018322,490018532,
  490018536,490018540,490018705,490018946,490018947,490018948,490018949,490018950,490018951,490018952,490018953,490018954,
  490018955,490018956,490019981,490020640,490020680,490020754,490021143,490021232,490021321,490021740,490021741,490021774,
  490022032,490022159,490022513,490022559,490022995,490023434,490023487,490023488,490023489,490023490,490023491,490023492,
  490023640,490023697,490023775,490024519,490024535,490024536,490024537,490024538,490024539,490024540,490024541,490024542,
  490024543,490024544,490024545,490025126,490025793,490705526,490705561,490705624,490705640,490705660,490706031,490706292,
  490706639,490706640,490707008,490708185,490709084,490709114,490709463,490709797,490710167,490710429
 };
 public static bool IsWisdomStone(long itemId)=>WisdomStoneIds.Contains(itemId);
 // 按“期限优先、永久10312874最后”的顺序消耗任意时间引导石变体，数量不足时不修改背包。
 internal static bool ConsumeWisdomStones(List<(int Slot,long ItemId,long Count)> inv,int amount){
  if(amount<=0)return true;
  long left=amount;
  foreach(var item in inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)&&i.Count>0).OrderBy(i=>i.ItemId==10312874?1:0).ThenBy(i=>i.Slot).ToArray()){
   int at=inv.FindIndex(i=>i.Slot==item.Slot&&i.ItemId==item.ItemId);
   if(at<0)continue;
   var live=inv[at];long take=System.Math.Min(left,live.Count);
   if(live.Count>take)inv[at]=(live.Slot,live.ItemId,live.Count-take);else inv.RemoveAt(at);
   left-=take;if(left==0)return true;
  }
  return left==0;
 }
 public static long WisdomStoneCount(CharRow row)=>GetInventory(row).Where(i=>WisdomStoneIds.Contains(i.ItemId)).Sum(i=>i.Count);
 public CharRow SpendWisdomStones(CharRow expected){
  var inv=GetInventory(expected);if(inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)).Sum(i=>i.Count)<18)return null;
  // 优先消耗期限石（非 10312874），再消耗永久石，避免浪费。
  long left=18;foreach(var item in inv.Where(i=>WisdomStoneIds.Contains(i.ItemId)).OrderBy(i=>i.ItemId==10312874?1:0).ThenBy(i=>i.Slot).ToArray()){var take=System.Math.Min(left,item.Count);inv.Remove(item);if(item.Count>take)inv.Add((item.Slot,item.ItemId,item.Count-take));left-=take;if(left==0)break;}
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 }}
