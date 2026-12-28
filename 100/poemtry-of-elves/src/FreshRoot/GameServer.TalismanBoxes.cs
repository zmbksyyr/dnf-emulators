using System;using System.IO;using System.Collections.Generic;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static byte[] TalismanRow(CharStore.TalismanItem item,bool locked=false){var row=new byte[153];BitConverter.GetBytes((ushort)item.Slot).CopyTo(row,0);BitConverter.GetBytes(item.Item).CopyTo(row,2);BitConverter.GetBytes(CharStore.IsTalisman(item.Item)?999999998u:1u).CopyTo(row,6);if(item.Sockets!=null)item.Sockets.AsSpan(0,Math.Min(item.Sockets.Length,5)).CopyTo(row.AsSpan(114));if(locked)row[96]=1;return row;}
 private static byte[] TalismanMode1Row(CharStore.TalismanItem item){
  var row=new byte[115];
  row[0]=(byte)item.Slot;
  BitConverter.GetBytes(item.Item).CopyTo(row,1);
  BitConverter.GetBytes(999999998u).CopyTo(row,5);
  BitConverter.GetBytes(4u).CopyTo(row,49);
  BitConverter.GetBytes(8u).CopyTo(row,57);
  BitConverter.GetBytes(5u).CopyTo(row,70);
  if(item.Sockets!=null)item.Sockets.AsSpan(0,Math.Min(item.Sockets.Length,5)).CopyTo(row.AsSpan(74));
  BitConverter.GetBytes(1u).CopyTo(row,79);
  BitConverter.GetBytes(1u).CopyTo(row,84);
  BitConverter.GetBytes(1u).CopyTo(row,89);
  BitConverter.GetBytes(4u).CopyTo(row,98);
  BitConverter.GetBytes(5u).CopyTo(row,106);
  return row;
 }
 private static byte[] InjectTalismansAndRunesIntoMode1(byte[] packet,CharRow? row){
  if(row==null||packet.Length<139)return packet;
  var talismans=CharStore.GetWornTalismans(row).Where(t=>t.Slot>=34&&t.Slot<=36&&t.Item>0).OrderBy(t=>t.Slot).ToArray();
  var runes=CharStore.GetTalismanItems(row).Where(i=>i.Slot>=320&&i.Slot<=328&&i.Item>0).ToArray();
  var jades=JadeInventory.Read(row).Where(j=>j.Slot is >=200 and <=208).OrderBy(j=>j.Slot).ToArray();
  if(talismans.Length==0&&runes.Length==0&&jades.Length==0)return packet;
  int offset=134;
  int existingCount=packet[133];
  for(int i=0;i<existingCount;i++){
   if(offset>=packet.Length)return packet;
   int actorSlot=packet[offset];
   int rowLen;
   if(actorSlot<=11)rowLen=Packets.ActorAvatarRowLength(packet,offset);
   else if(actorSlot==26||actorSlot==33)rowLen=119;
   else{int extra=packet[offset+35]*4;int n=packet[offset+38+extra];rowLen=115+extra+(n>0?3*n+2:0);}
   offset+=rowLen;
  }
  if(offset+6>packet.Length || packet[offset+4]!=0 || packet[offset+5]!=0)return packet;
  var outBuf=new List<byte>(packet.Length+talismans.Length*115+runes.Length*4);
  outBuf.AddRange(packet.AsSpan(0,offset).ToArray());
  foreach(var t in talismans)outBuf.AddRange(TalismanMode1Row(t));
  // clone_title (4B) at offset..offset+3
  outBuf.AddRange(packet.AsSpan(offset,4).ToArray());
  // equipped runes count (1B) + count*U32 at offset+4 (replaces template 0x00)
  if(runes.Length>0){
   int runeCount=runes.Max(r=>r.Slot)-319;
   outBuf.Add((byte)runeCount);
   for(int idx=0;idx<runeCount;idx++){
    var found=runes.FirstOrDefault(r=>r.Slot==320+idx);
    Wire.PutU32(outBuf,found?.Item??0u);
   }
  }else{
   outBuf.Add(packet[offset+4]);
  }
  // Mode1 compact equipment follows the rune IDs, before the buff skill.
  outBuf.Add(checked((byte)jades.Length));
  foreach(var jade in jades){
   outBuf.Add((byte)jade.Slot);
   Wire.PutU32(outBuf,checked((uint)jade.ItemId));
   outBuf.AddRange(JadeWire.ForClient(jade.Raw).AsSpan(128,16).ToArray());
  }
  outBuf.AddRange(packet.AsSpan(offset+6).ToArray());
  var result=outBuf.ToArray();
  result[133]=(byte)(existingCount+talismans.Length);
  return result;
 }
 private static byte[] TalismanInventory(CharRow row){var items=CharStore.GetTalismanItems(row);var locks=CharStore.GetTalismanSortLocks(row);var data=new List<byte>{46};Wire.PutU16(data,(ushort)items.Count);foreach(var item in items.OrderBy(i=>i.Slot))data.AddRange(TalismanRow(item,locks.Contains(item.Slot)));return data.ToArray();}
 private async Task HandleGuideTalismanBoxAsync(Stream stream,GameSession s,byte[] body){
  ushort sourceSlot=body.Length>=4?BitConverter.ToUInt16(body,2):(ushort)0;
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=4||BitConverter.ToUInt16(body,0)!=0){
   _log.Write($"DIAG talisman-box-reject27 id={s.Selected?.Id} slot={sourceSlot} reason=shape phase={s.Phase} len={body.Length}");
   await SendAsync(stream,s,1,27,Packets.Fail(1),"talisman-box-rejected27");return;
  }
  var item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==sourceSlot&&i.Count>0).ItemId;
  if(GiftCatalog.IsJar(item)){
   await UseConsumableBoxAsync(stream,s,27,sourceSlot,item);return;
  }
  var result=_store.OpenGuideTalismanBox(s.Selected,sourceSlot);
  if(result.Row==null){
   long srcItem=0;try{srcItem=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==sourceSlot).ItemId;}catch{}
   _log.Write($"DIAG talisman-box-reject27 id={s.Selected.Id} slot={sourceSlot} item={srcItem} reason=open");
   await SendAsync(stream,s,1,27,Packets.Fail(1),"talisman-box-rejected27");return;
  }
  ApplyTicketRow(s,result.Row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)sourceSlot);ack.AddRange(TalismanRow(result.Reward));Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,27,ack.ToArray(),"talisman-box-open27");
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(sourceSlot,result.Remaining>0?result.SourceItemId:uint.MaxValue,result.Remaining),"talisman-box-consumed14");
  await SendAsync(stream,s,0,13,TalismanInventory(result.Row),"talisman-box-inventory46");
  _log.Write($"DIAG talisman-box-open27 id={s.Selected.Id} slot={sourceSlot} source={result.SourceItemId} reward={result.Reward.Item} rewardSlot={result.Reward.Slot} remaining={result.Remaining}");
 }
 // C2S op1650 (COMPOUND_RUNE, 39 字节): 符文/护石合成.
 // 线格式 (110CN LocalRuneSynthesisPackets.Read): opaque[13] + group U8[13] + mode U8[14] + inputCount U32[15] + rarity U32[19] + slots[5] U16[23..32] + ticketTemplate U32[33] + ticketSlot U16[37].
 // ACK 1650: [1][U16 resultSlot][U32 resultItemId][U8 upgraded] (8 字节).
 private async Task HandleCompoundRuneAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=39){await SendAsync(stream,s,1,1650,Packets.Fail(20),"rune-compound-invalid1650");return;}
  byte group=body[13];
  byte mode=body[14];
  uint count=BitConverter.ToUInt32(body,15);
  uint rarityRaw=BitConverter.ToUInt32(body,19);
  var rawSlots=new ushort[5];
  for(int i=0;i<5;i++)rawSlots[i]=BitConverter.ToUInt16(body,23+i*2);
  if(group>2||mode>1||count!=3||rarityRaw>3||rawSlots.Take(3).Any(x=>x==ushort.MaxValue)||rawSlots[3]!=ushort.MaxValue||rawSlots[4]!=ushort.MaxValue){
   _log.Write($"DIAG rune-compound-invalid id={s.Selected?.Id} group={group} mode={mode} count={count} rarity={rarityRaw} body={Convert.ToHexString(body)}");
   await SendAsync(stream,s,1,1650,Packets.Fail(20),"rune-compound-shape1650");return;
  }
  int rarity=(int)rarityRaw;
  var slots=rawSlots.Take(3).ToArray();
  var res=_store.CompoundRuneOrTalisman(s.Selected,group,mode,rarity,slots);
  if(res.Row==null||res.Reward==null){await SendAsync(stream,s,1,1650,Packets.Fail(20),"rune-compound-fail1650");return;}
  ApplyTicketRow(s,res.Row);
  await SendAsync(stream,s,0,13,TalismanInventory(res.Row),"rune-compound-inv46");
  await SendAsync(stream,s,0,14,TalismanWorn14All(res.Row),"rune-compound-worn14");
  var ack=new List<byte>{1};
  Wire.PutU16(ack,(ushort)res.Reward.Slot);
  Wire.PutU32(ack,res.Reward.Item);
  ack.Add(res.Upgraded?(byte)1:(byte)0);
  await SendAsync(stream,s,1,1650,ack.ToArray(),"rune-compound-ok1650");
  _log.Write($"DIAG rune-compound-ok id={s.Selected.Id} group={group} mode={mode} rarity={rarity} in=[{string.Join(",",slots)}] out={res.Reward.Slot}:{res.Reward.Item} upgraded={res.Upgraded}");
 }
 // C2S op1817 (AUTOMATIC_COMPOUND_RUNE, 20 字节): 自动合成符文/护石.
 // 线格式: opaque[13] + group U8[13] (0=符文,1=普通护石,2=圣痕护石), mode U8[14], includeOwnProf U8[15], rarity I32[16..19].
 // ACK 1817: [1][U8 count] + count * ([U16 slot][U32 item][U8 upgraded][U8 0]).
 private async Task HandleAutomaticCompoundRuneAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length!=20){await SendAsync(stream,s,1,1817,Packets.Fail(20),"rune-auto-invalid1817");return;}
  byte group=body[13];
  byte mode=body[14];
  bool includeOwnProf=body[15]!=0;
  int rarity=BitConverter.ToInt32(body,16);
  if(group>2||mode>1||rarity<0||rarity>3){await SendAsync(stream,s,1,1817,Packets.Fail(20),"rune-auto-shape1817");return;}
  var res=_store.AutomaticCompoundRunes(s.Selected,group,mode,includeOwnProf,rarity);
  if(res.Row==null||res.Awards.Count==0){await SendAsync(stream,s,1,1817,Packets.Fail(20),"rune-auto-fail1817");return;}
  ApplyTicketRow(s,res.Row);
  await SendAsync(stream,s,0,13,TalismanInventory(res.Row),"rune-auto-inv46");
  await SendAsync(stream,s,0,14,TalismanWorn14All(res.Row),"rune-auto-worn14");
  var ack=new List<byte>{1,(byte)Math.Min(res.Awards.Count,255)};
  foreach(var a in res.Awards.Take(255)){
   Wire.PutU16(ack,a.Slot);
   Wire.PutU32(ack,a.Item);
   ack.Add(a.Upgraded?(byte)1:(byte)0);
   ack.Add(0);
  }
  await SendAsync(stream,s,1,1817,ack.ToArray(),"rune-auto-ok1817");
  _log.Write($"DIAG rune-auto-ok id={s.Selected.Id} group={group} mode={mode} includeOwnProf={includeOwnProf} rarity={rarity} awards={res.Awards.Count}");
 }
 // C2S op1651 (EQUIP_RUNE, 8 字节): 镶嵌符文到护石孔位.
 // 客户端字段顺序/目标槽存在版本差异：支持 [bagSlot, 320..328]/[320..328, bagSlot]、
 // [bagSlot, wornSlot(34..36), socketIndex(0..2)]、[bagSlot, socketIndex(0..8)]。
 private async Task HandleEquipRuneAsync(Stream stream,GameSession s,byte[] body){
  if(!CurrentPlayer(s)||s.Phase!="Town"||body.Length<4){await SendAsync(stream,s,1,1651,Packets.Fail(20),"rune-equip-invalid1651");return;}
  bool native=body.Length==8 && BitConverter.ToUInt16(body,0) is >=320 and <=328;
  var bag=CharStore.GetTalismanItems(s.Selected);
  ushort bagSlot=0;
  ushort targetSlot=0;
  if(native){
   targetSlot=BitConverter.ToUInt16(body,0);
   bagSlot=BitConverter.ToUInt16(body,2);
  }else{
   var vals=new List<ushort>();
   for(int i=0;i+1<body.Length&&vals.Count<4;i+=2)vals.Add(BitConverter.ToUInt16(body,i));
   bool hasSrc=false;
   var candidates=vals.Distinct().Where(v=>bag.Any(b=>b.Slot==v&&CharStore.IsRune(b.Item))).ToArray();
   // 优先取普通符文栏位 80..319 作为来源，避免目标槽 320..328 已有符文时把目标误当来源。
   if(candidates.Length>0){bagSlot=candidates.FirstOrDefault(v=>v>=80&&v<320);if(bagSlot==0)bagSlot=candidates[0];hasSrc=true;}
   if(hasSrc){
    var rest=vals.Where(v=>v!=bagSlot).ToArray();
    foreach(ushort v in rest)if(v>=320&&v<=328){targetSlot=v;break;}
    if(targetSlot==0){
     int wornSlot=rest.FirstOrDefault(v=>v>=34&&v<=36);
     if(wornSlot!=0){
      int sock=rest.FirstOrDefault(v=>v<=2);
      targetSlot=(ushort)(320+(wornSlot-34)*3+sock);
     }else{
      foreach(ushort v in rest)if(v<=8){targetSlot=(ushort)(320+v);break;}
     }
    }
   }
  }
  var src=bag.FirstOrDefault(b=>b.Slot==bagSlot);
  var locked=CharStore.GetTalismanSortLocks(s.Selected);
  var worn=CharStore.GetWornTalismans(s.Selected);
  int targetWornSlot=targetSlot>=320&&targetSlot<=328?34+(targetSlot-320)/3:0;
  var wornTal=worn.FirstOrDefault(t=>t.Slot==targetWornSlot&&t.Item>0);
  int socketIndex=targetSlot>=320&&targetSlot<=328?(targetSlot-320)%3:-1;
  if(src==null || locked.Contains(bagSlot) || locked.Contains(targetSlot) || bagSlot is <80 or >=320 || !CharStore.IsRune(src.Item) ||
     (native && BitConverter.ToUInt32(body,4)!=src.Item) ||
     bag.GroupBy(t=>t.Slot).Any(x=>x.Count()!=1) ||targetSlot<320||targetSlot>328 ||
     targetWornSlot==0||wornTal==null||wornTal.Sockets==null||socketIndex<0||socketIndex>=wornTal.Sockets.Length){
   _log.Write($"DIAG rune-equip-invalid1651 id={s.Selected.Id} body={Convert.ToHexString(body)} bagSlot={bagSlot} target={targetSlot}");
   await SendAsync(stream,s,1,1651,Packets.Fail(23),"rune-equip-fail1651");return;
  }
  var existing=bag.FirstOrDefault(b=>b.Slot==targetSlot);
  bag.Remove(src);
   if(existing!=null&&existing.Slot!=bagSlot){bag.Remove(existing);bag.Add(existing with {Slot=bagSlot});}
   bag.Add(src with {Slot=targetSlot});
  var before=s.Selected;
  CharRow saved=null;
  await _tradeGate.WaitAsync();
  try{
   if(GearChangeAllowed(s,before) && !CharStore.IsLockedForOpening(before,65536+targetWornSlot)){
    saved=_store.CommitTalismanMove(before,bag,worn);
    if(saved!=null)ApplyTicketRow(s,saved);
   }
  }finally{_tradeGate.Release();}
  if(saved==null){await SendAsync(stream,s,1,1651,Packets.Fail(1),"rune-equip-savefail1651");return;}
  // 先 N13(list=46) 重建符文/护石背包，再 N14(list=3,34..36) 重建穿戴护石符文关联，客户端处理 ACK1651 时才刷新 UI。
  await SendAsync(stream,s,0,13,TalismanInventory(saved),"rune-equip-inv46");
  await SendAsync(stream,s,0,14,TalismanWorn14All(saved),"rune-equip-worn14");
  var ack=new List<byte>{1};Wire.PutU16(ack,targetSlot);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,1651,ack.ToArray(),"rune-equip-ok1651");
  await RefreshRuneSkillsAsync(stream,s);
  _log.Write($"DIAG rune-equip-ok id={s.Selected.Id} from={bagSlot} to={targetSlot} item={src.Item} body={Convert.ToHexString(body)}");
 }
 private async Task RefreshRuneSkillsAsync(Stream stream,GameSession s){
  if(s.Selected==null || s.Phase!="Town")return;
  // List 46 and worn rows omit the actor's skill modifiers. Send the updated socket order before skills.
  await SendSelfActorAsync(stream,s,TownUserInfo549For(s),"rune-actor2");
  await RefreshTownSkillsAsync(stream,s);
 }
 private static bool IsTalismanMove(byte srcList,ushort srcSlot,byte dstList,ushort dstSlot){
  // DIAG talisman-move: 穿戴 46 → 3/17，槽位 34–36（dstSlot==65535 为自动穿戴，取第一个空护石栏）；卸下 3/17 → 46，槽位 34–36。
  if(srcList==46&&(dstList==3||dstList==17)&&(dstSlot==ushort.MaxValue||(dstSlot>=34&&dstSlot<=36)))return true;
  if(dstList==46&&(srcList==3||srcList==17)&&srcSlot>=34&&srcSlot<=36)return true;
  // 46 列表内整理/交换：护石 0..79、符文 80..319（320..328 是已镶嵌孔位，走 1651/1652）。
  if(srcList==46&&dstList==46&&srcSlot!=dstSlot&&srcSlot<320&&dstSlot<320&&(srcSlot<80)==(dstSlot<80))return true;
  return false;
 }
 private static byte[] TalismanWorn14(CharStore.TalismanItem worn){var data=new List<byte>{3};Wire.PutU16(data,1);data.AddRange(TalismanRow(worn));return data.ToArray();}
 private static byte[] TalismanWorn14Empty(int wornSlot){var data=new List<byte>{3};Wire.PutU16(data,1);data.AddRange(TalismanEmptyRow(wornSlot));return data.ToArray();}
 private static byte[] TalismanEmptyRow(int wornSlot){var row=new byte[153];BitConverter.GetBytes((ushort)wornSlot).CopyTo(row,0);BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(row,2);BitConverter.GetBytes(0u).CopyTo(row,6);return row;}
 private static byte[] TalismanWorn14All(CharRow row){var worn=CharStore.GetWornTalismans(row);var data=new List<byte>{3};Wire.PutU16(data,3);for(int slot=34;slot<=36;slot++){var t=worn.FirstOrDefault(x=>x.Slot==slot&&x.Item>0);data.AddRange(t!=null?TalismanRow(t):TalismanEmptyRow(slot));}return data.ToArray();}
 private MoveOutcome MoveTalisman(GameSession s,byte srcList,ushort srcSlot,byte dstList,ushort dstSlot,uint moveCount,uint sourceId,uint targetId){
  var selected=s.Selected;
  if(moveCount>1)return MoveFail("talisman move count > 1");
  static bool Matches(CharStore.TalismanItem item,uint id)=>item!=null ? item.Item==id : id is 0 or uint.MaxValue;
  var locked=CharStore.GetTalismanSortLocks(selected);
  if(srcList==46&&dstList==46){
   if(srcSlot>=320 || dstSlot>=320 || (srcSlot<80)!=(dstSlot<80))return MoveFail("invalid talisman bag range");
   var inner=CharStore.GetTalismanItems(selected);
   var moved=inner.FirstOrDefault(t=>t.Slot==srcSlot);
   if(moved==null)return MoveFail("talisman bag source empty");
   var swapped=inner.FirstOrDefault(t=>t.Slot==dstSlot);
   if(locked.Contains(srcSlot)||locked.Contains(dstSlot)||!Matches(moved,sourceId)||!Matches(swapped,targetId))
    return MoveFail("locked or stale rune/talisman move");
   inner.Remove(moved);
   if(swapped!=null)inner.Remove(swapped);
   inner.Add(moved with {Slot=dstSlot});
   if(swapped!=null)inner.Add(swapped with {Slot=srcSlot});
   var innerSaved=_store.CommitTalismanMove(selected,inner,CharStore.GetWornTalismans(selected));
   if(innerSaved==null)return MoveFail("persist failed");
   _log.Write($"DIAG op19-talisman-inner id={selected.Id} from={srcSlot} to={dstSlot} item={moved.Item} swapped={(swapped!=null?swapped.Item.ToString():"0")}");
   return new MoveOutcome(Ok:true,"",moved.Item,1u,dstSlot,MainBagChanged:false,WornChanged:false,new List<int>());
  }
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
  if(locked.Contains(bagSlot)|| !Matches(isUnequip?wornItem:incoming,sourceId)||
     dstSlot!=ushort.MaxValue&&!Matches(isUnequip?incoming:wornItem,targetId))
   return MoveFail("locked or stale talisman move");
  if(!CharStore.TryReturnSocketRunes(selected,bag,wornSlot,null,out _))
   return MoveFail("rune return blocked or bag full");
  if(incoming==null&&wornItem==null)return MoveFail("both talisman slots are empty");
  if(incoming!=null&&!CharStore.IsTalisman(incoming.Item))return MoveFail($"item {incoming.Item} is not a talisman");
  if(incoming!=null)bag.Remove(incoming);
  if(wornItem!=null)worn.Remove(wornItem);
  if(incoming!=null)worn.Add(incoming with { Slot=wornSlot });
  if(wornItem!=null)bag.Add(wornItem with { Slot=bagSlot });
  var saved=_store.CommitTalismanMove(selected,bag,worn);
  if(saved==null)return MoveFail("persist failed");
  ushort dstSlotOut=isUnequip?(ushort)bagSlot:(ushort)wornSlot;
  long itemId=incoming!=null?incoming.Item:wornItem.Item;
  _log.Write($"DIAG op19-talisman-move id={selected.Id} src={srcList}:{srcSlot} dst={dstList}:{dstSlot} item={itemId} wornSlot={wornSlot} bagSlot={bagSlot}");
  return new MoveOutcome(Ok:true,"",itemId,1u,dstSlotOut,MainBagChanged:false,WornChanged:false,new List<int>());
 }
}
