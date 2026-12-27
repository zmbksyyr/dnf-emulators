using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class CharStore {
 // 宠物附魔与装备/称号共用统一目录 EnchantCatalog（PVF 全量宝珠，creature 类型 978 条），
 // 不再维护单独的 pet-beads.json（旧表仅 312 条且把 limited usable item 混在 Targets）。
 public CharRow? EnchantPet(CharRow expected,ushort materialSlot,byte list,ushort targetSlot,uint context,out string reason){
  reason="";
  if(context!=0){reason=$"context={context}";return null;}
  if(list!=7 && !(list==3&&targetSlot==26)){reason=$"list={list} target={targetSlot}";return null;}
  var inv=GetInventory(expected);var bead=inv.FirstOrDefault(i=>i.Slot==materialSlot&&i.Count>0);
  if(bead.ItemId==0){reason=$"material slot {materialSlot} empty";return null;}
  if(!EnchantCatalog.TryGet(bead.ItemId,out var rule)){reason=$"not an enchant bead: {bead.ItemId}";return null;}
  if(rule.RandomTitle>0||rule.Card<=0){reason=$"bead {bead.ItemId} is not a card bead";return null;}
  if(rule.Types is not {Length:1} || !string.Equals(rule.Types[0],"creature",StringComparison.OrdinalIgnoreCase))
  {reason=$"bead {bead.ItemId} types [{string.Join(",",rule.Types)}] are not creature";return null;}
  if(rule.Rarities is {Length:>0}){reason=$"bead {bead.ItemId} has rarity restriction";return null;}
  if(expected.Level<rule.MinLevel || (rule.MaxLevel>0 && expected.Level>rule.MaxLevel))
  {reason=$"character level {expected.Level} outside bead range {rule.MinLevel}..{rule.MaxLevel}";return null;}
  if(!EnchantCatalog.JobAllowed(rule.Jobs,expected.Job)){reason=$"job {expected.Job} not allowed by bead {bead.ItemId}";return null;}
  var pets=PetInventory.Read(expected);int slot=list==3?1000:targetSlot;
  if(!PetInventory.IsCreatureSlot(slot)||slot==1001){reason=$"target slot {slot} is not a creature slot";return null;}
  var target=pets.SingleOrDefault(p=>p.Slot==slot);
  if(target==null){reason=$"no pet at slot {slot} (pets={string.Join(",",pets.Select(p=>p.Slot))})";return null;}
  // 110 LocalPetEnchantRules has no "same card" guard: enchanting overwrites the
  // current card and still consumes the bead. Blocking it made a re-enchant fail
  // with the client's generic "unknown error".
  if(rule.Targets.Length>0&&!rule.Targets.Contains(target.Item)){reason=$"pet {target.Item} not in card targets";return null;}
  if(rule.Limited.Length>0&&!rule.Limited.Contains(target.Item)){reason=$"pet {target.Item} not in bead limited list";return null;}
  pets[pets.IndexOf(target)]=target with{EnchantCard=(uint)rule.Card,EnchantStage=0};
  var costs=new System.Collections.Generic.List<(long Item,long Count)>{ (bead.ItemId,1) };
  for(int i=0;i+1<rule.Materials.Length;i+=2)
   if(rule.Materials[i]>0&&rule.Materials[i+1]>0)costs.Add((rule.Materials[i],rule.Materials[i+1]));
  var merged=costs.GroupBy(c=>c.Item).Select(g=>(Item:g.Key,Count:g.Sum(c=>c.Count))).ToArray();
  if(merged.Any(c=>inv.Where(i=>i.ItemId==c.Item).Sum(i=>i.Count)<c.Count)){reason="insufficient materials";return null;}
  foreach(var cost in merged){long left=cost.Count;foreach(var src in inv.Where(i=>i.ItemId==cost.Item).OrderBy(i=>i.Slot==materialSlot?0:1).ToArray()){int take=(int)Math.Min(left,src.Count);ConsumeFromSlot(inv,src.Slot,src.ItemId,take);left-=take;if(left==0)break;}}
  return CommitCharacterState(expected,PetInventory.Write(WithInventory(expected.StateJson,inv),PetInventory.NormalizeArtifactSlots(PetInventory.NormalizeSeeds(pets))));
 }
}
public sealed partial class GameServer {
 private async Task HandlePetBeadAsync(Stream stream,GameSession s,byte[] body){
  CharRow saved=null;var before=s.Selected;string reason="";
  bool petTarget=body.Length>5&&(body[3]==7||(body[3]==3&&BitConverter.ToUInt16(body,4)==26));
  if(CurrentPlayer(s)&&s.Phase=="Town"&&body.Length==10&&body[0]==0)
   saved=petTarget?_store.EnchantPet(before,BitConverter.ToUInt16(body,1),body[3],BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6),out reason):
    _store.EnchantEquipment(before,BitConverter.ToUInt16(body,1),body[3],BitConverter.ToUInt16(body,4),BitConverter.ToUInt32(body,6));
  else reason=$"gate: player={CurrentPlayer(s)} phase={s.Phase} length={body.Length} head={body[0]}";
  string kind=petTarget?"pet":"equipment";
  if(saved==null && reason=="")reason="equipment bead or target restrictions";
  if(saved==null){_log.Write($"DIAG {kind}-bead-rejected char={s.Selected?.Id} slot={BitConverter.ToUInt16(body,1)} list={(body.Length>3?body[3]:-1)} target={(body.Length>5?BitConverter.ToUInt16(body,4):-1)} why={reason} payload={Convert.ToHexString(body)}");await SendAsync(stream,s,1,272,Packets.Fail(20),$"{kind}-bead-rejected272");return;}
  ApplyTicketRow(s,saved);await SendCraftChangesAsync(stream,s,before);
  if(petTarget){
   await SendPetsAsync(stream,s);
   if(body[3]==3){
    var equipped=PetInventory.Read(saved).Single(p=>p.Slot==1000);
    await SendAsync(stream,s,0,14,PetInventory.WornRow153(equipped,26),"pet-enchant-worn14");
 }
}
  else if(body[3]==3){
   ushort actor=BitConverter.ToUInt16(body,4);int slot=CharStore.InternalSlotForActorSlot(actor);
   var item=CharStore.GetEquipment(saved).Single(e=>e.EquipSlot==slot);
   await SendAsync(stream,s,0,14,Packets.WornUpdate14(actor,slot,(int)item.ItemId,CharStore.GetUnsealed(saved),CharStore.GetDurability(saved)),"equipment-bead14");
  }
  await SendAsync(stream,s,1,272,new byte[]{1,body[3],body[4],body[5]},$"{kind}-bead-success272");
  await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"pet-bead-actor2");
 }
}