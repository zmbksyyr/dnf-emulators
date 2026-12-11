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
    await SendAsync(stream, s, 0, 594, new byte[2], "ozma-waiting-modify594");
    _log.Write($"DIAG ozma-waiting id={s.Selected?.Id} raid={s.Ozma.Id}");
    return true;
   case 669: {
    if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.Ozma.Id) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "ozma-rejoin-mismatch669"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "ozma-rejoin-ack669");
    await SendAsync(stream, s, 0, 595, Array.Empty<byte>(), "ozma-rejoin-prepare595");
    await SendAsync(stream, s, 0, 597, s.Ozma.TimerPacket(now), "ozma-rejoin-timer597");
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
 private async Task<bool> StartOzmaRaidAsync(Stream stream, GameSession s, byte[] body) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-phase667"); return true; }
  if (s.Ozma != null) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-active667"); return true; }
  await _partyGate.WaitAsync();
  try {
   // Solo players have no party yet: create one (same Join as op12 special create).
   if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
   var party = SpecialMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < 1 || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   foreach (var p in party) {
    if (p.Selected == null || p.Selected.Level < OzmaRun.MinLevel) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-level667"); _log.Write($"DIAG ozma-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]"); return true; }
    var counts = CharStore.GetDungeonCounts(p.Selected, now);
    if (counts.OzmaDaily >= OzmaRun.DailyEntryCap || counts.OzmaWeekly >= OzmaRun.WeeklyClearCap) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-count667"); _log.Write($"DIAG ozma-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.OzmaDaily} weekly={counts.OzmaWeekly}"); return true; }
    if (CharStore.GetInventory(p.Selected).Where(i => i.ItemId == OzmaRun.EntryCostItem).Sum(i => i.Count) < OzmaRun.EntryCostCount) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "ozma-start-cost667"); _log.Write($"DIAG ozma-start-cost party={s.PartyId} char={p.Selected.Id} item={OzmaRun.EntryCostItem}"); return true; }
   }
   // One commit per member: consume the entry item + record the daily entry.
   var rows = new CharRow[party.Length];
   for (int i = 0; i < party.Length; i++) {
    var paid = _store.SpendItem(party[i].Selected, OzmaRun.EntryCostItem, OzmaRun.EntryCostCount);
    if (paid == null) { await SendAsync(stream, s, 1, 667, Packets.Fail(22), "ozma-start-spend667"); return true; }
    var entered = _store.RecordOzmaEntry(paid, now, out bool granted);
    if (entered == null || !granted) { await SendAsync(stream, s, 1, 667, Packets.Fail(22), "ozma-start-entry667"); return true; }
    rows[i] = entered;
   }
   var run = new OzmaRun((uint)s.Selected.Id, now);
   for (int i = 0; i < party.Length; i++) {
    party[i].Ozma = run;
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = s.PartyId;
    party[i].SpecialRunMembers = party.Length;
    party[i].SpecialPartyMode = 0;
    ApplyTicketRow(party[i], rows[i]);
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, 667, Packets.Ack(), "ozma-start-ack667");
   foreach (var p in party) {
    long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == OzmaRun.EntryCostItem).Sum(i => i.Count);
    await SendAsync(p.Stream, p, 0, 599, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 595, Array.Empty<byte>(), "ozma-start-prepare595");
    await SendAsync(p.Stream, p, 0, 597, run.TimerPacket(now), "ozma-start-timer597");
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
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 597, run.TimerPacket(now), "ozma-clear-timer597");
 }
 // op46 settlement for Ozma raid dungeons (cf. GrantOculusLootAsync).
 // P1 dungeon clear: squad_item 490021367 x1 (ozma.etc P1 CLEAR REWARD).
 // P2 full clear (throne_3 100000612): flip card + privilege card + squad
 // items, weekly clear +1, noti 601 REWARD_LIST + noti 602 RESULT.
 // Intermediate P2 dungeons (608/609/610/611) grant nothing by themselves.
 private async Task<CharRow> GrantOzmaLootAsync(Stream stream, GameSession s) {
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return s.Selected;
  var now = DateTimeOffset.UtcNow;
  if (OzmaRun.IsPhase1(s.DungeonId)) {
   var before = CharStore.GetInventory(s.Selected);
   var loot = _store.GrantDungeonLoot(s.Selected, $"ozma-settle:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}", new List<(long, long)> { (490021367L, 1L) });
   if (loot == null) { _log.Write($"DIAG ozma-settle-full id={s.Selected?.Id} dungeon={s.DungeonId} item=490021367"); return s.Selected; }
   ApplyTicketRow(s, loot);
   var next = CharStore.GetInventory(loot).FirstOrDefault(i => i.ItemId == 490021367 && !before.Contains(i));
   if (next.ItemId == 490021367) await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(next.Slot, next.ItemId, next.Count), "ozma-settle-reward14");
   _log.Write($"DIAG ozma-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} phase=1 item=490021367 count=1");
   return loot;
  }
  if (s.DungeonId != 100000612u) { _log.Write($"DIAG ozma-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId} phase=2"); return s.Selected; }
  var cleared = _store.RecordOzmaClear(s.Selected, now, out bool granted);
  if (cleared == null) { _log.Write($"DIAG ozma-reward-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}"); return s.Selected; }
  if (!granted) { _log.Write($"DIAG ozma-reward-quota id={s.Selected?.Id} dungeon={s.DungeonId}"); return cleared; }
  // Flip card: 93.75% 490021439 / 3.125% 490022011 / 3.125% 490022012.
  int roll = Random.Shared.Next(10000);
  long card = roll < 9375 ? 490021439L : roll < 9687 ? 490022011L : 490022012L;
  var rewards = new List<(long, long)> { (card, 1L), (490709037L, 1L) };
  // Squad items (ozma.etc P2 CLEAR REWARD, weights are the etc numbers).
  (long item, int weight)[] squad = { (490021369L, 710), (490021370L, 1610), (490021371L, 1720), (490021372L, 1870), (490021373L, 800), (490021374L, 1500), (490021377L, 200), (490021378L, 500), (490021379L, 100), (490021380L, 800), (490021381L, 10), (490024594L, 100), (490024595L, 80) };
  int total = squad.Sum(x => x.weight);
  int pick = Random.Shared.Next(total);
  foreach (var (item, weight) in squad) { pick -= weight; if (pick < 0) { rewards.Add((item, 1L)); break; } }
  var beforeAll = CharStore.GetInventory(cleared);
  var lootAll = _store.GrantDungeonLoot(cleared, $"ozma-settle:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}", rewards);
  if (lootAll == null) { _log.Write($"DIAG ozma-settle-full id={s.Selected?.Id} dungeon={s.DungeonId} card={card}"); return cleared; }
  ApplyTicketRow(s, lootAll);
  foreach (var (item, _) in rewards) {
   var next = CharStore.GetInventory(lootAll).FirstOrDefault(i => i.ItemId == item && !beforeAll.Contains(i));
   if (next.ItemId == item) await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(next.Slot, next.ItemId, next.Count), "ozma-settle-reward14");
  }
  long clearSeconds = (long)(now - run.PhaseStartedAt).TotalSeconds;
  await SendAsync(stream, s, 0, 601, OzmaRun.RewardPacket((ushort)s.Selected.Id, s.Selected.Name, (byte)s.Selected.Job, 1, 0, card, 1), "ozma-reward-list601");
  await SendAsync(stream, s, 0, 602, run.ResultPacket(clearSeconds), "ozma-result602");
  _log.Write($"DIAG ozma-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} phase=2 card={card} rewards=[{string.Join(",", rewards.Select(r => $"{r.Item1}x{r.Item2}"))}]");
  return lootAll;
 }
}
