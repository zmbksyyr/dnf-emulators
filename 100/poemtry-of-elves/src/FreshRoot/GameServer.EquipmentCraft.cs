using System;using System.Linq;using System.IO;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] ProjectCraftPacket(GameSession s,byte cls,ushort op,byte[] body){
  if(cls!=0||s.Selected==null||op is not (13 or 14 or 916)||body.Length<3)return body;
  int start,count;byte list=body[0];if(op==13&&list==0&&body.Length>=5){start=5;count=BitConverter.ToUInt16(body,3);}else if(op==13&&list==2&&body.Length>=6){start=5;count=BitConverter.ToUInt16(body,3);}else if(list is 0 or 3){start=3;count=BitConverter.ToUInt16(body,1);}else return body;
  if(op==14&&list==0&&count==1&&body.Length==156&&MedalDaphne.Dedicated(BitConverter.ToUInt32(body,5))){var snapshot=MedalInventory(s.Selected);int sl=BitConverter.ToUInt16(body,3);int n=BitConverter.ToUInt16(snapshot,1);for(int i=0;i<n;i++)if(BitConverter.ToUInt16(snapshot,3+153*i)==sl){var update=new List<byte>{38,1,0};update.AddRange(snapshot.AsSpan(3+153*i,153).ToArray());return update.ToArray();}}
  if(body.Length!=start+153*count+(op==13&&list==2?1:0))return body;var states=CharStore.GetCraftState(s.Selected);var abilities=CharStore.GetChangeAbility(s.Selected);int boost=0;
  if(Blade2021.Enabled&&list==3&&BladeSongRestrictions.IsBladeSongChar(s.Selected)){
    var awards=BladeSongRestrictions.Parse(s.Selected).Claimed;
    boost=awards.Contains(Blade2021.Key(28,1))?7:awards.Contains(Blade2021.Key(18,1))?5:awards.Contains(Blade2021.Key(11,1))?3:0;
  }
  if(states.Count==0&&abilities.Count==0&&boost==0)return body;var copy=(byte[])body.Clone();for(int i=0;i<count;i++){int at=start+i*153;int slot=BitConverter.ToUInt16(copy,at),key=list==3?65536+CharStore.InternalSlotForActorSlot(slot):list==2?131072+slot:slot;uint item=BitConverter.ToUInt32(copy,at+2);if(boost>0&&CharStore.WornSlotForEquipment(item)==11)copy[at+87]=(byte)Math.Max(boost,(int)copy[at+87]);if(states.TryGetValue(key,out var state)&&state.Item==item){if(state.TitleRoll!=0)BitConverter.GetBytes(state.TitleRoll).CopyTo(copy,at+97);if(state.EnchantCard!=0){BitConverter.GetBytes(state.EnchantCard).CopyTo(copy,at+14);copy[at+18]=0;}if(state.Gems.Length==16)Convert.FromHexString(state.Gems).CopyTo(copy,at+101);if(state.Emblems!=null){copy[at+60]=(byte)state.Emblems.Length;for(int e=0;e<state.Emblems.Length;e++)BitConverter.GetBytes(state.Emblems[e]).CopyTo(copy,at+61+4*e);}if(state.Quality>0)BitConverter.GetBytes(state.Quality).CopyTo(copy,at+6);if(state.Myth.Length==10)Convert.FromHexString(state.Myth).CopyTo(copy,at+114);if(state.Fusion is {} link)AmalgamationCN.Write(copy,at+114,at+119,at+123,at+124,link);copy[at+10]=(byte)state.Upgrade;copy[at+87]=(byte)Math.Max((int)state.Forge,boost>0&&CharStore.WornSlotForEquipment(item)==11?boost:0);copy[at+19]=(byte)(state.Type>=128?128:state.Type);BitConverter.GetBytes((ushort)(state.Type>=128?0:state.Value)).CopyTo(copy,at+20);}if(abilities.TryGetValue(key,out var ab)&&ab.Item==item){BitConverter.GetBytes(ab.Packed).CopyTo(copy,at+144);}}return copy;
 }
 private async Task SendCraftChangesAsync(Stream stream,GameSession s,CharRow before){
  var old=CharStore.GetInventory(before);var next=CharStore.GetInventory(s.Selected);
  if(before.StateJson.Contains("\"skill_switch\"")){
   var delta=Packets.SkillSwitchDelta(CharStore.ProjectSkillSwitch(before).Rows,CharStore.ProjectSkillSwitch(s.Selected).Rows);
   if(delta[0]!=0)await SendAsync(stream,s,0,1360,delta,"gear-switch-update");
  }
  var previous=CharStore.GetCraftState(before);var current=CharStore.GetCraftState(s.Selected);
  foreach(int slot in old.Select(i=>i.Slot).Union(next.Select(i=>i.Slot)).OrderBy(i=>i)){
   var a=old.SingleOrDefault(i=>i.Slot==slot);var b=next.SingleOrDefault(i=>i.Slot==slot);
   bool craft=previous.GetValueOrDefault(slot)!=current.GetValueOrDefault(slot);
   if(a==b&&!craft || b.ItemId is Stella21.Note or Stella21.Gold || b.ItemId==0 && a.ItemId is Stella21.Note or Stella21.Gold)continue;
   await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,b.ItemId>0?b.ItemId:uint.MaxValue,b.Count,CharStore.GetUnsealed(s.Selected),CharStore.GetDurability(s.Selected),CharStore.GetItemEnchant(s.Selected)),"craft-item14-delta");
  }
 }
 private async Task HandleAmplifyBookAsync(Stream stream,GameSession s,byte[] body){
  // 100级客户端 op205 在旧 14B 后附带目标装备名 DSTR（总 36B），字段前 14B 不变。
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length<14||body[0]>2){await SendAsync(stream,s,1,205,Packets.Fail(20),"amplify-book-invalid205");return;}
  var before=s.Selected;byte action=body[0];ushort target=BitConverter.ToUInt16(body,1),book=BitConverter.ToUInt16(body,7);var result=_store.UseAmplifyBook(s.Selected,action,target,BitConverter.ToUInt32(body,3),book,BitConverter.ToUInt32(body,9),body[13]);
  if(result==null){await SendAsync(stream,s,1,205,Packets.Fail(20),"amplify-book-denied205");return;}ApplyTicketRow(s,result.Row);var ack=new List<byte>{1,action};Wire.PutU16(ack,book);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,target);ack.Add((byte)result.State.Type);Wire.PutU16(ack,(ushort)result.State.Value);if(action==2)ack.Add((byte)result.State.Upgrade);await SendAsync(stream,s,1,205,ack.ToArray(),"amplify-book-done205");await SendCraftChangesAsync(stream,s,before);
 }
 private async Task HandlePurifyAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=12){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-invalid204");return;}
  var before=s.Selected;ushort target=BitConverter.ToUInt16(body,0),material=BitConverter.ToUInt16(body,6);uint id=BitConverter.ToUInt32(body,2),materialId=BitConverter.ToUInt32(body,8);
  if(!CharStore.GetInventory(s.Selected).Any(i=>i.Slot==material&&i.ItemId==materialId)){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-material204");return;}
  var result=_store.PurifyEquipment(s.Selected,target,id,material);if(result==null){await SendAsync(stream,s,1,204,Packets.Fail(20),"purify-denied204");return;}
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};Wire.PutU16(ack,material);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,target);ack.Add((byte)result.State.Type);Wire.PutU16(ack,(ushort)result.State.Value);await SendAsync(stream,s,1,204,ack.ToArray(),"purify-done204");await SendCraftChangesAsync(stream,s,before);
 }
 private async Task HandleEquipmentUpgradeAsync(Stream stream,GameSession s,byte[] body){
  try{
   if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length<20)throw new InvalidDataException();byte method=body[0],list=body[1];ushort slot=BitConverter.ToUInt16(body,2);uint item=BitConverter.ToUInt32(body,4);short material=BitConverter.ToInt16(body,8),protection=BitConverter.ToInt16(body,10);uint textLength=BitConverter.ToUInt32(body,12);if(textLength>128||body.Length!=20+textLength||protection< -1||material< -1||protection>=0&&protection==material)throw new InvalidDataException();
   var before=s.Selected;long materialItem=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==material).ItemId;bool ticketUse=EquipmentCraftCatalog.Data.Value.Tickets.ContainsKey(materialItem);
   // 强化券：客户端发 op80 时 method=0，并把强化券所在格子放在材料位，和增幅共用同一协议，需先分流。
   int kind=PortableCraft.Rules.Value.Items.GetValueOrDefault(materialItem)?[0]??-1;
   bool reinforce=CharStore.ReinforceTickets.ContainsKey(materialItem)||kind==6;
   bool forge=kind is 2 or 5 || method==2;
   if(method>2 || (reinforce||ticketUse||forge)&&protection!=-1)throw new InvalidDataException();
   if(reinforce && method!=0 || forge && method==1 || ticketUse && method!=1)throw new InvalidDataException();
   CharStore.CraftOutcome result=forge?_store.ForgeWeapon(s.Selected,list,slot,item,material):reinforce?_store.UseReinforceTicket(s.Selected,list,slot,item,material):_store.AmplifyEquipment(s.Selected,method,list,slot,item,material,protection);if(result==null)throw new InvalidDataException();ApplyTicketRow(s,result.Row);if(method==1&&!ticketUse)await BattlePassFactAsync(stream,s,38,1);var ack=new List<byte>{1,method};Wire.PutU16(ack,(ushort)material);Wire.PutU32(ack,(uint)result.Remaining);Wire.PutU16(ack,ushort.MaxValue);ack.Add(0);ack.Add(result.Previous);ack.Add(result.Result);ack.Add((byte)(forge?result.State.Forge:result.State.Upgrade));ack.Add(list);Wire.PutU16(ack,slot);Wire.PutU16(ack,ushort.MaxValue);if(result.Result==3){ack.Add((byte)result.Returns.Count);foreach(var r in result.Returns){Wire.PutU16(ack,r.Slot);Wire.PutU32(ack,r.Item);Wire.PutU32(ack,r.Count);}}Wire.PutU16(ack,ushort.MaxValue);Wire.PutU32(ack,0);ack.AddRange(new byte[2]);await SendAsync(stream,s,1,80,ack.ToArray(),"amplify-upgrade80");await SendCraftChangesAsync(stream,s,before);if(list==3)await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"amplify-worn2");await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"amplify-gold14");
  }catch(InvalidDataException){await SendAsync(stream,s,1,80,Packets.Fail(19),"amplify-upgrade-denied80");}
 }
}
