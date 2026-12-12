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
 //   cmd 867 RAID_REQUEST_RAID_MEMBERS / 1353 REQUEST_RAID_INFO: ack only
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
    await SendAsync(stream, s, 0, 583, s.Ozma.TimerPacket(now), "ozma-rejoin-timer597");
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
    if (s.Phase != "Dungeon" || body.Length < 12) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-symbol-outside663"); return true; }
    s.Ozma.Symbols[BitConverter.ToUInt32(body, 4)] = body[8];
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
   case 1353:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-info-ack1353");
    return true;
  }
  return false;
 }
 private async Task<bool> StartOzmaRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-phase667"); return true; }
  if (s.Ozma != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-active667"); return true; }
  await _partyGate.WaitAsync();
  try {
   // Solo players have no party yet: create one (same Join as op12 special create).
   if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
   var party = SpecialMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < (s.SpecialPartyMode is 2 or 5 or 6 ? 1 : 2) || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   foreach (var p in party) {
    if (p.Selected == null || p.Selected.Level < OzmaRun.MinLevel) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-level667"); _log.Write($"DIAG ozma-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]"); return true; }
    var counts = CharStore.GetDungeonCounts(p.Selected, now);
    if (counts.OzmaDaily >= OzmaRun.DailyEntryCap || counts.OzmaWeekly >= OzmaRun.WeeklyClearCap) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-count667"); _log.Write($"DIAG ozma-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.OzmaDaily} weekly={counts.OzmaWeekly}"); return true; }
    if (CharStore.GetInventory(p.Selected).Where(i => i.ItemId == OzmaRun.EntryCostItem).Sum(i => i.Count) < OzmaRun.EntryCostCount) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-cost667"); _log.Write($"DIAG ozma-start-cost party={s.PartyId} char={p.Selected.Id} item={OzmaRun.EntryCostItem}"); return true; }
   }
   // One commit per member: consume the entry item + record the daily entry.
   var rows = new CharRow[party.Length];
   for (int i = 0; i < party.Length; i++) {
    var paid = _store.SpendItem(party[i].Selected, OzmaRun.EntryCostItem, OzmaRun.EntryCostCount);
    if (paid == null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "ozma-start-spend667"); return true; }
    var entered = _store.RecordOzmaEntry(paid, now, out bool granted);
    if (entered == null || !granted) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "ozma-start-entry667"); return true; }
    rows[i] = entered;
   }
   var run = new OzmaRun((uint)s.Selected.Id, now);
   for (int i = 0; i < party.Length; i++) {
    party[i].Ozma = run;
    party[i].OzmaRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = s.PartyId;
    party[i].SpecialRunMembers = party.Length;
    party[i].SpecialPartyMode = 0;
    ApplyTicketRow(party[i], rows[i]);
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "ozma-start-ack667");
   foreach (var p in party) {
    long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == OzmaRun.EntryCostItem).Sum(i => i.Count);
    await SendAsync(p.Stream, p, 0, 585, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "ozma-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "ozma-start-timer597");
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkOzmaClearAsync(GameSession s) {
  if (s.SpecialRunKind != 8 || s.Ozma == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Ozma;
  bool changed = run.MarkCleared(s.DungeonId, now);
  if (!changed) return;
  _log.Write($"DIAG ozma-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} break={run.InBreak} chaos={run.ChaosLevel} cleared=[{string.Join(",", run.Cleared)}] unlocked=[{string.Join(",", run.Unlocked)}]");
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "ozma-clear-timer597");
 }
 // op46 settlement for Ozma raid (官网 a20210618ozma/page5.html + ozma.etc):
 //   1 阶段阻截通关翻牌:
 //     普通团本: 混沌灵念 (490021192) 2~3 + 哀嚎的混沌怨念 (490021193) 3
 //     引导模式: 混沌灵念 3
 //     小队模式: 混沌灵念 4~5
 //   2 阶段击退最终图 (100000612 / 400001555 / 400001560) 通关翻牌 (周通关 +1, Noti 601/602):
 //     普通团本: 不渝之咏 (10308807) x200 + 混沌灵念 8~19 + 哀嚎的混沌怨念 8~19 + 概率黑色大地纹样
 //     引导模式: 不渝之咏 x120 + 混沌灵念 9/10/11/12/16 (+ 概率哀嚎的混沌怨念 x10 / 纹样)
 //     小队模式: 不渝之咏 x160 + 混沌灵念 12/13/14/15/16/20 (+ 概率哀嚎的混沌怨念 x15 / 纹样)
 //   存入 s.OzmaRewards, 保留玩家手动翻牌 (op71) 领取!
 private async Task<CharRow> GrantOzmaLootAsync(Stream stream, GameSession s) {
  s.OzmaRewards = Array.Empty<(uint, uint)>();
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return s.Selected;
  var now = DateTimeOffset.UtcNow;
  uint[] patterns = { 490021205u, 490021206u, 490021207u }; // 毁灭/绝望/恐怖的纹样
  if (OzmaRun.IsPhase1(s.DungeonId)) {
   var p1List = new List<(uint Item, uint Count)>();
   if (OzmaRun.IsGuideDungeon(s.DungeonId))
    p1List.Add((490021192u, 3u)); // 引导 1 阶段: 混沌灵念 x3
   else if (OzmaRun.IsSquadDungeon(s.DungeonId))
    p1List.Add((490021192u, (uint)Random.Shared.Next(4, 6))); // 小队 1 阶段: 混沌灵念 x4~5
   else {
    p1List.Add((490021192u, (uint)(Random.Shared.Next(100) < 20 ? 3 : 2)));
    p1List.Add((490021193u, 3u)); // 普通 1 阶段: 混沌灵念 2~3 + 哀嚎的混沌怨念 3
   }
   s.OzmaRewards = p1List.ToArray();
   s.CardEquipment = 0;
   s.FreeCardClaimed = false;
   _log.Write($"DIAG ozma-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} phase=1 items=[{string.Join(",", s.OzmaRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
   return s.Selected;
  }
  if (!OzmaRun.IsPhase2Final(s.DungeonId)) {
   s.FreeCardClaimed = true;
   s.CardEquipment = 0;
   _log.Write($"DIAG ozma-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId} phase=2");
   return s.Selected;
  }
  var cleared = _store.RecordOzmaClear(s.Selected, now, out bool granted);
  if (cleared == null) { _log.Write($"DIAG ozma-reward-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}"); return s.Selected; }
  if (!granted) {
   s.FreeCardClaimed = true;
   s.CardEquipment = 0;
   _log.Write($"DIAG ozma-reward-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
   return cleared;
  }
  var list = new List<(uint Item, uint Count)>();
  int roll = Random.Shared.Next(10000);
  if (OzmaRun.IsGuideDungeon(s.DungeonId)) {
   list.Add((10308807u, 120u)); // 不渝之咏 x120
   uint[] counts = { 9u, 10u, 11u, 12u, 16u };
   if (roll < 6500) list.Add((490021192u, counts[Random.Shared.Next(counts.Length)]));
   else if (roll < 8000) { list.Add((490021192u, 12u)); list.Add((490021193u, 10u)); }
   else { list.Add((490021192u, 9u)); list.Add((patterns[Random.Shared.Next(patterns.Length)], 1u)); }
  } else if (OzmaRun.IsSquadDungeon(s.DungeonId)) {
   list.Add((10308807u, 160u)); // 不渝之咏 x160
   uint[] counts = { 13u, 14u, 15u, 16u, 20u };
   if (roll < 6500) list.Add((490021192u, counts[Random.Shared.Next(counts.Length)]));
   else if (roll < 8000) { list.Add((490021192u, 15u)); list.Add((490021193u, 15u)); }
   else { list.Add((490021192u, 12u)); list.Add((patterns[Random.Shared.Next(patterns.Length)], 1u)); }
  } else {
   list.Add((10308807u, 200u)); // 不渝之咏 x200
   if (roll < 6000) {
    uint c1 = (uint)Random.Shared.Next(8, 12);
    uint c2 = (uint)Random.Shared.Next(8, 12);
    list.Add((490021192u, c1)); list.Add((490021193u, c2));
   } else if (roll < 8000) {
    list.Add((490021192u, 19u)); list.Add((490021193u, 19u));
   } else {
    list.Add((490021192u, 8u)); list.Add((490021193u, 8u));
    list.Add((patterns[Random.Shared.Next(patterns.Length)], 1u));
   }
  }
  s.OzmaRewards = list.ToArray();
  s.CardEquipment = 0;
  s.FreeCardClaimed = false; // 保持玩家手动翻牌!
  ApplyTicketRow(s, cleared);
  long clearSeconds = (long)(now - run.PhaseStartedAt).TotalSeconds;
  await SendAsync(stream, s, 0, 587, OzmaRun.RewardPacket((ushort)s.Selected.Id, s.Selected.Name, (byte)s.Selected.Job, 1, 0, 490021192L, 1), "ozma-reward-list601");
  await SendAsync(stream, s, 0, 588, run.ResultPacket(clearSeconds), "ozma-result602");
  _log.Write($"DIAG ozma-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} phase=2 items=[{string.Join(",", s.OzmaRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
  return cleared;
 }
}
