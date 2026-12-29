using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // Ozma raid (kind 8) — S4 client opcodes + S100 Anton protocol behavior.
 // S100 AntonProtocolHandler / AntonPackets are the behavior reference
 // (S100 cmd raid block +9, noti raid block +14 — verified enum positions):
 //   cmd 667 START_RAID: town -> Prepare (entry cost + weekly check) ->
 //     ack + noti 599 COST + noti 595 PREPARE_START_RAID + noti 597 TIMER.
 //   cmd 668 SET_RAID_WAITING: ack + noti 594 (2 bytes, S100 waiting-list shape).
 //   cmd 669 REJOIN_RAID: body U32 raidId must equal the run Id -> ack + re-project.
 //   cmd 670 RAID_MANAGER_WORK: b[0..4]==0, b[4..8]==charId, b[8..12]==0 -> ack.
 //   cmd 662 RAID_DO_BEHAVIOR / 663 RAID_SET_SYMBOL / 696 RAID_MONSTER_HP:
 //     in-dungeon only; ack (the S100 echo notis 583/584 have no S4 handler).
 //   cmd 867 RAID_REQUEST_RAID_MEMBERS: ack only
 //     (member-list / info reply formats are not in S100's Anton path).
 // Entry cost is an item (490021188 x1), NOT fatigue (ozma.etc [ENTRY COST];
 // wiki says fatigue 0). Weekly clear cap 2, daily entry cap 1.
 // The raid is created by START_RAID, not by CREATE_RAID (665): the S4 client
 // has NO handler for cmd 665/666 and no handler for noti 591/593, so the
 // Anton-style raid lobby does not exist in this client (see ozma-flow §6).
 private async Task<bool> HandleOzmaRaidAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body) {
  if (op == 667) return await StartOzmaRaidAsync(stream, s, body);
  if (s.Ozma == null) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-no-raid"); return true; }
  var now = DateTimeOffset.UtcNow;
  s.Ozma.Tick(now);
  switch (op) {
   case 668:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-waiting-ack668");
    await SendAsync(stream, s, 0, 580, new byte[2], "ozma-waiting-modify594");
    _log.Write($"DIAG ozma-waiting id={s.Selected?.Id} raid={s.Ozma.Id}");
    return true;
   case 669: {
    if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.Ozma.Id) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-rejoin-mismatch669"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-rejoin-ack669");
    await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "ozma-rejoin-prepare595");
    await SendRaidClockAsync(s,now);
    _log.Write($"DIAG ozma-rejoin id={s.Selected?.Id} raid={s.Ozma.Id}");
    return true;
   }
   case 670: {
    if (body.Length < 12 || BitConverter.ToUInt32(body, 0) != 0 || BitConverter.ToUInt32(body, 4) != (uint)(s.Selected?.Id ?? 0) || BitConverter.ToUInt32(body, 8) != 0) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-manager-invalid670"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-manager-ack670");
    return true;
   }
   case 662: {
    if (s.Phase != "Dungeon" || s.Ozma == null) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-behavior-outside662"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-behavior-ack662");
    _log.Write($"DIAG ozma-behavior id={s.Selected?.Id} dungeon={s.DungeonId} bytes={Convert.ToHexString(body)}");
    return true;
   }
   case 663: {
    if (s.Ozma==null || s.Phase != "Dungeon" || body.Length < 12) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-symbol-outside663"); return true; }
    lock(s.Ozma.Symbols) s.Ozma.Symbols[BitConverter.ToUInt32(body, 4)] = body[8];
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-symbol-ack663");
    _log.Write($"DIAG ozma-symbol id={s.Selected?.Id} key={BitConverter.ToUInt32(body, 4)} value={body[8]}");
    return true;
   }
   case 696: {
    if (s.Phase != "Dungeon") { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-monsterhp-outside696"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-monsterhp-ack696");
    _log.Write($"DIAG ozma-monsterhp id={s.Selected?.Id} dungeon={s.DungeonId} bytes={Convert.ToHexString(body)}");
    return true;
   }
   case 867:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-members-ack867");
    return true;
  }
  return false;
 }
 private async Task<bool> StartOzmaRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-phase667"); return true; }
  if (s.Ozma != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-active667"); return true; }
  await _partyGate.WaitAsync();
  try {
   // 普通模式 黑色大地指向仪 (490021188)，引导/小队模式 破碎的黑色大地指向仪 (490021190)。
   long ticketItem = RaidEntryTicket(s);
   // Solo players have no party yet: create one (same Join as op12 special create).
   if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
   var party = RaidStartMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < (s.SpecialPartyMode is 2 or 5 or 6 ? 1 : 2) || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   foreach (var p in party) {
    if (p.Selected == null || p.Selected.Level < OzmaRun.MinLevel) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-level667"); _log.Write($"DIAG ozma-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]"); return true; }
    var counts = CharStore.GetDungeonCounts(p.Selected, now);
    if (!_store.UnlimitedEntries && (counts.OzmaDaily >= OzmaRun.DailyEntryCap || counts.OzmaWeekly >= OzmaRun.WeeklyClearCap)) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-count667"); _log.Write($"DIAG ozma-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.OzmaDaily} weekly={counts.OzmaWeekly}"); return true; }
    if (CharStore.GetInventory(p.Selected).Where(i => i.ItemId == ticketItem).Sum(i => i.Count) < OzmaRun.EntryCostCount) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-cost667"); _log.Write($"DIAG ozma-start-cost party={s.PartyId} char={p.Selected.Id} item={ticketItem}"); return true; }
   }
   var rows = _store.StartRaidParty(party.Select(p => p.Selected).ToArray(), 8, now, party.Select(_ => ticketItem).ToArray());
   if (rows == null) {
       await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "ozma-start-entry667");
       return true;
   }
   var run = new OzmaRun((uint)s.Selected.Id, now);
            run.Link.Start(party, _parties);
            foreach(var member in party)run.ApplyDestructionStage(member.Selected);
   for (int i = 0; i < party.Length; i++) {
    party[i].OzmaPersonal=null;
    party[i].Ozma = run;
    party[i].OzmaRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = party[i].PartyId;
    party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
    party[i].SpecialPartyMode = 0;
    ApplyTicketRow(party[i], rows[i]);
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "ozma-start-ack667");
   foreach (var p in party) {
    long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == ticketItem).Sum(i => i.Count);
    await SendAsync(p.Stream, p, 0, 585, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "ozma-start-prepare595");
    if(ackOp!=658)await SendRaidClockAsync(p,now); // C658 refreshes after N578.
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkOzmaClearAsync(GameSession s) {
  if (s.SpecialRunKind != 8 || s.Ozma == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Ozma;
  byte phaseBefore=run.Phase;
  bool wasFinished=run.Finished, wasInBreak=run.InBreak;
  int elapsed=(int)Math.Max(0,(now-run.PhaseStartedAt).TotalSeconds);
  bool fresh=!run.Cleared.Contains(s.DungeonId);
  bool changed = run.MarkCleared(s.DungeonId, now);
  if(fresh && run.Cleared.Contains(s.DungeonId))
  {
      bool guide=OzmaRun.IsGuideDungeon(s.DungeonId)||OzmaRun.IsSquadDungeon(s.DungeonId);
      bool Defeated(uint code)=>s.KilledByMap.Any(room=>room.Value.Any(actor=>actor<=ushort.MaxValue &&
          Packets.TryGetRoomMonster(room.Key,(ushort)actor,out var type,out _,out _) && type==code));
      if(guide?Defeated(109012551):s.DungeonId==100000593)await SyncOzmaMeterAsync(s,"expand",guide?1:0);
      if(guide?Defeated(109012570):s.DungeonId==100000609)await SyncOzmaMeterAsync(s,"heal",guide?1:0);
  }
  if (!changed) return;
  _log.Write($"DIAG ozma-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} break={run.InBreak} chaos={run.ChaosLevel} cleared=[{string.Join(",", run.Cleared)}] unlocked=[{string.Join(",", run.Unlocked)}]");
  bool phase1Done=!wasFinished&&phaseBefore==1&&!wasInBreak&&run.InBreak;
  bool phase2Done=!wasFinished&&run.Finished;
  if(phase1Done)await SettleRaidStageAsync(s,1,false,elapsed);
  if(phase2Done){
    if(run.Link.Team)foreach(var peer in LinkedPlayers(s))await SendOzmaStatusAsync(peer,run);
    await SettleRaidStageAsync(s,2,true,elapsed);
  }
  await RefreshRaidClocksAsync(s,now);
 }
 // op46 settlement for Ozma raid: 阶段奖励统一由 N588/N587 翻牌结算发放
 // (ozma.etc 的普通/引导/小队 party_card + squad_item 奖励池)，这里不产生自由翻牌。
 private Task<CharRow> GrantOzmaLootAsync(Stream stream, GameSession s) {
  s.OzmaRewards = Array.Empty<(uint, uint)>();
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return Task.FromResult(s.Selected);
  s.CardEquipment = 0;
  s.FreeCardClaimed = true;
  _log.Write($"DIAG ozma-settle-raid-stage id={s.Selected?.Id} dungeon={s.DungeonId} phase={run.Phase} draw={s.RaidDraw!=null}");
  return Task.FromResult(s.Selected);
 }
}
