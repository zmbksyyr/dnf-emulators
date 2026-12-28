using System;using System.Linq;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // One receipt removes one basket entry. Only send these after the whole order commits.
 private async Task SendBasketResultsAsync(Stream stream, GameSession s, uint[] ids, string label)
 {
  for (int i = 0; i < ids.Length; i++)
   await SendAsync(stream, s, 1, 64, Packets.CashShopPurchased(ids[i], ids.Length, i + 1), label);
 }
 private async Task<bool> HandleSewingBasketAsync(Stream stream,GameSession s,byte[] body){
  if(body.Length<19||body[1]!=0||body[3]!=0||body[2] is <1 or >32||body.Length!=4+15*body[2])return false;
  if(Enumerable.Range(0,body[2]).Any(i=>body[4+15*i]==1))return false;
  var ids=Enumerable.Range(0,body[2]).Select(i=>BitConverter.ToUInt32(body,7+15*i)).ToArray();if(ids.Any(id=>id is not (1999001u or 1999002u)))return false;
  var row=CurrentPlayer(s)?_store.BuySewingBasket(s.Selected,ids):null;
  if(row==null){await SendAsync(stream,s,1,64,Packets.CashShopRejected(20,ids[0],ids.Length),"sewing-basket-rejected64");return true;}
  ApplyTicketRow(s,row);await SendMileageAsync(stream,s);
  await SendBasketResultsAsync(stream,s,ids,"sewing-basket-purchased64");
  await SendItemMain13Async(stream,s);await SendAsync(stream,s,0,53,Wallet53(s,_store.GetCera(row)),"sewing-basket-wallet53");return true;
 }
 private async Task HandleSewingUseAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=5||body[0] is not (0 or 4)){await SendAsync(stream,s,1,208,Packets.Fail(20),"sewing-use-denied208");return;}
  ushort source=BitConverter.ToUInt16(body,1),key=BitConverter.ToUInt16(body,3);byte action=body[0];
  if(action==0?(key==ushort.MaxValue||key==source):key!=ushort.MaxValue){await SendAsync(stream,s,1,208,Packets.Fail(20),"sewing-use-invalid-slots208");return;}
  var result=_store.OpenSewing(s.Selected,source,action==0?key:-1);if(result.Row==null){await SendAsync(stream,s,1,208,Packets.Fail(20),"sewing-use-no-material208");return;}
  ApplyTicketRow(s,result.Row);var ack=new System.Collections.Generic.List<byte>{1,action,0};Wire.PutU16(ack,source);Wire.PutU16(ack,key);Wire.PutU16(ack,1);
  if(result.Kind==1){var av=CharStore.GetAvatarInventory(result.Row).Single(i=>i.Slot==result.Slot);ack.AddRange(Packets.AvatarRow168(av.Slot,av.ItemId,av.Period,av.PurchasedAt,av.Ability,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),CharStore.GetAvatarBagSocket(result.Row,av.Slot)).Skip(3).Take(153));}
  else ack.AddRange(Packets.UpdateItem14(result.Slot,result.Item,1).Skip(3));
  await SendAsync(stream,s,1,208,ack.ToArray(),"sewing-opened208");await SendItemMain13Async(stream,s);await SendAvatarInventoryAsync(stream,s);
  _log.Write($"DIAG sewing-open char={s.Selected.Id} source={source} reward={result.Item} container={result.Kind} tier={result.Tier}");
 }

}
