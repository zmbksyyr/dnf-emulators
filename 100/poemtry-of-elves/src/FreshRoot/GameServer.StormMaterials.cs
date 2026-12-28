using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public static class StormMaterials {
 // Translate invitations only after the original material roll. Preserve quantity,
 // the separate challenge-book item, and every non-Storm dungeon.
 internal static long Material(uint dungeon,long item)=>item==3330 && Packets.IsStorm(dungeon) ? 10312874 : item;
 // One representative elite in the second room of each segment.
 public static bool IsAioliteEnemy(uint map,uint code)=>map switch {
  100000092 => code is 5000 or 50001,
  100000097 => code==56134,
  100000102 => code==56139,
  100000107 => code==69035,
  100000112 => code==109010180,
  100000117 => code==56804,
  100000122 => code==253,
  100000127 => code==50072,
  100000132 => code==56113,
  100000137 => code==109010271,
  100000142 => code==109010270,
  100000147 => code==61347,
  _ => false
 };
 // 掉落数量/概率来自 GM 掉落管理（DropControl，key=storm）；drops 为 null 时使用内置默认值。
 public static List<(long Item,long Count)> Roll(uint dungeon,uint map,uint code,byte kind,Func<int,int> random,DropControl.Snapshot? drops=null){
  var rows=new List<(long,long)>();if(!Packets.IsStorm(dungeon))return rows;
  int eliteOre=drops?.Value("storm","eliteOreCount")??DropControl.DefaultValue("storm","eliteOreCount");
  if(IsAioliteEnemy(map,code)&&eliteOre>0)rows.Add((10312876,eliteOre));
  // Hidden route only. One additional ore at Prion, like the replaced second elite.
  int hiddenOre=drops?.Value("storm","hiddenBossOreCount")??DropControl.DefaultValue("storm","hiddenBossOreCount");
  if(dungeon>=100000139 && map==100000218 && code==109010261 && kind==3 && hiddenOre>0)rows.Add((10312876,hiddenOre));
  int stoneChance=drops?.Value("storm","stoneChance")??DropControl.DefaultValue("storm","stoneChance");
  int stoneCount=drops?.Value("storm","stoneCount")??DropControl.DefaultValue("storm","stoneCount");
  if(kind==3 && stoneCount>0 && random(100)<stoneChance)rows.Add((10312874,stoneCount));
  return rows;
 }
 // Boss / 堇青石精英怪击杀金币：0 表示不掉落。
 public static int RollKillBossGold(DropControl.Snapshot? drops=null){
  int min=drops?.Value("storm","killBossGoldMin")??DropControl.DefaultValue("storm","killBossGoldMin");
  int max=drops?.Value("storm","killBossGoldMax")??DropControl.DefaultValue("storm","killBossGoldMax");
  return max<=0?0:Random.Shared.Next(min,max+1);
 }
 // 普通怪击杀金币：按概率触发，0 表示不掉落。
 public static int RollKillNormalGold(DropControl.Snapshot? drops=null){
  int chance=drops?.Value("storm","killNormalGoldChance")??DropControl.DefaultValue("storm","killNormalGoldChance");
  int min=drops?.Value("storm","killNormalGoldMin")??DropControl.DefaultValue("storm","killNormalGoldMin");
  int max=drops?.Value("storm","killNormalGoldMax")??DropControl.DefaultValue("storm","killNormalGoldMax");
  if(chance<=0||max<=0||Random.Shared.Next(100)>=chance)return 0;
  return Random.Shared.Next(min,max+1);
 }
 // 通关结算金币 = 角色等级 × 每级系数。
 public static uint RollClearGold(DropControl.Snapshot? drops,int level){
  int minRate=drops?.Value("storm","clearRateMin")??DropControl.DefaultValue("storm","clearRateMin");
  int maxRate=drops?.Value("storm","clearRateMax")??DropControl.DefaultValue("storm","clearRateMax");
  long lv=Math.Max(1,level),lo=lv*minRate,hi=lv*maxRate;
  return hi<=0?0u:(uint)Random.Shared.NextInt64(lo,hi+1);
 }
}
public sealed partial class GameServer {
 private async Task<bool> SendStormMaterialsDeathAsync(Stream stream,GameSession s,ushort actor){
  if(!Packets.IsStorm(s.DungeonId)||!Packets.TryGetRoomMonster(s.MapId,actor,out uint code,out _,out _))return false;
  var mob=Packets.BaseRoomMonsters(s.MapId).First(m=>m.Item1==actor);
  byte kind=mob.Item4;
  if(StormMaterials.IsAioliteEnemy(s.MapId,code) &&
     Packets.BaseRoomMonsters(s.MapId).First(m=>m.Item2==code).Item1!=actor)return false;
  var dropSettings=Drops.Read();
  var rewards=StormMaterials.Roll(s.DungeonId,s.MapId,code,kind,Random.Shared.Next,dropSettings);// Gold is a separate ground object. Keep card gold and material rolls independent.
  int killGold=(kind==3 || StormMaterials.IsAioliteEnemy(s.MapId,code))?StormMaterials.RollKillBossGold(dropSettings):StormMaterials.RollKillNormalGold(dropSettings);
  if(killGold>0)rewards.Add((0,killGold));
  if(rewards.Count==0)return false;
  // The dedicated boss packet ends the normal drop path. Include the same
  // PVF material roll here once, without rerolling gold or equipment.
  if(kind==3)
   foreach(var (item,count) in DungeonRewards.StoryMaterials(mob.Item3,code,s.DungeonDifficulty,Random.Shared))
    rewards.Add((StormMaterials.Material(s.DungeonId,item),count));
  ushort scene=(ushort)(1000+s.GroundDrops.Count);var ground=new List<DungeonGroundDrop>();foreach(var item in rewards){uint key=(uint)(50000+scene);var drop=new DungeonGroundDrop(key,scene++,item.Item,item.Count,s.MapId);s.GroundDrops[key]=drop;ground.Add(drop);}
  await SendAsync(stream,s,0,38,GroundDeathWithPot(s,actor,0,ground),"storm-material-ground38");_log.Write($"DIAG storm-material-ground char={s.Selected.Id} map={s.MapId} actor={actor} monster={code} rewards=[{string.Join(",",rewards)}]");return true;

 }
}