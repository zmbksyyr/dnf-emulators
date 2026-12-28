using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed record DungeonGroundDrop(uint Key,ushort Scene,long Item,long Count,uint Map,bool Picked=false,int Slot=-1,byte[]? Raw=null){
 public uint Quality {get;} = Raw==null && DungeonRewards.IsDropGear(Item) ? DungeonRewards.NewQuality() : 0;
}
public static partial class Packets {
 public static byte[] GroundDeath(ushort actor,ushort owner,IEnumerable<DungeonGroundDrop> drops){var rows=drops.ToArray();var b=new List<byte>();Wire.PutU16(b,actor);Wire.PutU16(b,(ushort)rows.Length);foreach(var d in rows){Wire.PutU32(b,d.Key);byte[] row;if(d.Raw!=null&&d.Raw.Length==153){row=JadeWire.ForClient(d.Raw);BitConverter.GetBytes(d.Scene).CopyTo(row,0);}else{row=new byte[153];BitConverter.GetBytes(d.Scene).CopyTo(row,0);BitConverter.GetBytes((uint)d.Item).CopyTo(row,2);BitConverter.GetBytes(d.Quality!=0 ? d.Quality : (uint)d.Count).CopyTo(row,6);BitConverter.GetBytes((ushort)RepairCatalog.MaxDurability((int)d.Item)).CopyTo(row,11);}b.AddRange(row);Wire.PutU16(b,ushort.MaxValue);Wire.PutU16(b,owner);}b.AddRange(new byte[]{0,0,255,0,0});return b.ToArray();}
 public static byte[] GroundPicked(DungeonGroundDrop d,ushort owner,int slot){var b=new List<byte>();Wire.PutU32(b,d.Key);Wire.PutU16(b,owner);b.AddRange(new byte[8]);Wire.PutU16(b,owner);Wire.PutU16(b,(ushort)slot);b.Add(0);return b.ToArray();}
}
public sealed partial class GameServer {
 private static DungeonGroundDrop AddWatcherGround(GameSession s,long item,long count)
 {
     ushort scene=500;
     while(s.GroundDrops.ContainsKey(10000u+scene))scene++;
     var drop=new DungeonGroundDrop(10000u+scene,scene,item,count,s.MapId);
     s.GroundDrops.Add(drop.Key,drop);
     return drop;
 }
 private async Task<bool> SendWatcherDropsAsync(Stream stream,GameSession s,ushort actor)
 {
     // Called after validating the death, before its actor is added to KilledByMap.
     if(s.DungeonId!=100002511 || s.Season is not {} run || run.Dungeon.Id!=s.DungeonId ||
        run.Dungeon.Boss!=s.MapId || s.SettlementStarted || s.WisdomLootGranted || s.PlayerDead ||
        !CurrentPlayer(s) || run.Expired(DateTimeOffset.UtcNow)) return false;
     var mobs=run.Monsters;
     var mob=mobs.FirstOrDefault(m=>m.Item1==actor);
     if(mob.Item1!=actor)return false;
     s.KilledByMap.TryGetValue(s.MapId,out var dead);
     bool cleared=mobs.All(m=>m.Item1==actor || dead?.Contains(m.Item1)==true);
     // 普利昂(109013261)：击杀瞬间单独掉落 1 个时间引导石，不再等 Boss 房清完才和其他掉落混在一起发。
     if(mob.Item2==109013261 && !cleared)
     {
         var prionDrop=AddWatcherGround(s,10312874,1);
         s.WatcherPrionDropped=true;
         await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,[prionDrop]),"watcher-prion-ground38");
         _log.Write($"DIAG watcher-prion-ground char={s.Selected.Id} maze={run.Dungeon.Maze} actor={actor} item={prionDrop.Item} count={prionDrop.Count} key={prionDrop.Key}");
         return true;
     }
     if(!cleared)return false;
     var watcherDrops=Drops.Read();
     var plan=s.WisdomRewardPlan??=DungeonRewards.PrepareWisdom(s.DungeonDifficulty,watcher:true,
         epicPerTenThousand:watcherDrops.Value("watcher","epicWeight"),mythicPerTenThousand:watcherDrops.Value("watcher","mythicWeight"));
     var loot=plan.Rewards.ToList();
     foreach(var m in mobs)
         if(m.Item2==109013271)loot.Add((10312874,3));
         else if(m.Item2==109013261 && !s.WatcherPrionDropped)loot.Add((10312874,1));
     var drops=new List<DungeonGroundDrop>();
     foreach(var item in loot)drops.Add(AddWatcherGround(s,item.Item,item.Count));
     s.WisdomLootGranted=true;s.WisdomLootPlan=loot;s.WatcherPrionDropped=true;
     await SendAsync(stream,s,0,38,GroundDeathWithPot(s,actor,0,drops),"watcher-ground38");
     _log.Write($"DIAG watcher-ground char={s.Selected.Id} maze={run.Dungeon.Maze} actor={actor} drops={drops.Count}");
     return true;
 }
 private static DungeonGroundDrop AddEndGuideGround(GameSession s,long item,long count)
 {
     ushort scene=500;
     while(s.GroundDrops.ContainsKey(10000u+scene))scene++;
     var drop=new DungeonGroundDrop(10000u+scene,scene,item,count,s.MapId);
     s.GroundDrops.Add(drop.Key,drop);
     return drop;
 }
 private async Task<bool> SendEndGuideStoneDropsAsync(Stream stream,GameSession s,ushort actor)
 {
     // 终末的引导(100002512)：小地图黄色标记的两个房间各有一只“凝结的终末之气息”(109013274)。
     // 官方规则：每只特殊怪物掉落 7~11 个时间引导石(10312874)。
     // 在死亡校验之后、写入 KilledByMap 之前调用；同房间重复上报会被上层死亡去重拦截。
     if(s.DungeonId!=100002512 || s.Season is not {} run || run.Dungeon.Id!=s.DungeonId ||
        s.SettlementStarted || s.PlayerDead || !CurrentPlayer(s) || run.Expired(DateTimeOffset.UtcNow)) return false;
     var mob=run.Monsters.FirstOrDefault(m=>m.Item1==actor);
     if(mob.Item2!=109013274)return false;
     // 数量走 GM 掉落管理（DropControl endguide）：min/max 存档快照，保存后下一次破坏石头立即生效。
     var drops=Drops.Read();
     int min=drops.Value("endguide","stoneMin"), max=drops.Value("endguide","stoneMax");
     if(min>max){min=DropControl.DefaultValue("endguide","stoneMin");max=DropControl.DefaultValue("endguide","stoneMax");}
     int count=max<=0?0:Random.Shared.Next(min,max+1);
     if(count<=0)
     {
         await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,Array.Empty<DungeonGroundDrop>()),"end-guidestone-ground38");
         _log.Write($"DIAG end-guidestone-ground char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} actor={actor} item=10312874 count=0 key=0");
         return true;
     }
     var drop=AddEndGuideGround(s,10312874,count);
     await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,[drop]),"end-guidestone-ground38");
     _log.Write($"DIAG end-guidestone-ground char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} actor={actor} item=10312874 count={count} key={drop.Key}");
     return true;
 }
 private async Task<bool> SendEndGuideEquipmentDropsAsync(Stream stream,GameSession s,ushort actor)
 {
     // 终末的引导(100002512)：Boss 房清空后，固定掉落的史诗（以及触发的额外神话）走地面掉落，由角色自行拾取。
     if(s.DungeonId!=100002512 || s.Season is not {} run || run.Dungeon.Id!=s.DungeonId ||
        run.Dungeon.Boss!=s.MapId || s.SettlementStarted || s.EndGuideLootDropped || s.PlayerDead ||
        !CurrentPlayer(s) || run.Expired(DateTimeOffset.UtcNow)) return false;
     var mobs=RoomMonstersFor(s);
     if(mobs.Length==0 || mobs.All(m=>m.Item1!=actor))return false;
     s.KilledByMap.TryGetValue(s.MapId,out var dead);
     bool cleared=mobs.All(m=>m.Item1==actor || dead?.Contains(m.Item1)==true);
     if(!cleared)return false;
     var drops=new List<DungeonGroundDrop>();
     foreach(var item in DungeonRewards.RollEndGuideEquipment(Drops.Read().Value("endguide","mythicWeight")))
         drops.Add(AddEndGuideGround(s,item,1));
     s.EndGuideLootDropped=true;
     await SendAsync(stream,s,0,38,GroundDeathWithPot(s,actor,0,drops),"endguide-equip-ground38");
     _log.Write($"DIAG endguide-equip-ground char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} actor={actor} drops=[{string.Join(",",drops.Select(d=>d.Item+"x"+d.Count+"@"+d.Key))}]");
     return true;
 }
 private async Task<bool> GrantWisdomLootAsync(Stream stream,GameSession s,uint actor){
  if(s.DungeonId!=100000151u||actor>ushort.MaxValue||Packets.WisdomPhase(s.MapId,(ushort)actor)!=8)return true;if(s.WisdomLootGranted)return true;
  if(!s.KilledByMap.TryGetValue(s.MapId,out var killed)||Packets.ClearedEnemyCount(s.MapId,killed)<Packets.RoomMonsterCount(s.MapId))return false;
  if(s.WisdomRewardPlan==null){var wisdomDrops=Drops.Read();s.WisdomRewardPlan=DungeonRewards.PrepareWisdom(s.DungeonDifficulty,
      epicPerTenThousand:wisdomDrops.Value("wisdom","epicWeight"),mythicPerTenThousand:wisdomDrops.Value("wisdom","mythicWeight"));}
  s.WisdomLootPlan??=s.WisdomRewardPlan.Rewards;ushort scene=500;foreach(var item in s.WisdomLootPlan){uint key=(uint)(10000+scene);s.GroundDrops[key]=new(key,scene++,item.Item,item.Count,s.MapId);}s.WisdomLootGranted=true;
  _log.Write($"DIAG wisdom-loot char={s.Selected.Id} map={s.MapId} rewards=[{string.Join(",",s.WisdomLootPlan)}]");
  await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,s.GroundDrops.Values.Where(d=>d.Map==s.MapId&&!d.Picked)),"wisdom-ground38");return true;
 }
 private async Task<bool> HandleDungeonPickupAsync(Stream stream,GameSession s,byte[] body){if(body.Length<4)return IsStoryDropRoom(s)||s.DungeonId is 100000151 or 100002511;if(!s.GroundDrops.TryGetValue(BitConverter.ToUInt32(body,0),out var drop)){if(!IsStoryDropRoom(s) && s.DungeonId is not (100000151 or 100002511) && !Packets.IsStorm(s.DungeonId))return false;await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-unknown43");return true;}
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||drop.Map!=s.MapId)return true;
  if(drop.Item==0){
   var run=s.StoryParty;
   if(run!=null && run.Winners.TryGetValue(drop.Key,out var winner)){
    s.GroundDrops[drop.Key]=drop with{Picked=true};
    await SendAsync(stream,s,1,43,new byte[]{1},"party-gold-replay43");
    await SendAsync(stream,s,0,39,Packets.PickupGoldResult39(drop.Key,winner,0),"party-gold-replay39");
    await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"party-gold-wallet14");
    return true;
   }
   if(!drop.Picked){
    // A concurrent character update can invalidate the snapshot used by the
    // conditional write. Retry only that conflict, with the same pickup receipt.
    var expected=s.Selected;
    var receipt=$"pickup:{s.DungeonEnteredAt.UtcTicks}:{drop.Key}";
    CharRow? credited=null;
    string reason="write";
    for(int attempt=0;attempt<2;attempt++){
     if(drop.Count is <=0 or >int.MaxValue){reason="invalid-count";break;}
     if(drop.Count>int.MaxValue-CharStore.GetGold(expected)){reason="wallet-overflow";}
     else{
      reason="write";
      credited=_store.GrantDungeonLoot(expected,receipt,new List<(long,long)>(),gold:(int)drop.Count);
      if(credited!=null)break;
     }
     if(attempt!=0 || !CurrentPlayer(s))break;
     var latest=_store.FindCharacter(expected.Id);
     if(latest==null || latest.AccountId!=expected.AccountId || latest.StateJson==expected.StateJson)break;
     expected=latest;
     _log.Write($"DIAG gold-pickup-retry43 char={expected.Id} dungeon={s.DungeonId} map={s.MapId} key={drop.Key} amount={drop.Count}");
    }
    if(credited==null){
     _log.Write($"DIAG gold-pickup-denied43 reason={reason} char={expected.Id} level={expected.Level} dungeon={s.DungeonId} map={s.MapId} key={drop.Key} amount={drop.Count} balance={CharStore.GetGold(expected)}");
     await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-gold-fail43");return true;
    }
    ApplyTicketRow(s,credited);
    if(run!=null && run.GoldKeys.Contains(drop.Key))await PublishStoryGoldAsync(s,run,drop);
    s.GroundDrops[drop.Key]=drop with{Picked=true};
   }
   await SendAsync(stream,s,1,43,new byte[]{1},"ground-gold43");
   await SendAsync(stream,s,0,39,Packets.PickupGoldResult39(drop.Key,(ushort)s.Selected.Id,(uint)drop.Count),"ground-gold39");
   await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(s.Selected)),"ground-gold14");
   return true;
  }
  // A repeated C43 must not replay the pickup animation or add the
  // ground quantity to an already updated stack in the client.
  if(drop.Picked){
   await SendAsync(stream,s,1,43,Packets.Ack(),"ground-already-picked43");
   return true;
  }
  byte[]? inventoryDelta=null;
  {
   if(drop.Item==PotFragments.Item){
    var saved=drop.Count==1 ? _store.PickPotFragment(s.Selected,s.DungeonId,DateTimeOffset.UtcNow) : null;
    if(saved==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"pot-fragment-denied43");return true;}
    ApplyTicketRow(s,saved);
    var stack=CharStore.GetInventory(saved).First(i=>i.ItemId==PotFragments.Item);
    drop=drop with{Picked=true,Slot=stack.Slot};
    s.GroundDrops[drop.Key]=drop;
    await SendAsync(stream,s,0,14,Packets.UpdateItem14(stack.Slot,stack.ItemId,stack.Count),"pot-fragment14");
    await SyncCommonInventoryAsync(stream,s);
   }else if(JadeInventory.IsJade(drop.Item)){
    var raw=drop.Raw??JadeInventory.Create(drop.Item,s.MiangRun?.Compass.Floor??1);
    int jslot=JadeInventory.FreeSlot(s.Selected,drop.Item);if(jslot<0){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-jade-full43");return true;}
    var jrow=_store.AddJadeItem(s.Account!,s.Selected.Id,drop.Item,raw);if(jrow==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-jade-fail43");return true;}
    ApplyTicketRow(s,jrow);drop=drop with{Picked=true,Slot=jslot};await SendJadesAsync(stream,s);
   }else if(JadeInventory.IsCompass(drop.Item)){
    var raw=drop.Raw??JadeInventory.CreateCompass(drop.Item);
    int cslot=JadeInventory.FreeCompassSlot(s.Selected);if(cslot<0){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-compass-full43");return true;}
    var crow=_store.AddCompassItem(s.Account!,s.Selected.Id,drop.Item,raw);if(crow==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-compass-fail43");return true;}
    ApplyTicketRow(s,crow);drop=drop with{Picked=true,Slot=cslot};await SendCompassesAsync(stream,s);
   }else{
    var specialBefore=CharStore.GetTalismanItems(s.Selected);var before=CharStore.GetInventory(s.Selected);var row=_store.GrantDungeonLoot(s.Selected,$"pickup:{s.DungeonEnteredAt.UtcTicks}:{drop.Key}",new List<(long,long)>{(drop.Item,drop.Count)},groundQuality:drop.Quality);if(row==null){await SendAsync(stream,s,1,43,Packets.Fail(22),"ground-full43");return true;}ApplyTicketRow(s,row);
    if(CharStore.IsPetGrant(drop.Item)){
     var pet=PetInventory.Read(row).Last(p=>p.Item==drop.Item && p.Slot<=271);
     drop=drop with{Picked=true,Slot=pet.Slot};
    }else if(CharStore.IsRune(drop.Item)||CharStore.IsTalisman(drop.Item)){
     var next=CharStore.GetTalismanItems(row).First(i=>i.Item==drop.Item&&specialBefore.All(old=>old.Slot!=i.Slot));drop=drop with{Picked=true,Slot=next.Slot};
     await SendAsync(stream,s,0,13,TalismanInventory(row),"ground-rune-inventory46");
    }else{var next=CharStore.GetInventory(row).First(i=>i.ItemId==drop.Item&&!before.Contains(i));drop=drop with{Picked=true,Slot=next.Slot};
      if(drop.Item is not (Stella21.Note or Stella21.Gold))
          inventoryDelta=Packets.UpdateItem14(next.Slot,next.ItemId,next.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row));
    }
   }
   s.GroundDrops[drop.Key]=drop;
   if(Blade2021.Enabled && BladeSongDungeons.IsActivityDungeon(s.DungeonId) && Blade2021.Gear(drop.Item))
       await JournalFact(stream,s,b=>{
          Blade2021.Bump(b,5);
          b.Equipment[drop.Item]=b.Equipment.GetValueOrDefault(drop.Item)+1;
       },false);
   if(Activities.Active(Festival.Explore) && DungeonRewards.IsDropGear(drop.Item)){
    var progress=_store.GetSeason(s.Account);progress.Reset(DateTimeOffset.UtcNow);
    Festival.Milestone(progress,"gear",1,1);
    if(s.DungeonId is 100000151 or 100002511 or 100002512 || Festival.IsDaily(s.DungeonId))
        Festival.Milestone(progress,"lucky",DungeonRewards.ExploreGearPoints(drop.Item),1);
    await CommitSeasonAsync(stream,s,progress);
   }}
  // N39 removes the world object. Apply the absolute stack count last,
  // in the actual V34 container, including music notes in list 45.
  await SendAsync(stream,s,1,43,Packets.Ack(),"ground-pick43");
  await SendAsync(stream,s,0,39,Packets.GroundPicked(drop,(ushort)s.Selected.Id,drop.Slot),"ground-remove39");
  if(CharStore.IsPetGrant(drop.Item))await SendPetsAsync(stream,s);
  if(inventoryDelta!=null)await SendAsync(stream,s,0,14,inventoryDelta,"ground-item14");
  if(drop.Item is Stella21.Note or Stella21.Gold)await SyncCommonInventoryAsync(stream,s);
  return true;
 }
 private async Task<CharRow> GrantOculusLootAsync(Stream stream,GameSession s){
  // Oculus settlement reward (op46), mirroring the GrantWisdomLootAsync pattern
  // Counter, receipt and inventory or pending mail are a single durable write.
  // Item IDs from the client Script.pvf stackable catalog (D:\muse工作\stk-catalog.tsv):
  //   10313061 暴戾搜捕团的灵魂 [material] = 官网/17173 的"黑暗灵魂" (Grim Seeker's Dark Souls);
  //   10315126 被蚕食的灵魂 [material].
  // Flip reward (modes 0/2/6): 90-110 dark souls per clear while the weekly quota
  // lasts (17173: 通关翻牌保底 90-110; DFO: 90-110 Grim Seeker's Dark Souls).
  // Mode 3 special reward: 100 被蚕食的灵魂 (DNF 官网).
  // 净化的灵魂箱 (10313457) is NOT granted here: 官网/17173 confirm it is the
  // quest reward for 外传任务【复活圣殿】安息 after collecting 1260 dark
  // souls, not a clear drop; the quest ID is not in quest-catalog.json (no names),
  // so no quest wiring exists. Not guessed.
  // dungeon-rewards.json is NOT touched: it is an equipment-only pool (Gear[]),
  // and adding stackable material IDs there would make IsEquipment() treat souls
  // as gear (wrong slots + durability). Oculus rewards are granted directly here.
  ushort mode=s.SpecialPartyMode;
  bool expired=mode==3&&s.Oculus!=null&&s.Oculus.Expired(DateTimeOffset.UtcNow);
  if(expired){_log.Write($"DIAG oculus-settle-expired id={s.Selected?.Id} dungeon={s.DungeonId} mode={mode}");return s.Selected;}
  long item=mode==3?10315126L:10313061L;
  long count=mode==3?100L:Random.Shared.Next(90,111);
  var before=CharStore.GetInventory(s.Selected);
  var rewards=mode==3?new List<(long,long)>{(item,count)}:new List<(long,long)>{(10313058L,46L),(item,count)};
  var loot=_store.SettleDungeonReward(s.Selected,s.DungeonId,mode,s.DungeonEnteredAt,DateTimeOffset.UtcNow,rewards,out bool granted);
  if(loot==null)return null;
  if(!granted){s.FreeCardClaimed=true;s.OculusRewards=[];return s.Selected;}
  ApplyTicketRow(s,loot);s.FreeCardClaimed=true;s.OculusRewards=mode==3?new[]{((uint)item,(uint)count)}:new[]{(10313058u,46u),((uint)item,(uint)count)};
  foreach(var crystal in CharStore.GetInventory(loot).Where(i=>i.ItemId==10313058&&!before.Contains(i)))await SendAsync(stream,s,0,14,Packets.UpdateItem14(crystal.Slot,crystal.ItemId,crystal.Count),"oculus-crystal14");
  var next=CharStore.GetInventory(loot).FirstOrDefault(i=>i.ItemId==item&&!before.Contains(i));
  if(next.ItemId==item)await SendAsync(stream,s,0,14,Packets.UpdateItem14(next.Slot,next.ItemId,next.Count),"oculus-settle-reward14");
  _log.Write($"DIAG oculus-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} mode={mode} item={item} count={count}");
  await DeliverDungeonMailAsync(s);
  return s.Selected;
 }
}
