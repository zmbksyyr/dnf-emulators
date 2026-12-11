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
    await SendAsync(stream, s, 0, 594, new byte[2], "prey-waiting-modify594");
    _log.Write($"DIAG prey-waiting id={s.Selected?.Id} raid={s.Prey.Id}");
    return true;
   case 669: {
    if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.Prey.Id) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "prey-rejoin-mismatch669"); return true; }
    await SendAsync(stream, s, 1, op, Packets.Ack(), "prey-rejoin-ack669");
    await SendAsync(stream, s, 0, 595, Array.Empty<byte>(), "prey-rejoin-prepare595");
    await SendAsync(stream, s, 0, 597, s.Prey.TimerPacket(now), "prey-rejoin-timer597");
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
 private async Task<bool> StartPreyRaidAsync(Stream stream, GameSession s, byte[] body) {
  if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-phase667"); return true; }
  if (s.Prey != null) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-active667"); return true; }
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
   if (!leader || !waiting || party.Length < 1 || party.Length > PreyRun.MemberMax) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var ticketPerMember = new long[party.Length];
   foreach (var (p, i) in party.Select((p, i) => (p, i))) {
    if (p.Selected == null || p.Selected.Level < PreyRun.MinLevel) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-level667"); _log.Write($"DIAG prey-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]"); return true; }
    var counts = CharStore.GetDungeonCounts(p.Selected, now);
    if (counts.PreyDaily >= PreyRun.DailyEntryCap || counts.PreyWeekly >= PreyRun.WeeklyEntryCap) { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-count667"); _log.Write($"DIAG prey-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.PreyDaily} weekly={counts.PreyWeekly}"); return true; }
    var inv = CharStore.GetInventory(p.Selected);
    if (inv.Where(x => x.ItemId == PreyRun.EntryCostItem).Sum(x => x.Count) >= PreyRun.EntryCostCount) ticketPerMember[i] = PreyRun.EntryCostItem;
    else if (inv.Where(x => x.ItemId == PreyRun.EntryCostItemGuide).Sum(x => x.Count) >= PreyRun.EntryCostCount) ticketPerMember[i] = PreyRun.EntryCostItemGuide;
    else { await SendAsync(stream, s, 1, 667, Packets.Fail(20), "prey-start-cost667"); _log.Write($"DIAG prey-start-cost party={s.PartyId} char={p.Selected.Id} item={PreyRun.EntryCostItem}/{PreyRun.EntryCostItemGuide}"); return true; }
   }
   // One commit per member: consume the entry ticket + record the entry.
   var rows = new CharRow[party.Length];
   for (int i = 0; i < party.Length; i++) {
    var paid = _store.SpendPreyTicket(party[i].Selected, ticketPerMember[i], PreyRun.EntryCostCount);
    if (paid == null) { await SendAsync(stream, s, 1, 667, Packets.Fail(22), "prey-start-spend667"); return true; }
    var entered = _store.RecordPreyEntry(paid, now, out bool granted);
    if (entered == null || !granted) { await SendAsync(stream, s, 1, 667, Packets.Fail(22), "prey-start-entry667"); return true; }
    rows[i] = entered;
   }
   var run = new PreyRun((uint)s.Selected.Id, now);
   for (int i = 0; i < party.Length; i++) {
    party[i].Prey = run;
    party[i].SpecialRunKind = 9;
    party[i].SpecialRunPartyId = s.PartyId;
    party[i].SpecialRunMembers = party.Length;
    party[i].SpecialPartyMode = 0;
    ApplyTicketRow(party[i], rows[i]);
   }
   _log.Write($"DIAG prey-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, 667, Packets.Ack(), "prey-start-ack667");
   foreach (var p in party) {
    long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == PreyRun.EntryCostItem || i.ItemId == PreyRun.EntryCostItemGuide).Sum(i => i.Count);
    await SendAsync(p.Stream, p, 0, 599, PreyRun.CostPacket((ushort)p.Selected.Id, true, left), "prey-start-cost599");
    await SendAsync(p.Stream, p, 0, 595, Array.Empty<byte>(), "prey-start-prepare595");
    await SendAsync(p.Stream, p, 0, 597, run.TimerPacket(now), "prey-start-timer597");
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
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 597, run.TimerPacket(now), "prey-clear-timer597");
 }
 // op46 settlement for Prey raid dungeons (cf. GrantOculusLootAsync).
 // The flip reward is granted ONLY on the sky nest clear (5003, Isis kill),
 // and ONLY when the personal threshold is met (report §3.4): P1 clear >= 2
 // maps AND a P2 boss-kill clear, else "被献祭" (raid succeeds, this
 // character gets nothing). Other Prey dungeons grant nothing at op46.
 // Flip reward: 永恒的黑瞳石 (10308559) x17 — 17173 low guarantee 17 and
 // the PVF flip package 10308706 "永恒的黑瞳石 (17个)" agree on 17; the
 // 16 (houyou) and 18 (1403) figures are also cited, so 17 is the
 // best-evidenced value, not a guess. Team awards (不渝之咏 50/150) are NOT
 // granted: the PVF marks 10306808 "(旧) 不渝之咏" and the current-version
 // ID is unverified (report §3.2). No noti 601/602: the raid-result packet
 // contents for Prey are unverified (Ozma's shapes are Ozma-specific).
 private async Task<CharRow> GrantPreyLootAsync(Stream stream, GameSession s) {
  var run = s.Prey;
  if (run == null || !PreyRun.IsPreyDungeon(s.DungeonId)) return s.Selected;
  if (s.DungeonId != 5003u) { _log.Write($"DIAG prey-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId} phase={run.Phase}"); return s.Selected; }
  uint charId = (uint)(s.Selected?.Id ?? 0);
  if (!run.RewardEligible(charId)) { _log.Write($"DIAG prey-settle-sacrificed id={s.Selected?.Id} dungeon={s.DungeonId} p1={(run.ClearedP1ByChar.TryGetValue(charId, out int n) ? n : 0)} p2boss={run.ClearedP2BossByChar.Contains(charId)}"); return s.Selected; }
  var before = CharStore.GetInventory(s.Selected);
  var loot = _store.GrantDungeonLoot(s.Selected, $"prey-settle:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}", new List<(long, long)> { (10308559L, 17L) });
  if (loot == null) { _log.Write($"DIAG prey-settle-full id={s.Selected?.Id} dungeon={s.DungeonId} item=10308559 count=17"); return s.Selected; }
  ApplyTicketRow(s, loot);
  var next = CharStore.GetInventory(loot).FirstOrDefault(i => i.ItemId == 10308559 && !before.Contains(i));
  if (next.ItemId == 10308559) await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(next.Slot, next.ItemId, next.Count), "prey-settle-reward14");
  _log.Write($"DIAG prey-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} item=10308559 count=17");
  return loot;
 }
}
