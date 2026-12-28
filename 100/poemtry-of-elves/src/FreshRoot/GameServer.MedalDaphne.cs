using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] MedalInventory(CharRow row){
  var data=new List<byte>{38};var items=CharStore.GetMedals(row);Wire.PutU16(data,(ushort)items.Count);
  foreach(var i in items.OrderBy(i=>i.Slot)){
   var r=new byte[153];
   BitConverter.GetBytes((ushort)i.Slot).CopyTo(r,0);
   BitConverter.GetBytes((uint)i.Item).CopyTo(r,2);
   BitConverter.GetBytes(MedalDaphne.IsMedal(i.Item)?999999998u:(uint)i.Count).CopyTo(r,6);
   if(i.Gems.Length==16)Convert.FromHexString(i.Gems).CopyTo(r,101);
   data.AddRange(r);
  }
  return data.ToArray();
 }
 private MoveOutcome MoveMedalItemspace(GameSession s,byte from,ushort source,byte to,ushort target,uint count){
  if(!CurrentPlayer(s))return MoveFail("inactive medal session");
  if(count>1)return MoveFail("medal stack move not permitted");
  var old=CharStore.GetMedals(s.Selected);
  var item=from==38?old.FirstOrDefault(i=>i.Slot==source)?.Item??0:CharStore.GetEquipment(s.Selected).FirstOrDefault(i=>i.EquipSlot==32).ItemId;
  var row=_store.MoveMedal(s.Selected,from==17?(byte)3:from,source,to==17?(byte)3:to,target);
  if(row==null)return MoveFail("medal target/source invalid");
  ApplyTicketRow(s,row);
  ushort dst=target;
  if(target==ushort.MaxValue)dst=to==3||to==17?(ushort)32:(ushort)CharStore.GetMedals(row).First(i=>old.All(o=>o.Slot!=i.Slot)).Slot;
  return new MoveOutcome(true,"",item,1,dst,false,from!=38||to!=38,new());
 }
 private async Task HandleMedalGemAsync(Stream stream,GameSession s,ushort op,byte[] body){
  byte[] bad=new byte[]{0,0,0};
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length is not (11 or 12)||(body.Length==12&&body[11]!=0)){
   await SendAsync(stream,s,1,op,bad,"medal-gem-bad823");return;
  }
  uint medal=BitConverter.ToUInt32(body,0);ushort gemSlot=BitConverter.ToUInt16(body,4);uint gem=BitConverter.ToUInt32(body,6);byte socket=body[10];
  if(medal is 0 or uint.MaxValue||gemSlot is <56 or >111||gem is 0 or uint.MaxValue||socket>=4){
   await SendAsync(stream,s,1,op,bad,"medal-gem-bad823");return;
  }
  var row=_store.AttachGem(s.Selected,medal,gemSlot,gem,socket,out ushort err);
  if(row==null){
   byte[] fail=err==0?bad:new byte[]{0,(byte)(err&0xff),(byte)(err>>8)};
   _log.Write($"DIAG medal-gem-rejected char={s.Selected?.Id} medal={medal} slot={gemSlot} gem={gem} socket={socket} error={err}");
   await SendAsync(stream,s,1,op,fail,"medal-gem-rejected");return;
  }
  ApplyTicketRow(s,row);
  // 110 LocalMedalGemModule: 先刷新 list38 与穿戴 N14，再回 ACK823，最后刷新角色属性。
  await SendAsync(stream,s,0,13,MedalInventory(row),"medal-gem-bag13");
  var worn=CharStore.GetEquipment(row).FirstOrDefault(e=>e.EquipSlot==32);
  await SendAsync(stream,s,0,14,Packets.WornUpdate14(32,32,worn.ItemId,CharStore.GetUnsealed(row),CharStore.GetDurability(row),CharStore.GetCraftState(row)),"medal-gem-worn14");
  await SendAsync(stream,s,1,op,new byte[]{1},"medal-gem-success");
  await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"medal-gem-actor2");
  _log.Write($"DIAG medal-gem-ok char={row.Id} medal={medal} slot={gemSlot} gem={gem} socket={socket}");
 }
 // C707 商店限购次数查询：打开 NPC 商店/重选角色后客户端查询，回 4 张限购表（0/1角色 2/3账号）。
 private async Task HandleShopPurchaseCountAsync(Stream stream,GameSession s,byte[] body){
  if(s.Selected==null||body.Length is not (4 or 8)||(body.Length==8&&BitConverter.ToUInt32(body,4)!=0)){await SendAsync(stream,s,1,707,new byte[]{0,0,0},"shop-count-bad707");return;}
  uint npc=BitConverter.ToUInt32(body,0);if(npc is 100000827 or 100000390)await StellaBuff(stream,s,true);var now=DateTimeOffset.UtcNow;
  var counts=_store.GetShopPurchaseCounts(s.Selected,npc,now);
  await SendAsync(stream,s,1,707,Packets.ShopPurchaseCounts707(counts),"shop-count-ok707");
  _log.Write($"DIAG shop-count707 char={s.Selected.Id} npc={npc} rows=[{string.Join(",",counts.Select(c=>$"{c.Group}:{c.Product}={c.Purchased}"))}]");
 }
 private async Task HandleDaphneBuyAsync(Stream stream,GameSession s,byte[] body,ushort responseOp=21){
  var before=s.Selected;CharStore.NpcBuyResult? result=null;
  if(responseOp==21 && body.Length==17 && BitConverter.ToUInt32(body,8)==280){
   if(CurrentPlayer(s) && s.Phase=="Dungeon" && s.DungeonId!=0 && s.MapId!=0 && !s.PlayerDead &&
      !s.SettlementStarted && body[16]==0 && BitConverter.ToUInt32(body,12)==0 && !EpicReplay(s,21,s.EpicSequence)){
    result=_store.BuyRoomCube(before,BitConverter.ToUInt32(body),BitConverter.ToUInt32(body,4));
    if(result!=null)RememberEpic(s,21,s.EpicSequence);
   }
  }
  else if(CurrentPlayer(s)&&(s.Phase=="Town"||s.Phase=="Dungeon"&&s.SettlementPublished&&s.StellaEncounter&&body.Length==17&&BitConverter.ToUInt32(body,12)==1601)&&body.Length==17&&body[16]==0){
   uint item=BitConverter.ToUInt32(body,0),qty=BitConverter.ToUInt32(body,4),shop=BitConverter.ToUInt32(body,8),npc=BitConverter.ToUInt32(body,12);
   if(npc is 1601 or 100000827 or 100000828 or 100000830 || shop is >=100000387 and <=100000390){
       bool encounter=npc==1601&&shop==100000387&&StellaShopAvailable(s);
       if(Activities.Active(426)&&(encounter||s.Phase=="Town"&&Stella21.Shop(shop,npc,(int)s.Town,(int)s.Area))&&!EpicReplay(s,21,s.EpicSequence)){
           result=_store.BuyStella21(before,item,qty,encounter,DateTimeOffset.UtcNow);
           if(result!=null){RememberEpic(s,21,s.EpicSequence);if(encounter)s.StellaEncounter=false;}
       }
   }
   else if(NeoDimensionCN.Shop(shop,npc))
   {
       if(s.Town is 38 or 138 && s.Area==1 && DimensionOpen(s) && !EpicReplay(s,21,s.EpicSequence) && _store.Dimension(before)!=null)
       {
           RememberEpic(s,21,s.EpicSequence);
           result=_store.DimensionBuy(before,s.Town==138,shop,npc,item,qty);
       }
   }
   else if(item is >=FestivalFirst and <=FestivalEnd)
   {
       if(npc==2 && shop==15)result=BuyFestivalService(s,(int)item,qty);
   }
   else if(SeasonCatalog.Data.Shop.FirstOrDefault(o=>o.Item==item && o.Shop==shop && o.Npc==npc) is {} offer)
   {
       if(Activities.Active(offer.Activity))result=_store.BuySeason(before,npc,shop,item,qty,DateTimeOffset.UtcNow);
   }
   else if(npc is 100000824 or 100000819 or 100000820 or 100000775)
   {
       bool matching=(npc,shop) switch {
           (100000824,100000381)=>s.Town==132 && s.Area==0,
           (100000819,100000382)=>s.Town==133 && s.Area==0,
           (100000820,100000383)=>s.Area==1 && s.Town is 38 or 138 or 133,
           (100000775,0)=>!Blade2021.Enabled,
           _=>false
       };
       if(matching && qty is >0 and <=65535 &&
       BladeSongOpen() && _store.GetBladeSong(s.Account).CharId==before.Id &&
       BladeSongShopCatalog.FindOffer(item) is {PriceVerified:true} blade &&
       Blade2021.FoshaItem(item))
   {
       var tx=_store.BladeSongExchangeTx(before,item,(int)qty,blade.Price,blade.LimitKind,blade.LimitCount,
            Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow);
       if(tx.Result==CharStore.BladeSongTxResult.Ok)result=new(tx.Row,tx.Updates.Last().Slot,item,tx.Updates.Last().Count);
   }
   }
   else if(item is >=490017338 and <=490017341)
   {
       if(!EpicReplay(s,21,s.EpicSequence))
       {
           RememberEpic(s,21,s.EpicSequence);
           result=_store.BuyMiangShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow);
           s.CompassBalances=_store.FragmentBalance(before);
       }
   }
   else result=_store.BuyDaphne(before,npc,shop,item,qty)??_store.BuyMiangShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow)??_store.BuyNpcShop(before,npc,shop,item,qty,DateTimeOffset.UtcNow);
   if(result==null)_log.Write($"DIAG npc-buy-rejected npc={npc} shop={shop} item={item} qty={qty}");
   else _log.Write($"DIAG npc-buy-ok npc={npc} shop={shop} item={item} qty={qty} grant={result.Item} slot={result.Slot}");
  }
  if(result==null){await SendAsync(stream,s,1,responseOp,new byte[]{0,4,0},"npc-buy-rejected21");return;}
  ApplyTicketRow(s,result.Row);
  var ack=new List<byte>{1};Wire.PutU32(ack,(uint)CharStore.GetGold(result.Row));Wire.PutU32(ack,0);Wire.PutU32(ack,0);Wire.PutU32(ack,(uint)_store.GetCera(result.Row));
  long rowCount=MedalDaphne.IsMedal(result.Item)?999999998L:result.Count;
  ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,rowCount).AsSpan(3).ToArray());ack.Add(0);
  await SendAsync(stream,s,1,responseOp,ack.ToArray(),"daphne-buy21");
  await SendCraftChangesAsync(stream,s,before);
  if(CharStore.IsPetGrant(result.Item)){
   await SendPetsAsync(stream,s);
   await SendGuildBagAsync(stream,s,"npc-pet");
  }
  if(result.Item==SummerNative.Goods){
      await SendAsync(stream,s,0,1720,[0,1,0,1],"stella-bought1720");
      await SendAsync(stream,s,0,1721,BitConverter.GetBytes(-1),"stella-reset1721");
  }
  if(JadeInventory.IsCompass(result.Item))await SendCompassesAsync(stream,s);else if(JadeInventory.IsJade(result.Item))await SendJadesAsync(stream,s);
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(result.Row)),"daphne-gold14");
  if(MedalDaphne.Dedicated(result.Item))await SendAsync(stream,s,0,13,MedalInventory(result.Row),"daphne-medal13");
  s.LastCommonInventory45=Packets.CommonInventory45(result.Row);await SendAsync(stream,s,0,13,s.LastCommonInventory45,"daphne-common13");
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
