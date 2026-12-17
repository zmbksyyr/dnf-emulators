using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] MedalInventory(CharRow row){var data=new List<byte>{38};var items=CharStore.GetMedals(row);Wire.PutU16(data,(ushort)items.Count);foreach(var i in items.OrderBy(i=>i.Slot)){var r=new byte[153];BitConverter.GetBytes((ushort)i.Slot).CopyTo(r,0);BitConverter.GetBytes((uint)i.Item).CopyTo(r,2);BitConverter.GetBytes(MedalDaphne.Data.Value.Flags.ContainsKey(i.Item)?999999998u:(uint)i.Count).CopyTo(r,6);if(i.Gems.Length==16)Convert.FromHexString(i.Gems).CopyTo(r,101);data.AddRange(r);}return data.ToArray();}
 private MoveOutcome MoveMedalItemspace(GameSession s,byte from,ushort source,byte to,ushort target,uint count){
  if(count>1)return MoveFail("medal stack move not permitted");var old=CharStore.GetMedals(s.Selected);var item=from==38?old.FirstOrDefault(i=>i.Slot==source)?.Item??0:CharStore.GetEquipment(s.Selected).FirstOrDefault(i=>i.EquipSlot==32).ItemId;
  var row=_store.MoveMedal(s.Selected,from==17?(byte)3:from,source,to==17?(byte)3:to,target);if(row==null)return MoveFail("medal target/source invalid");ApplyTicketRow(s,row);
  ushort dst=target;if(target==ushort.MaxValue)dst=to==3||to==17?(ushort)32:(ushort)CharStore.GetMedals(row).First(i=>old.All(o=>o.Slot!=i.Slot)).Slot;
  return new MoveOutcome(true,"",item,1,dst,false,from!=38||to!=38,new());
 }
 private async Task HandleMedalGemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==11?_store.AttachGem(s.Selected,BitConverter.ToUInt32(body,0),BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6),body[10]):null;
  if(row==null){await SendAsync(stream,s,1,op,Packets.Fail(1),"medal-gem-rejected");return;}ApplyTicketRow(s,row);await SendAsync(stream,s,0,13,MedalInventory(row),"medal-gem-bag13");await SendAsync(stream,s,0,14,Packets.WornUpdate14(32,32,CharStore.GetEquipment(row).First(e=>e.EquipSlot==32).ItemId),"medal-gem-worn14");await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"medal-gem-actor2");await SendAsync(stream,s,1,op,new byte[]{1},"medal-gem-success");
 }
 // C707 商店限购次数查询：打开 NPC 商店/重选角色后客户端查询，回 4 张限购表（0/1角色 2/3账号）。
 private async Task HandleShopPurchaseCountAsync(Stream stream,GameSession s,byte[] body){
  if(s.Selected==null||body.Length is not (4 or 8)||(body.Length==8&&BitConverter.ToUInt32(body,4)!=0)){await SendAsync(stream,s,1,707,new byte[]{0,0,0},"shop-count-bad707");return;}
  uint npc=BitConverter.ToUInt32(body,0);var counts=_store.GetNpcShopPurchaseCounts(s.Selected,npc,DateTimeOffset.UtcNow);
  await SendAsync(stream,s,1,707,Packets.ShopPurchaseCounts707(counts),"shop-count-ok707");
  _log.Write($"DIAG shop-count707 char={s.Selected.Id} npc={npc} rows=[{string.Join(",",counts.Select(c=>$"{c.Group}:{c.Product}={c.Purchased}"))}]");
 }
 private async Task HandleDaphneBuyAsync(Stream stream,GameSession s,byte[] body){
  var before=s.Selected;CharStore.NpcBuyResult? result=null;
  if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==17&&body[16]==0){
   uint item=BitConverter.ToUInt32(body,0),qty=BitConverter.ToUInt32(body,4),shop=BitConverter.ToUInt32(body,8),npc=BitConverter.ToUInt32(body,12);
   result=_store.BuyDaphne(before,npc,shop,item,qty)??_store.BuyMiangShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow)??_store.BuyNpcShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow);
   if(result==null)_log.Write($"DIAG npc-buy-rejected npc={npc} shop={shop} item={item} qty={qty}");
   else _log.Write($"DIAG npc-buy-ok npc={npc} shop={shop} item={item} qty={qty} grant={result.Item} slot={result.Slot}");
  }
  if(result==null){await SendAsync(stream,s,1,21,new byte[]{0,4,0},"npc-buy-rejected21");return;}ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};Wire.PutU32(ack,(uint)CharStore.GetGold(result.Row));Wire.PutU32(ack,0);Wire.PutU32(ack,0);Wire.PutU32(ack,(uint)_store.GetCera(result.Row));ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,result.Count).AsSpan(3).ToArray());ack.Add(0);await SendAsync(stream,s,1,21,ack.ToArray(),"daphne-buy21");await SendCraftChangesAsync(stream,s,before);if(JadeInventory.IsCompass(result.Item))await SendCompassesAsync(stream,s);else if(JadeInventory.IsJade(result.Item))await SendJadesAsync(stream,s);await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"daphne-gold14");s.LastCommonInventory45=Packets.CommonInventory45(result.Row);await SendAsync(stream,s,0,13,s.LastCommonInventory45,"daphne-common13");
 }
 private async Task HandleEquipmentEmblemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  CharRow row=null;var before=s.Selected;
  if(CurrentPlayer(s)&&s.Phase=="Town"){
   if((op==908||op==890||op==881)&&body.Length==8)row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),BitConverter.ToUInt16(body,6),null);
   else if((op==889||op==880)&&body.Length>=7&&body[6]>=1&&body[6]<=2&&body.Length==7+7*body[6]){var entries=new List<(ushort,uint,byte)>();for(int i=0;i<body[6];i++){int at=7+7*i;entries.Add((BitConverter.ToUInt16(body,at),BitConverter.ToUInt32(body,at+2),body[at+6]));}row=_store.EquipmentSockets(before,BitConverter.ToUInt16(body,0),BitConverter.ToUInt32(body,2),0,entries.ToArray());}
  }
  if(row==null){await SendAsync(stream,s,1,op,Packets.Fail(1),"equipment-emblem-rejected");return;}ApplyTicketRow(s,row);await SendCraftChangesAsync(stream,s,before);await SendAsync(stream,s,1,op,new byte[]{1},"equipment-emblem-success");
 }
}
