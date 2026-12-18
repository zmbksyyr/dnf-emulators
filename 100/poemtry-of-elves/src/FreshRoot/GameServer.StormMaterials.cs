using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public static class StormMaterials {
 public static bool IsAioliteEnemy(uint map,uint code)=>map==100000092&&code is 5000 or 50001||map==100000097&&code==56134;
 public static List<(long Item,long Count)> Roll(uint dungeon,uint map,uint code,byte kind,Func<int,int> random){var rows=new List<(long,long)>();if(dungeon!=100000003)return rows;if(IsAioliteEnemy(map,code))rows.Add((10312876,1));if(kind==3&&random(10000)<8000)rows.Add((10312874,1));return rows;}
}
public sealed partial class GameServer {
 private async Task<bool> SendStormMaterialsDeathAsync(Stream stream,GameSession s,ushort actor){
  if(s.DungeonId!=100000003||!Packets.TryGetRoomMonster(s.MapId,actor,out uint code,out _,out byte kind))return false;
  var rewards=StormMaterials.Roll(s.DungeonId,s.MapId,code,kind,Random.Shared.Next);if(rewards.Count==0)return false;
  ushort scene=(ushort)(1000+s.GroundDrops.Count);var drops=new List<DungeonGroundDrop>();foreach(var item in rewards){uint key=(uint)(50000+scene);var drop=new DungeonGroundDrop(key,scene++,item.Item,item.Count,s.MapId);s.GroundDrops[key]=drop;drops.Add(drop);}
  await SendAsync(stream,s,0,38,Packets.GroundDeath(actor,0,drops),"storm-material-ground38");_log.Write($"DIAG storm-material-ground char={s.Selected.Id} map={s.MapId} actor={actor} monster={code} rewards=[{string.Join(",",rewards)}]");return true;
 }
}
