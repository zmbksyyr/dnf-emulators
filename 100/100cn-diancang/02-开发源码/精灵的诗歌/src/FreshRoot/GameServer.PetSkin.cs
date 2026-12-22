using System;using System.IO;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class CharStore {
 public CharRow UnlockPetSkin(CharRow expected,int slot)=>UnlockSkinSlot(expected,slot,33);
 public CharRow UnlockSkinSlot(CharRow expected,int slot,ushort target){
  int bit=target==11?8:32;if(target is not (11 or 33))return null;
  if(expected==null||LockedInBag(expected,slot)||(GetEquipSlotStat(expected)&bit)!=0)return null;var inv=GetInventory(expected);var item=inv.SingleOrDefault(i=>i.Slot==slot&&i.Count>0&&(target==11?i.ItemId==490700411:i.ItemId is 490020769 or 490022060 or 490703887));if(item.ItemId==0)return null;
  inv.Remove(item);if(item.Count>1)inv.Add((item.Slot,item.ItemId,item.Count-1));return CommitCharacterState(expected,WithEquipSlotStat(WithInventory(expected.StateJson,inv),GetEquipSlotStat(expected)|bit));
 }
}
public sealed partial class GameServer {
 private async Task HandlePetSkinUnlockAsync(Stream stream,GameSession s,byte[] body,bool action){
  ushort target=action?(ushort)33:body.Length==4?BitConverter.ToUInt16(body,2):(ushort)33;
  ushort slot=body.Length>=2?BitConverter.ToUInt16(body,0):ushort.MaxValue;bool shape=action?body.Length==19&&body[2]==0&&BitConverter.ToUInt32(body,3)==0&&BitConverter.ToUInt32(body,7)==230&&BitConverter.ToUInt32(body,11)==0&&BitConverter.ToUInt32(body,15)==0:body.Length==4&&target is 11 or 33;
  var row=CurrentPlayer(s)&&s.Phase=="Town"&&shape&&SupplySlotAvailable(s,slot)?_store.UnlockSkinSlot(s.Selected,slot,target):null;
  if(row==null){if(action)await SendTicket507FailAsync(stream,s,slot,230);else await SendAsync(stream,s,1,857,new byte[]{0,(byte)(slot==ushort.MaxValue?1:0),0,(byte)target,0},"pet-skin-rejected857");return;}
  ApplyTicketRow(s,row);if(action){var ack=new byte[8];ack[0]=1;BitConverter.GetBytes(slot).CopyTo(ack,1);BitConverter.GetBytes(230u).CopyTo(ack,4);await SendAsync(stream,s,1,507,ack,"pet-skin-unlocked507");}else await SendAsync(stream,s,1,857,new byte[]{1,(byte)target,0},"pet-skin-unlocked857");
  await SendItemMain13Async(stream,s);await SendPetsAsync(stream,s);await SendAsync(stream,s,0,2,TownUserInfo549For(s),"pet-skin-slot-state");
 }
}
