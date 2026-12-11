using System;using System.IO;using System.Collections.Generic;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] TalismanRow(CharStore.TalismanItem item){var row=new byte[153];BitConverter.GetBytes((ushort)item.Slot).CopyTo(row,0);BitConverter.GetBytes(item.Item).CopyTo(row,2);BitConverter.GetBytes(1u).CopyTo(row,6);item.Sockets.CopyTo(row,114);return row;}
 private static byte[] TalismanInventory(CharRow row){var items=CharStore.GetTalismanItems(row);var data=new List<byte>{46};Wire.PutU16(data,(ushort)items.Count);foreach(var item in items.OrderBy(i=>i.Slot))data.AddRange(TalismanRow(item));return data.ToArray();}
 private async Task HandleGuideTalismanBoxAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=4||BitConverter.ToUInt16(body,0)!=0){await SendAsync(stream,s,1,27,Packets.Fail(1),"talisman-box-rejected27");return;}
  int sourceSlot=BitConverter.ToUInt16(body,2);var result=_store.OpenGuideTalismanBox(s.Selected,sourceSlot);
  if(result.Row==null){await SendAsync(stream,s,1,27,Packets.Fail(1),"talisman-box-rejected27");return;}
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)sourceSlot);ack.AddRange(TalismanRow(result.Reward));Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,27,ack.ToArray(),"talisman-box-open27");
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(sourceSlot,result.Remaining>0?490014161:uint.MaxValue,result.Remaining),"talisman-box-consumed14");
  await SendAsync(stream,s,0,13,TalismanInventory(result.Row),"talisman-box-inventory46");
 }
 private static bool IsTalismanMove(byte srcList,ushort srcSlot,byte dstList,ushort dstSlot){
  // DIAG talisman-move: 穿戴 46 → 3/17，槽位 34–36（dstSlot==65535 为自动穿戴，取第一个空护石栏）；卸下 3/17 → 46，槽位 34–36。
  if(srcList==46&&(dstList==3||dstList==17)&&(dstSlot==ushort.MaxValue||(dstSlot>=34&&dstSlot<=36)))return true;
  if(dstList==46&&(srcList==3||srcList==17)&&srcSlot>=34&&srcSlot<=36)return true;
  return false;
 }
 private static byte[] TalismanWorn14(CharStore.TalismanItem worn){var data=new List<byte>{3};Wire.PutU16(data,1);data.AddRange(TalismanRow(worn));return data.ToArray();}
 private static byte[] TalismanWorn14Empty(int wornSlot){var data=new List<byte>{3};Wire.PutU16(data,1);var row=new byte[153];BitConverter.GetBytes((ushort)wornSlot).CopyTo(row,0);BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(row,2);BitConverter.GetBytes(0u).CopyTo(row,6);data.AddRange(row);return data.ToArray();}
 private MoveOutcome MoveTalisman(GameSession s,byte srcList,ushort srcSlot,byte dstList,ushort dstSlot,uint moveCount){
  var selected=s.Selected;
  if(moveCount>1)return MoveFail("talisman move count > 1");
  bool isUnequip=(srcList==3||srcList==17);
  int wornSlot=isUnequip?srcSlot:dstSlot;
  int bagSlot=isUnequip?dstSlot:srcSlot;
  var bag=CharStore.GetTalismanItems(selected);
  var worn=CharStore.GetWornTalismans(selected);
  var wornItem=worn.FirstOrDefault(t=>t.Slot==wornSlot);
  if(!isUnequip&&dstSlot==ushort.MaxValue){
   wornSlot=Enumerable.Range(34,3).FirstOrDefault(i=>worn.All(t=>t.Slot!=i),-1);
   if(wornSlot<0)return MoveFail("no free talisman slot");
   wornItem=null;
  }
  if(isUnequip&&dstSlot==ushort.MaxValue){
   if(wornItem==null)return MoveFail("auto-unequip from an empty talisman slot");
   bagSlot=Enumerable.Range(0,80).FirstOrDefault(i=>bag.All(b=>b.Slot!=i),-1);
   if(bagSlot<0)return MoveFail("talisman bag is full");
  }
  if(bagSlot<0||bagSlot>79)return MoveFail($"talisman bag slot {bagSlot} out of range 0..79");
  var incoming=bag.FirstOrDefault(t=>t.Slot==bagSlot);
  if(incoming==null&&wornItem==null)return MoveFail("both talisman slots are empty");
  if(incoming!=null&&!CharStore.IsTalisman(incoming.Item))return MoveFail($"item {incoming.Item} is not a talisman");
  if(incoming!=null)bag.Remove(incoming);
  if(wornItem!=null)worn.Remove(wornItem);
  if(incoming!=null)worn.Add(new CharStore.TalismanItem(wornSlot,incoming.Item,incoming.Sockets));
  if(wornItem!=null)bag.Add(new CharStore.TalismanItem(bagSlot,wornItem.Item,wornItem.Sockets));
  var saved=_store.CommitTalismanMove(selected,bag,worn);
  if(saved==null)return MoveFail("persist failed");
  ushort dstSlotOut=isUnequip?(ushort)bagSlot:(ushort)wornSlot;
  long itemId=incoming!=null?incoming.Item:wornItem.Item;
  _log.Write($"DIAG op19-talisman-move id={selected.Id} src={srcList}:{srcSlot} dst={dstList}:{dstSlot} item={itemId} wornSlot={wornSlot} bagSlot={bagSlot}");
  return new MoveOutcome(Ok:true,"",itemId,1u,dstSlotOut,MainBagChanged:false,WornChanged:false,new List<int>());
 }
}
