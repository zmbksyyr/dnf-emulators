using System;using System.Linq;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private bool CanUseSewing(GameSession s) =>
     CurrentPlayer(s) && s.Phase == "Town" && s.SpecialRunKind == 0 && s.SpecialRunPartyId == 0 &&
     !IsAnyRaidChannel(s) && VisibleTogether(427);

 private string SewingUnavailable(GameSession s) => !Activities.Enabled(427)
     ? "奇迹缝纫机当前未开启。"
     : !CanUseSewing(s) ? "请回到普通城镇或赛丽亚房间后再试。" : "请检查道具位置和锁定状态。";

 private async Task<bool> HandleSewingBasketAsync(Stream stream,GameSession s,byte[] body){
  if(body.Length<19||body[1]!=0||body[3]!=0||body[2] is <1 or >32||body.Length<4+15*body[2])return false;
  var ids=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+15*i)).ToArray();if(ids.Any(id=>id is not (1999001u or 1999002u)))return false;
  await EnsureBackpackInitAsync(stream, s);
  var before=s.Selected;
  string error=SewingUnavailable(s);
  var row=CanUseSewing(s) ? _store.BuySewingBasket(before,ids,out error) : null;
  if(row==null){
   await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,ids[0],ids.Length),"sewing-basket-rejected64");
   if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,$"购买未扣点券。{error}");
   return true;
  }
  ApplyTicketRow(s,row);
  foreach(var g in ids.GroupBy(id=>id))await SendAsync(stream,s,1,64,Packets.CashShopPurchased(g.Key,g.Count(),g.Count()),"sewing-basket-purchased64");
  await SendItemMain13Async(stream,s);
  await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(row)),"sewing-basket-wallet53");
  await PublishBagReceiptAsync(stream,s,$"奇迹缝纫机 · 已用 {CharStore.GetCera(before)-CharStore.GetCera(row)} 点券",
      before,row,id=>SewingCatalogCN.Label(id));
  return true;
 }
 private async Task HandleSewingUseAsync(Stream stream,GameSession s,byte[] body){
  async Task Reject(string reason,string tag){
   await SendAsync(stream,s,1,208,Packets.Fail(20),tag);
   if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,$"缝纫未扣材料。{reason}");
  }
  if(!CanUseSewing(s)||body.Length!=5||body[0] is not (0 or 4)){
   await Reject(SewingUnavailable(s),"sewing-use-denied208");return;
  }
  ushort source=BitConverter.ToUInt16(body,1),key=BitConverter.ToUInt16(body,3);byte action=body[0];
  if(action==0?(key==ushort.MaxValue||key==source):key!=ushort.MaxValue){
   await Reject("请重新选择奇迹线团。","sewing-use-invalid-slots208");return;
  }
 var before=s.Selected;
 var result=_store.OpenSewing(before,source,action==0?key:-1,out var error);
  if(result.Row==null){await Reject(error,"sewing-use-no-material208");return;}
  ApplyTicketRow(s,result.Row);var ack=new System.Collections.Generic.List<byte>{1,action,0};Wire.PutU16(ack,source);Wire.PutU16(ack,key);Wire.PutU16(ack,1);
  if(result.Kind==1){var av=CharStore.GetAvatarInventory(result.Row).Single(i=>i.Slot==result.Slot);ack.AddRange(Packets.AvatarRow168(av.Slot,av.ItemId,av.Period,av.PurchasedAt,av.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Skip(3).Take(153));}
  else ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,1).Skip(3));
  await SendAsync(stream,s,1,208,ack.ToArray(),"sewing-opened208");await SendItemMain13Async(stream,s);await SendAvatarInventoryAsync(stream,s);
 const string sourceName="奇迹缝纫机 · 已用机器 ×1、线团 ×2";
 if(result.Kind==1)
  await ActivityFeedbackAsync(stream,s,$"{sourceName}，{SewingCatalogCN.Label(result.Item)} ×1 已放入装扮栏。");
 else
  await PublishBagReceiptAsync(stream,s,sourceName,before,result.Row,item=>SewingCatalogCN.Label(item));
  _log.Write($"DIAG sewing-open char={s.Selected.Id} source={source} reward={result.Item} container={result.Kind} tier={result.Tier}");
 }

}
