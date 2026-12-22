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
    await SendKhazanTimersAsync(s,s.Ozma,now);
    await PublishSanityAsync(s.Ozma,s);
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
   // Do not create a solo party until ticket and quota validation succeeds.
   // Existing recruiting rosters remain intact if admission fails.
   var party = s.PartyId==0 && s.Anton==null ? new[]{s} : RaidStartMembers(s);
   bool leader = party.Length > 0 && party[0] == s;
   bool waiting = party.All(p => p.Phase == "Town");
   if (!leader || !waiting || party.Length < 1 || party.Length > OzmaRun.MemberMax) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "ozma-start-members667"); return true; }
   var now = DateTimeOffset.UtcNow;
   var admission=PrepareRaid(party,false,now);
   if(admission==null){await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"ozma-start-ticket-or-quota");return true;}
   var run = new OzmaRun((uint)s.Selected.Id, now) {Admission=admission};
   run.RegisterGauges();
   if(s.PartyId==0) s.PartyId=_parties.Join(0,s.Account,(uint)s.Selected.Id).PartyId;
   RaidTitleProgress.Begin(run, s, party);
   for (int i = 0; i < party.Length; i++) {
    if (party[i].PartyId==0)
     party[i].PartyId=_parties.Join(0,party[i].Account,(uint)party[i].Selected.Id).PartyId;
    party[i].Ozma = run;
    party[i].OzmaRewards = Array.Empty<(uint, uint)>();
    party[i].SpecialRunKind = 8;
    party[i].SpecialRunPartyId = party[i].PartyId;
    party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
    party[i].SpecialPartyMode = 0;
   }
   _log.Write($"DIAG ozma-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
   await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "ozma-start-ack667");
   foreach (var p in party) {
    long left = RaidAdmission.CountTickets(p.Selected,false);
    await SendAsync(p.Stream, p, 0, 585, OzmaRun.CostPacket((ushort)p.Selected.Id, true, left), "ozma-start-cost599");
    await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "ozma-start-prepare595");
    await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "ozma-start-timer597");
    await PublishSanityAsync(run,p);
    await SendDungeonCountsAsync(p.Stream, p);
   }
   return true;
  } finally { _partyGate.Release(); }
 }
 private async Task MarkOzmaClearAsync(GameSession s) {
  if (s.SpecialRunKind != 8 || s.Ozma == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return;
  var now = DateTimeOffset.UtcNow;
  var run = s.Ozma;
  bool support=run.IsKhazanSupport(s.DungeonId);
  bool changed=support ? CurrentPlayer(s) && run.MarkKhazanSupport(s,now)
                       : run.MarkCleared(s.DungeonId,now);
  ReserveCompletedStage(s);
  if (!changed) return;
  if (support) await PublishKhazanSupportAsync(run,now);
  else await OzmaRecoveryClearAsync(s,run,now);
  _log.Write($"DIAG ozma-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} break={run.InBreak} chaos={run.ChaosLevel} cleared=[{string.Join(",", run.Cleared)}] unlocked=[{string.Join(",", run.Unlocked)}]");
  foreach (var member in SpecialMembers(s)) await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "ozma-clear-timer597");
 }
 // CN100 phase rewards. Keep manual card selection and send the actual primary prize.
 private async Task<CharRow> GrantOzmaLootAsync(Stream stream, GameSession s) {
  s.OzmaRewards = Array.Empty<(uint, uint)>();
  var run = s.Ozma;
  if (run == null || !OzmaRun.IsOzmaDungeon(s.DungeonId)) return s.Selected;
  bool first=run.FirstExit==s.DungeonId && !run.Failed;
  bool final=run.CompletedAt(s.DungeonId);
  if(!first && !final){
   s.FreeCardClaimed=true;
   s.CardEquipment=0;
   return s.Selected;
  }
  var cleared=SaveRaidFlip(s,final);
  if(cleared==null || !final || s.OzmaRewards.Length==0)return cleared;
  var now=DateTimeOffset.UtcNow;
  long clearSeconds = (long)(now - run.PhaseStartedAt).TotalSeconds;
  var primary = s.OzmaRewards[^1];
  await SendAsync(stream, s, 0, 587, OzmaRun.RewardPacket((ushort)s.Selected.Id, s.Selected.Name, (byte)s.Selected.Job, 1, 0, primary.Item, primary.Count), "ozma-reward-list601");
  await SendAsync(stream, s, 0, 588, run.ResultPacket(clearSeconds), "ozma-result602");
  _log.Write($"DIAG ozma-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} phase=2 items=[{string.Join(",", s.OzmaRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
  return cleared;
 }
}
