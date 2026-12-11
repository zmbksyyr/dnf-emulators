using System.Linq;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow SpendRevivalCoin(CharRow expected){
  var inv=GetInventory(expected);long coins=inv.Where(i=>i.ItemId==1).Sum(i=>i.Count);if(coins<=0)return null;
  inv.RemoveAll(i=>i.ItemId==1);if(coins>1)inv.Add((1,1,coins-1));
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 } public CharRow SpendWisdomStones(CharRow expected){
  var inv=GetInventory(expected);if(inv.Where(i=>i.ItemId==10312874).Sum(i=>i.Count)<18)return null;
  long left=18;foreach(var item in inv.Where(i=>i.ItemId==10312874).OrderBy(i=>i.Slot).ToArray()){var take=System.Math.Min(left,item.Count);inv.Remove(item);if(item.Count>take)inv.Add((item.Slot,item.ItemId,item.Count-take));left-=take;if(left==0)break;}
  return CommitCharacterState(expected,WithInventory(expected.StateJson,inv));
 }}
