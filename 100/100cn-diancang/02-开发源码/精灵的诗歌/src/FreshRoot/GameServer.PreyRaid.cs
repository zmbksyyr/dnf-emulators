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
 // C16 charges a single matched ticket and records both entry limits together.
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
    await PublishFlightAsync(s,force:true);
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
  if (RaidAdmission.CountFor(s.Selected,9)<1 && !(GmPanelRates.FreeTickets && IsSpecialChannel(s,114))) return false;
  await _partyGate.WaitAsync();
  try {
   // Solo players have no party yet: create one (same Join as op12 special create).
   if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
   var party = RaidStartMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < 1 || party.Length > PreyRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "prey-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var admission=PrepareClassicRaid(party,9,now);
   if (admission==null) {
    await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"prey-start-no-common-mode");
    return true;
   }
   var run=new PreyRun((uint)s.Selected.Id,now) { Admission=admission };
   RaidTitleProgress.Begin(run, s, party);
   for (int i = 0; i < party.Length; i++) {
    party[i].Prey = run;
    party[i].PreyRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 9;
    party[i].SpecialRunPartyId = party[i].PartyId;
    party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
    party[i].SpecialPartyMode = 0;
   }
   _log.Write($"DIAG prey-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "prey-start-ack667");
   foreach (var p in party) {
    long left = RaidAdmission.CountFor(p.Selected,9);
    await SendAsync(p.Stream, p, 0, 585, PreyRun.CostPacket((ushort)p.Selected.Id, true, left), "prey-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "prey-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "prey-start-timer597");
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private bool PreyActive(GameSession s) {
  if (s.SpecialRunKind!=9 || s.Prey is not {} run || !CurrentPlayer(s) ||
      s.Phase!="Dungeon" || s.SettlementStarted || !run.Inside(s.DungeonId,(uint)s.Selected.Id))
   return false;
  return run.CanEnter(s.DungeonId, DateTimeOffset.UtcNow);
 }
 private bool CanMovePrey(GameSession s, byte x, byte y) {
  if (!PreyActive(s) || SpecialDungeons.Find(s.DungeonId) is not {} layout) return false;
  var here=layout.Rooms.FirstOrDefault(r=>r.Id==s.MapId);
  var next=layout.Rooms.FirstOrDefault(r=>r.X==x&&r.Y==y);
  if (here==null || next==null || Math.Abs(here.X-x)+Math.Abs(here.Y-y)!=1) return false;
  s.KilledByMap.TryGetValue(here.Id,out var kills);
  return Packets.BaseRoomMonsters(here.Id).All(m=>PreyRun.IsScenery(m.Item2) || kills?.Contains(m.Item1)==true);
 }
 private static bool PreyBossDefeated(GameSession s) {
  if (SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId ||
      !s.KilledByMap.TryGetValue(s.MapId,out var kills)) return false;
  // Totems, the Zodiac stars and the off-screen Bloom fixture are secondary actors.
  var bosses=Packets.BaseRoomMonsters(s.MapId).Where(m=>m.Item4==3).ToArray();
  return bosses.Length>0 && bosses.All(m=>kills.Contains(m.Item1));
 }
 private async Task MarkPreyClearAsync(GameSession s) {
  if (s.SpecialRunKind != 9 || s.Prey == null || !CurrentPlayer(s) || !PreyBossDefeated(s)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Prey;
  bool changed = run.MarkCleared(s.DungeonId, (uint)(s.Selected?.Id ?? 0), now);
  ReserveCompletedStage(s);
  _log.Write($"DIAG prey-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} changed={changed} cleared=[{string.Join(",", run.Cleared)}] p1credit={(run.ClearedP1ByChar.TryGetValue((uint)(s.Selected?.Id ?? 0), out int n) ? n : 0)}");
  if (!changed) return;
  if (s.DungeonId is >=4988 and <=4994 && run.Admission?.Members.Length==1 &&
      s.AcceptedQuests.Contains(8921u) && CharStore.QuestRemaining(s.Selected,8921)>0)
   await ActivityFeedbackAsync(s.Stream,s,run.DefenceHint);
  await PublishFlightAsync(s,force:true);
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "prey-clear-timer597");
 }
 // Only the separate 400000032..46 maps retain their old settlement.
 private async Task<CharRow> GrantPreyLootAsync(Stream stream, GameSession s) {
  var run = s.Prey;
  s.PreyRewards = Array.Empty<(uint, uint)>();
  if (run == null || PreyRun.PathFor(s.DungeonId)!=PreyRun.Route.Normal) return s.Selected;
  if (PreyRun.IsPhase1(s.DungeonId)) {
   uint stones = Random.Shared.Next(100) switch { < 15 => 9u, < 55 => 6u, _ => 5u };
   s.PreyRewards = new (uint, uint)[] { (10308807u, 50u), (10308559u, stones) };
   s.PreyRewards=_store.PreviewSongs(s.Selected,s.PreyRewards,DateTimeOffset.UtcNow);
   s.CardEquipment = 0;
   s.FreeCardClaimed = false;
   _log.Write($"DIAG prey-settle-p1-card id={s.Selected?.Id} dungeon={s.DungeonId} stones={stones} undying={s.PreyRewards.FirstOrDefault(r=>r.Item==CharStore.SongId).Count}");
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
  s.PreyRewards=_store.PreviewSongs(s.Selected,s.PreyRewards,DateTimeOffset.UtcNow);
  s.CardEquipment = 0;
  s.FreeCardClaimed = false;
  _log.Write($"DIAG prey-settle-p2-card id={s.Selected?.Id} dungeon={s.DungeonId} stones={p2Stones} undying={s.PreyRewards.FirstOrDefault(r=>r.Item==CharStore.SongId).Count}");
  await Task.CompletedTask;
  return s.Selected;
 }
}
