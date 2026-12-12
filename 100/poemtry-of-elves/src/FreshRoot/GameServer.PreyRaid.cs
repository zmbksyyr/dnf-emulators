using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // Prey-Isis raid (kind 9) — S4 client opcodes + S100 Anton protocol behavior.
 // The S4 raid ops are SHARED across raids (verified against the S4 client
 // handler table 2026-12-07, same numbers as Ozma kind 8):
 //   cmd 667 START_RAID, 668 SET_RAID_WAITING, 669 REJOIN_RAID,
 //   670 RAID_MANAGER_WORK, 662 RAID_DO_BEHAVIOR, 663 RAID_SET_SYMBOL,
 //   696 RAID_MONSTER_HP, 867 RAID_REQUEST_RAID_MEMBERS, 1353 REQUEST_RAID_INFO.
 //   noti 594 (waiting), 595 (PREPARE_START_RAID), 597 (TIMER),
 //   599 (ENTRY_COST_INFO), 601 (REWARD_LIST), 602 (RESULT).
 // Dispatch (GameServer.cs raid-op case) routes by active run: s.Prey != null
 // -> this handler; op 667 creation routes by channel (Ozma channel 109 ->
 // Ozma, otherwise Prey if the player holds the Prey ticket — the client
 // only sends 667 from a raid channel UI).
 // Entry cost is an item (10308560 team / 10309342 guide x1), NOT fatigue.
 // Daily entry 1, weekly entry 2 (RecordPreyEntry at start).
 // The raid has NO channel yet (Prey channel type: 没查到 — S100 and the S4
 // client PVF channel_info.etc have no Prey channel; do NOT guess a type).
 // Until the channel exists, the client cannot navigate to Prey through its
 // UI; the server side below is complete and ready for it. Single-player
 // (guide mode) is a 1-member raid: same flow, same dungeons.
 private async Task<bool> HandlePreyRaidAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body) {
  if (op == 667) return await StartPreyRaidAsync(stream, s, body);
  if (s.Prey == null) return false;
  var now = DateTimeOffset.UtcNow;
  s.Prey.Tick(now);
  switch (op) {
   case 668:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-waiting-ack668");
    await SendAsync(stream, s, 0, 580, new byte[2], "prey-waiting-modify594");
    _log.Write($"DIAG prey-waiting id={s.Selected?.Id} raid={s.Prey.Id}");
    return true;
   case 669: {
    if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.Prey.Id) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-rejoin-mismatch669"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-rejoin-ack669");
    await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "prey-rejoin-prepare595");
    await SendAsync(stream, s, 0, 583, s.Prey.TimerPacket(now), "prey-rejoin-timer597");
    _log.Write($"DIAG prey-rejoin id={s.Selected?.Id} raid={s.Prey.Id}");
    return true;
   }
   case 670: {
    if (body.Length < 12 || BitConverter.ToUInt32(body, 0) != 0 || BitConverter.ToUInt32(body, 4) != (uint)(s.Selected?.Id ?? 0) || BitConverter.ToUInt32(body, 8) != 0) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-manager-invalid670"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-manager-ack670");
    return true;
   }
   case 662: {
    if (s.Phase != "Dungeon" || s.Prey == null) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-behavior-outside662"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-behavior-ack662");
    _log.Write($"DIAG prey-behavior id={s.Selected?.Id} dungeon={s.DungeonId} bytes={Convert.ToHexString(body)}");
    return true;
   }
   case 663: {
    if (s.Phase != "Dungeon" || body.Length < 12) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-symbol-outside663"); return true; }
    s.Prey.Symbols[BitConverter.ToUInt32(body, 4)] = body[8];
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-symbol-ack663");
    _log.Write($"DIAG prey-symbol id={s.Selected?.Id} key={BitConverter.ToUInt32(body, 4)} value={body[8]}");
    return true;
   }
   case 696: {
    if (s.Phase != "Dungeon") { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-monsterhp-outside696"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-monsterhp-ack696");
    _log.Write($"DIAG prey-monsterhp id={s.Selected?.Id} dungeon={s.DungeonId} bytes={Convert.ToHexString(body)}");
    return true;
   }
   case 867:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-members-ack867");
    return true;
   case 1353:
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-info-ack1353");
    return true;
  }
  return false;
 }
 private async Task<bool> StartPreyRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-phase667"); return true; }
  if (s.Prey != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-active667"); return true; }
  // No Prey ticket at all -> do not consume the op: let the dispatcher try
  // Ozma (the client sends 667 from a raid channel UI; a player without a
  // Prey ticket is not starting Prey).
  long ownTickets = CharStore.GetInventory(s.Selected).Where(i => i.ItemId == PreyRun.EntryCostItem || i.ItemId == PreyRun.EntryCostItemGuide).Sum(i => i.Count);
  if (ownTickets < PreyRun.EntryCostCount) return false;
  await _partyGate.WaitAsync();
  try {
   // Solo players have no party yet: create one (same Join as op12 special create).
   if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
   var party = SpecialMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < (s.SpecialPartyMode is 2 or 5 or 6 ? 1 : 2) || party.Length > PreyRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var ticketPerMember = new long[party.Length];
   foreach (var (p, i) in party.Select((p, i) => (p, i))) {
    if (p.Selected == null || p.Selected.Level < PreyRun.MinLevel) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-level667"); _log.Write($"DIAG prey-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]"); return true; }
    var counts = CharStore.GetDungeonCounts(p.Selected, now);
    if (counts.PreyDaily >= PreyRun.DailyEntryCap || counts.PreyWeekly >= PreyRun.WeeklyEntryCap) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-count667"); _log.Write($"DIAG prey-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.PreyDaily} weekly={counts.PreyWeekly}"); return true; }
    var inv = CharStore.GetInventory(p.Selected);
    if (inv.Where(x => x.ItemId == PreyRun.EntryCostItem).Sum(x => x.Count) >= PreyRun.EntryCostCount) ticketPerMember[i] = PreyRun.EntryCostItem;
    else if (inv.Where(x => x.ItemId == PreyRun.EntryCostItemGuide).Sum(x => x.Count) >= PreyRun.EntryCostCount) ticketPerMember[i] = PreyRun.EntryCostItemGuide;
    else { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-cost667"); _log.Write($"DIAG prey-start-cost party={s.PartyId} char={p.Selected.Id} item={PreyRun.EntryCostItem}/{PreyRun.EntryCostItemGuide}"); return true; }
   }
   // One commit per member: consume the entry ticket + record the entry.
   var rows = new CharRow[party.Length];
   for (int i = 0; i < party.Length; i++) {
    var paid = _store.SpendPreyTicket(party[i].Selected, ticketPerMember[i], PreyRun.EntryCostCount);
    if (paid == null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "prey-start-spend667"); return true; }
    var entered = _store.RecordPreyEntry(paid, now, out bool granted);
    if (entered == null || !granted) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "prey-start-entry667"); return true; }
    rows[i] = entered;
   }
   var run = new PreyRun((uint)s.Selected.Id, now);
   for (int i = 0; i < party.Length; i++) {
    party[i].Prey = run;
    party[i].PreyRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 9;
    party[i].SpecialRunPartyId = s.PartyId;
    party[i].SpecialRunMembers = party.Length;
    party[i].SpecialPartyMode = 0;
    ApplyTicketRow(party[i], rows[i]);
   }
   _log.Write($"DIAG prey-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "prey-start-ack667");
   foreach (var p in party) {
    long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == PreyRun.EntryCostItem || i.ItemId == PreyRun.EntryCostItemGuide).Sum(i => i.Count);
    await SendAsync(p.Stream, p, 0, 585, PreyRun.CostPacket((ushort)p.Selected.Id, true, left), "prey-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "prey-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "prey-start-timer597");
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkPreyClearAsync(GameSession s) {
  if (s.SpecialRunKind != 9 || s.Prey == null || !PreyRun.IsPreyDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Prey;
  bool changed = run.MarkCleared(s.DungeonId, (uint)(s.Selected?.Id ?? 0), now);
  _log.Write($"DIAG prey-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} changed={changed} cleared=[{string.Join(",", run.Cleared)}] p1credit={(run.ClearedP1ByChar.TryGetValue((uint)(s.Selected?.Id ?? 0), out int n) ? n : 0)}");
  if (!changed) return;
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "prey-clear-timer597");
 }
 // op46 settlement for Prey raid dungeons — 对齐官网 a20190618version/page1.htm:
 //   一阶段 (狙击战/圣地): 保持手动翻牌 (FreeCardClaimed=false), 翻牌获得 不渝之咏 (10308807) x50 + 永恒的黑瞳石 (10308559) x5/6/9.
 //   二阶段 天空巢穴 (5003 / 400000046, 满足个人通关次数门槛 RewardEligible): 翻牌获得 不渝之咏 (10308807) x150 + 永恒的黑瞳石 (10308559) x11/12/13/24.
 //   其他二阶段辅助图或未满足个人通关次数: 无翻牌奖励 (FreeCardClaimed=true).
 private async Task<CharRow> GrantPreyLootAsync(Stream stream, GameSession s) {
  var run = s.Prey;
  s.PreyRewards = Array.Empty<(uint, uint)>();
  if (run == null || !PreyRun.IsPreyDungeon(s.DungeonId)) return s.Selected;
  if (PreyRun.IsPhase1(s.DungeonId)) {
   uint stones = Random.Shared.Next(100) switch { < 15 => 9u, < 55 => 6u, _ => 5u };
   s.PreyRewards = new (uint, uint)[] { (10308807u, 50u), (10308559u, stones) };
   s.CardEquipment = 0;
   s.FreeCardClaimed = false;
   _log.Write($"DIAG prey-settle-p1-card id={s.Selected?.Id} dungeon={s.DungeonId} stones={stones} undying=50");
   return s.Selected;
  }
  if (!PreyRun.IsSkyNest(s.DungeonId)) {
   s.CardEquipment = 0;
   s.FreeCardClaimed = true;
   _log.Write($"DIAG prey-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId} phase={run.Phase}");
   return s.Selected;
  }
  uint charId = (uint)(s.Selected?.Id ?? 0);
  if (!run.RewardEligible(charId)) {
   s.CardEquipment = 0;
   s.FreeCardClaimed = true;
   _log.Write($"DIAG prey-settle-sacrificed id={s.Selected?.Id} dungeon={s.DungeonId} p1={(run.ClearedP1ByChar.TryGetValue(charId, out int n) ? n : 0)} p2boss={run.ClearedP2BossByChar.Contains(charId)}");
   return s.Selected;
  }
  uint p2Stones = Random.Shared.Next(100) switch { < 10 => 24u, < 40 => 13u, < 70 => 12u, _ => 11u };
  s.PreyRewards = new (uint, uint)[] { (10308807u, 150u), (10308559u, p2Stones) };
  s.CardEquipment = 0;
  s.FreeCardClaimed = false;
  _log.Write($"DIAG prey-settle-p2-card id={s.Selected?.Id} dungeon={s.DungeonId} stones={p2Stones} undying=150");
  await Task.CompletedTask;
  return s.Selected;
 }
}
