using System;
using System.Linq;
using System.Collections.Generic;
namespace FreshRoot;
// Prey-Isis raid (普雷·伊希斯) run state: one object shared by every member
// (cf. EvildomRun / OzmaRun). All numbers from the prey-flow report
// (~/workspace/diag20261130/prey-flow-20261207.md):
//   12 members max, 3 small teams of 4; 2 phases; total limit 60 minutes
//   (1403.cn / dnf02.cn). P1 "围攻伊希斯": clear the 4 sanctuaries
//   (4995 破灭 / 4996 暴风 / 4997 星光 / 4998 堕落) to advance.
//   P2 "讨伐伊希斯": kill Isis in the sky nest (5003).
//   Entry cost is an item (10308560 x1 team / 10309342 x1 guide), NOT
//   fatigue (17173: 普雷和超时空团本无需 PL 消耗; the .dgn
//   [use fatigue only start dungeon] 10 conflicts — see PreyRun.FatigueNote).
//   Daily entry 1, weekly entry 2 (17173 / juxia / allimg).
//   Coin limit 4 per map (report §2.1: 每张地图复活币限制 4 个).
// P2 entry rule (dnf02.cn): 激战地 (5001) and 观测塔 (4999) can only be
// entered after some team has entered the sky nest (5003).
// Normal raid eligibility is based on the total across both phases.
public sealed class PreyRun {
 internal readonly RaidLink Link = new();
 internal PreyFlight? Flight;
 public const long EntryCostItem = 10308560L;
 public const long EntryCostItemGuide = 10309342L;
 public const int EntryCostCount = 1;
 public const int DailyEntryCap = 1;
 public const int WeeklyEntryCap = 2;
 public const int MinLevel = 95;
 public const int MemberMax = 12;
 public const int TotalSeconds = 3600;
 public const int CoinLimit = 4;
 public const int MinimumClears = 2;
 public static readonly uint[] Phase1Dungeons = { 4988u, 4989u, 4990u, 4991u, 4992u, 4993u, 4994u, 4995u, 4996u, 4997u, 4998u, 400000032u, 400000033u, 400000034u, 400000035u, 400000036u, 400000037u, 400000038u, 400000039u, 400000040u, 400000041u, 400000042u };
 public static readonly uint[] Sanctuaries = { 4995u, 4996u, 4997u, 4998u };
 public static readonly uint[] NormalSanctuaries = { 400000039u, 400000040u, 400000041u, 400000042u };
 public static readonly uint[] Courtyards = { 4991u, 4992u, 400000035u, 400000036u };
 public static readonly uint[] Phase2Dungeons = { 4999u, 5001u, 5002u, 5003u, 400000043u, 400000044u, 400000045u, 400000046u };
 public static readonly uint[] Phase2Gated = { 4999u, 5001u, 400000043u, 400000044u };
 public static bool IsPreyDungeon(uint id) => id is (>= 4988u and <= 4999u) or (>= 5001u and <= 5003u) or (>= 400000032u and <= 400000046u);
 public static bool IsPhase1(uint id) => Phase1Dungeons.Contains(id);
 public static bool IsPhase2(uint id) => Phase2Dungeons.Contains(id);
 public static bool IsSanctuary(uint id) => Sanctuaries.Contains(id) || NormalSanctuaries.Contains(id);
 public static bool IsSkyNest(uint id) => id is 5003u or 400000046u;
 public uint Id;
 public byte Phase;
 public bool GuideMode;
 public bool Finished;
 public bool Failed;
 public DateTimeOffset StartedAt;
 public DateTimeOffset ExpiresAt;
 public bool NestEntered;
 public readonly HashSet<uint> Cleared = new();
 public int CourtyardsCleared;
 public readonly Dictionary<uint,int> ClearsByChar = new();
 public readonly Dictionary<uint, int> ClearedP1ByChar = new();
 public readonly HashSet<uint> ClearedP2BossByChar = new();
 // Raid markers set by clients via cmd 663 RAID_SET_SYMBOL (key -> value).
 public readonly Dictionary<uint, byte> Symbols = new();
 public int CoinsUsed;
 public PreyRun(uint leaderCharId, DateTimeOffset now) {
  Id = 0xC90000u | (leaderCharId & 0xFFFFu);
  Phase = 1; StartedAt = now; ExpiresAt = now.AddSeconds(TotalSeconds);
 }
 public void Tick(DateTimeOffset now) {
  if (Finished || Failed) return;
  if (now >= ExpiresAt) Failed = true;
 }
 public uint Remaining(DateTimeOffset now) {
  if (Finished || Failed) return 0;
  return (uint)Math.Clamp(Math.Ceiling((ExpiresAt - now).TotalSeconds), 0, TotalSeconds);
 }
 public bool PhaseComplete => Phase == 1 && (Sanctuaries.All(s => Cleared.Contains(s)) || NormalSanctuaries.All(s => Cleared.Contains(s)));
 public bool RaidComplete => Phase == 2 && (Cleared.Contains(5003u) || Cleared.Contains(400000046u));
 public bool CanEnter(uint id, DateTimeOffset now) {
  Tick(now);
  if (Finished || Failed || !IsPreyDungeon(id) || Cleared.Contains(id)) return false;
  if (Phase == 1 && !IsPhase1(id)) return false;
  if (Phase == 2 && !IsPhase2(id)) return false;
  if (Phase == 2 && Phase2Gated.Contains(id) && !NestEntered) return false;
  return Remaining(now) > 0;
 }
 private readonly HashSet<(uint Dungeon,uint Character)> credits=new();
 internal void Credit(uint id,uint charId) {
  if(charId==0 || !credits.Add((id,charId)))return;
  ClearsByChar[charId]=ClearsByChar.GetValueOrDefault(charId)+1;
  if(IsPhase1(id))ClearedP1ByChar[charId]=ClearedP1ByChar.GetValueOrDefault(charId)+1;
  if(IsSkyNest(id))ClearedP2BossByChar.Add(charId);
 }
 public bool MarkCleared(uint id, uint charId, DateTimeOffset now) {
  Tick(now);
  if(Failed || Finished || (!Cleared.Contains(id) && !CanEnter(id,now)))return false;
  Credit(id,charId);
  if (IsSkyNest(id)) NestEntered = true;
  if (!Cleared.Add(id)) return false;
  CoinsUsed = 0;
  if (Courtyards.Contains(id)) CourtyardsCleared++;
  if (Phase == 1 && PhaseComplete) { Phase = 2; Flight?.NextPhase(now); return true; }
  Flight?.OnClear(id,now);
  if (IsSkyNest(id)) { Finished = true; return true; }
  return true;
 }
 internal void Reopen(uint id) {
  if(Cleared.Remove(id))credits.RemoveWhere(entry=>entry.Dungeon==id);
 }
 internal int UsedCoins(uint party)=>Flight?.Used(party)??CoinsUsed;
 internal void UseCoin(uint party){if(Flight==null)CoinsUsed++;else Flight.Revive(party);}
 public bool RewardEligible(uint charId) =>
  Finished && ClearsByChar.GetValueOrDefault(charId)>=MinimumClears;
 // RAID_SET_TIMER (S4 noti 597) body, S100 AntonPackets.Timer format
 // (same as OzmaRun.TimerPacket): U8 kind / U32 dungeon / U32 due / U32 remaining.
 public byte[] TimerPacket(DateTimeOffset now) {
  Tick(now);
  var p = new List<byte> { 0 };
  Wire.PutU32(p, 0);
  Wire.PutU32(p, (uint)Math.Max(0, ExpiresAt.ToUnixTimeSeconds()));
  Wire.PutU32(p, Remaining(now));
  return p.ToArray();
 }
 // RAID_ENTRY_COST_INFO (S4 noti 599) body, S100 AntonPackets.Cost format
 // (same as OzmaRun.CostPacket): U32 1 / U16 charId / U8 ready / U16 itemCount.
 public static byte[] CostPacket(ushort charId, bool ready, long itemCount) {
  var p = new List<byte>();
  Wire.PutU32(p, 1); Wire.PutU16(p, charId); p.Add(ready ? (byte)1 : (byte)0);
  Wire.PutU16(p, (ushort)Math.Clamp(itemCount, 0, 65535));
  return p.ToArray();
 }
}
