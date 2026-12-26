using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public static class StormMaterials {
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
 public static List<(long Item,long Count)> Roll(uint dungeon,uint map,uint code,byte kind,Func<int,int> random){var rows=new List<(long,long)>();if(!Packets.IsStorm(dungeon))return rows;if(IsAioliteEnemy(map,code))rows.Add((10312876,1));// Hidden route only. One additional ore at Prion, like the replaced second elite.
 if(dungeon>=100000139 && map==100000218 && code==109010261 && kind==3)rows.Add((10312876,1));
 if(kind==3&&random(10000)<8000)rows.Add((10312874,1));return rows;}
}
public sealed partial class GameServer {
 private async Task<bool> SendStormMaterialsDeathAsync(Stream stream,GameSession s,ushort actor){
  if(!Packets.IsStorm(s.DungeonId)||!Packets.TryGetRoomMonster(s.MapId,actor,out uint code,out _,out _))return false;
  byte kind=Packets.BaseRoomMonsters(s.MapId).First(m=>m.Item1==actor).Item4;
  if(StormMaterials.IsAioliteEnemy(s.MapId,code) &&
     Packets.BaseRoomMonsters(s.MapId).First(m=>m.Item2==code).Item1!=actor)return false;
  var rewards=StormMaterials.Roll(s.DungeonId,s.MapId,code,kind,Random.Shared.Next);// Gold is a separate ground object. Keep card gold and material rolls independent.
  if(kind==3 || StormMaterials.IsAioliteEnemy(s.MapId,code))rewards.Add((0,Random.Shared.Next(900,1501)));
  else if(Random.Shared.Next(100)<20)rewards.Add((0,Random.Shared.Next(180,361)));
  if(rewards.Count==0)return false;
  ushort scene=(ushort)(1000+s.GroundDrops.Count);var drops=new List<DungeonGroundDrop>();foreach(var item in rewards){uint key=(uint)(50000+scene);var drop=new DungeonGroundDrop(key,scene++,item.Item,item.Count,s.MapId);s.GroundDrops[key]=drop;drops.Add(drop);}
  await SendAsync(stream,s,0,38,GroundDeathWithPot(s,actor,0,drops),"storm-material-ground38");_log.Write($"DIAG storm-material-ground char={s.Selected.Id} map={s.MapId} actor={actor} monster={code} rewards=[{string.Join(",",rewards)}]");return true;
 }
}
