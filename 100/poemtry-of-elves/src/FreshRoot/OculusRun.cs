using System;using System.Linq;using System.Collections.Generic;using System.IO;using System.Text.Json;
namespace FreshRoot;
public static class OculusRules {
 public sealed record ModeRules(int Mode,uint Dungeon,int Time,int Day,int Week,int Reward,int[] Recruiting,int[] Waiting,uint[] StartMaps,uint Boss,uint[] Named,uint[] Imposters,uint[] Beasts,uint[] Soryun,int[] CoinBonuses,int[] PrayerBonuses,int[][] Plans,int[]? AttackBonuses=null,int[]? ExtraAttackBonuses=null);
 private static readonly Lazy<ModeRules[]> Data=new(()=>{using var f=PvfAssetCache.Open("FreshRoot.oculus-rules.json");return JsonSerializer.Deserialize<ModeRules[]>(f)!;});
 public static ModeRules For(ushort mode)=>Data.Value.FirstOrDefault(r=>r.Mode==mode)??Data.Value.Single(r=>r.Mode==0);
 public static byte[] CountsPacket(CharStore.DungeonCounts c,ushort mode){
  var b=new byte[22];foreach(int m in new[]{0,2,6}){b[m]=(byte)Math.Clamp(c.OculusDaily,0,127);b[7+m]=(byte)Math.Clamp(c.OculusWeekly,0,127);b[14+m]=(byte)Math.Clamp(c.OculusRewardWeekly,0,127);}
  b[21]=(byte)Math.Clamp(mode==3?1-c.OculusAbyssRewardDaily:For(mode).Reward-c.OculusRewardWeekly,0,127);return b;
 }
 // N1734 DUNGEON_SPECIAL_REWARD_INFO is the native weekly-reward UI source.
 // c07870 registers c07a60: U8 count, then (U32 dungeon, U8 remaining).
 // Keep unrelated dungeon entries because the native handler replaces the whole dictionary.
 public static byte[] RewardCountsPacket(CharStore.DungeonCounts c,IReadOnlyDictionary<uint,byte>? extraRows=null){
  var original=S100LogBytes.ExitOp1734;var rows=new Dictionary<uint,byte>();
  for(int i=0;i<original[0];i++)rows[BitConverter.ToUInt32(original,1+i*5)]=original[5+i*5];
  foreach(ushort mode in new ushort[]{0,2,6,3}){var rule=For(mode);rows[rule.Dungeon]=(byte)Math.Clamp(rule.Reward-(mode==3?c.OculusAbyssRewardDaily:c.OculusRewardWeekly),0,127);}
  byte bcReward=(byte)Math.Clamp(BlackCrowRun.WeeklyRewardCap-c.BlackCrowRewardWeekly,0,127);
  rows[BlackCrowRun.Weekly]=bcReward;rows[BlackCrowRun.Guide]=bcReward;rows[BlackCrowRun.Squad]=bcReward;rows[BlackCrowRun.Solo]=bcReward;
  rows[BlackCrowRun.DailyRuined]=(byte)Math.Clamp(BlackCrowRun.DailyEntryCap-c.BlackCrowDaily522,0,127);
  rows[BlackCrowRun.DailyLosChest]=(byte)Math.Clamp(BlackCrowRun.DailyEntryCap-c.BlackCrowDaily523,0,127);
  rows[BlackCrowRun.DailyFear]=(byte)Math.Clamp(BlackCrowRun.DailyEntryCap-c.BlackCrowDaily524,0,127);
  rows[BlackCrowRun.DailyDespair]=(byte)Math.Clamp(BlackCrowRun.DailyEntryCap-c.BlackCrowDaily525,0,127);
  if(extraRows!=null)foreach(var kv in extraRows)rows[kv.Key]=kv.Value;
  var b=new List<byte>{checked((byte)Math.Min(rows.Count,255))};foreach(var row in rows.Take(255)){Wire.PutU32(b,row.Key);b.Add(row.Value);}return b.ToArray();
 }

}
public sealed class OculusRun {
 public sealed class Cell {public uint Map,Code;public byte X,Y,Kind;public ushort Actor;public bool Cleared;}
 public DateTimeOffset? ExpiresAt;
 public readonly DateTimeOffset StartedAt;
 public readonly OculusRules.ModeRules Rules;
 public readonly Dictionary<uint,Cell> Cells=new();
 public readonly HashSet<(uint Map,uint Actor)> Killed=new();
 public readonly HashSet<uint> ClearedRooms=new();
 private readonly Dictionary<uint,(ushort,uint,byte,byte,byte,byte)[]> MonsterCache=new();
 public int CoinsUsed,Suppressed;public int CurrentFloor=1,LastPrayer=-1,LastState=-1;
 public bool Completed;
 private int SoryunChoice; public uint SoryunEncounterCode {get;private set;}
 public bool NamedDefeated(uint code)=>Cells.Values.Any(c=>c.Kind==1&&c.Code==code&&c.Cleared);
 public int NamedDefeatedCount=>Rules.Named.Count(NamedDefeated);
 // This is a projection of the client PVF rule, never an extra server damage multiplier.
 public int NativeBaseDamageBonusPercent=>(Rules.AttackBonuses??Array.Empty<int>()).Take(NamedDefeatedCount).Sum();
 public uint[] SoryunCandidates(){
  if(Rules.Soryun.Length<3)return Rules.Soryun.Take(1).ToArray();
  // PVF grim seeker order: Rosebery Ron (Asura), Luise (poison).
  var forms=new List<uint>();if(!NamedDefeated(Rules.Named[1]))forms.Add(Rules.Soryun[1]);
  if(!NamedDefeated(Rules.Named[0]))forms.Add(Rules.Soryun[2]);
  return forms.Count==0?new[]{Rules.Soryun[0]}:forms.ToArray();
 }
 public void PrepareRoom(uint map){
  if(SoryunEncounterCode!=0||!Cells.TryGetValue(map,out var cell)||cell.Kind!=4)return;
  var candidates=SoryunCandidates();if(candidates.Length==0)return;
  SoryunEncounterCode=candidates[SoryunChoice%candidates.Length];MonsterCache.Remove(map);
 }

 public int CoinLimit=>Rules.CoinBonuses.Where((_,i)=>i%2==1).Where((_,i)=>Cells.Values.Any(c=>c.Code==(uint)Rules.CoinBonuses[i*2]&&c.Cleared)).Aggregate(Rules.Mode==3?4:2,(a,b)=>a+b);
 public OculusRun(ushort mode,DateTimeOffset now,Random? random=null){
  StartedAt=now;Rules=OculusRules.For(mode);ExpiresAt=mode==3?now.AddSeconds(Rules.Time):null;random??=Random.Shared;
  var layout=SpecialDungeons.Find(Rules.Dungeon);foreach(var room in layout.Rooms)Cells[room.Id]=new Cell{Map=room.Id,X=room.X,Y=room.Y};
  if(Rules.Plans.Length==0)return;
  SoryunChoice=random.Next(2);var plan=Rules.Plans[random.Next(Rules.Plans.Length)];
  var pools=new Dictionary<int,Queue<uint>>();
  foreach(var pair in new[]{(1,Rules.Named),(2,Rules.Imposters),(3,Rules.Beasts),(4,Rules.Soryun)})pools[pair.Item1]=new Queue<uint>(pair.Item1==4?pair.Item2.Take(1):pair.Item2.OrderBy(_=>random.Next()));
  for(int at=0;at+5<plan.Length;at+=6){int floor=plan[at];
   var available=Cells.Values.Where(c=>Floor(c.Map)==floor&&c.Map!=Rules.StartMaps[floor-1]&&c.Kind==0&&c.Map!=layout.Boss&&(Rules.Mode==3||Packets.RoomMonsterCount(c.Map)>0)).OrderBy(_=>random.Next()).ToList();
   for(int role=0;role<5;role++)if(plan[at+role+1]!=0){
    if(available.Count==0)throw new InvalidDataException("Oculus spawn plan exceeds native rooms");
    var cell=available[0];available.RemoveAt(0);cell.Kind=(byte)(role==0?5:role);
    if(role>0){if(pools[role].Count==0)throw new InvalidDataException("Oculus spawn plan exceeds PVF monster pool");cell.Code=pools[role].Dequeue();cell.Actor=(ushort)(402+Packets.BaseRoomMonsters(cell.Map).Length);}
   }
  }
 }
 public int Floor(uint map){var cell=Cells[map];return cell.Y<3?(cell.X<5?1:2):cell.X<5?3:4;}
 public uint EntryMap=>Rules.StartMaps[Math.Min(CurrentFloor-1,Rules.StartMaps.Length-1)];
 public int Prayer(DateTimeOffset now)=>Math.Clamp((int)Math.Floor(Math.Max(0,(now-StartedAt).TotalSeconds)*100/Rules.Time)-Suppressed,0,100);
 public bool Expired(DateTimeOffset now)=>!Completed&&(ExpiresAt!=null?now>=ExpiresAt:Prayer(now)>=100);
 public uint RemainingSeconds(DateTimeOffset now)=>ExpiresAt==null?0u:(uint)Math.Max(0,Math.Ceiling((ExpiresAt.Value-now).TotalSeconds));
 public byte[] Packet(DateTimeOffset now){var p=new List<byte>();Wire.PutU32(p,Completed?3u:Expired(now)?4u:2u);Wire.PutU32(p,Completed?1u:0u);p.Add((byte)Prayer(now));p.Add((byte)CoinLimit);p.Add((byte)CoinsUsed);Wire.PutU32(p,0);return p.ToArray();}
 public bool SoryunCleared=>Cells.Values.Any(c=>c.Kind==4&&c.Cleared);
 public byte[] GridPacket(){var b=new byte[360];foreach(var cell in Cells.Values){int at=(cell.Y*10+cell.X)*6;/* Keep the native fog and Soryun staircase prerequisite. */b[at]=cell.Kind==5&&Floor(cell.Map)==3&&!SoryunCleared?(byte)0:cell.Kind;BitConverter.GetBytes(cell.Code).CopyTo(b,at+1);b[at+5]=cell.Cleared?(byte)1:(byte)0;}return b;}
 public (ushort,uint,byte,byte,byte,byte)[] Monsters(uint map){
  bool soryun=Cells.TryGetValue(map,out var target)&&target.Kind==4;
  if((!soryun||SoryunEncounterCode!=0)&&MonsterCache.TryGetValue(map,out var cached))return cached;
  var rows=Packets.BaseRoomMonsters(map);if(Cells.TryGetValue(map,out var cell)&&cell.Code>0)rows=rows.Append((cell.Actor,cell.Kind==4?(SoryunEncounterCode!=0?SoryunEncounterCode:SoryunCandidates()[SoryunChoice%SoryunCandidates().Length]):cell.Code,(byte)135,(byte)2,(byte)0,(byte)255)).ToArray();
  if(!soryun||SoryunEncounterCode!=0)MonsterCache[map]=rows;return rows;
 }
 public bool CanMove(uint source,uint target,bool sourceCleared,DateTimeOffset now){
  if(Completed||Expired(now)||!Cells.ContainsKey(source)||!Cells.ContainsKey(target))return false;
  int from=Floor(source),to=Floor(target);var a=Cells[source];var b=Cells[target];
  if(from==to)return sourceCleared&&Math.Abs(a.X-b.X)+Math.Abs(a.Y-b.Y)==1;
  return to==from+1&&target==Rules.StartMaps[to-1]&&a.Kind==5&&sourceCleared&&(from!=3||SoryunCleared);
 }
 public bool RecordDeath(uint map,uint actor,DateTimeOffset now){
  if(!Killed.Add((map,actor)))return false;
  // DIAG oculus-imposter5min: mode3 disguiser kill adds 5 minutes.
  if(Cells.TryGetValue(map,out var cell)&&cell.Actor==actor&&cell.Code>0){cell.Cleared=true;for(int i=0;i+1<Rules.PrayerBonuses.Length;i+=2)if((uint)Rules.PrayerBonuses[i]==cell.Code)Suppressed+=Rules.PrayerBonuses[i+1];if(Rules.Mode==3&&cell.Code is 109011025u or 109011026u&&ExpiresAt!=null)ExpiresAt=ExpiresAt.Value.AddSeconds(300);}
  if(map==SpecialDungeons.Find(Rules.Dungeon).Boss&&Packets.IsRoomBossActor(map,(ushort)actor))Completed=true;
  return true;
 }
}
