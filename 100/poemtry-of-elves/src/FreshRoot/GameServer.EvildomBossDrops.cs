using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Text.Json;using System.Threading.Tasks;
namespace FreshRoot;
public static class EvildomBossRewards {
 public sealed record Pool(int Rarity,int Weight,int[] Items);
 public sealed record Catalog(int Material,Pool[] Pools);
 private static readonly Lazy<Catalog> Data=new(()=>{using var f=PvfAssetCache.Open("FreshRoot.evildom-boss-runes.json");var c=JsonSerializer.Deserialize<Catalog>(f)!;if(c.Pools.Sum(p=>p.Weight)!=10000||c.Pools.Any(p=>p.Items.Length==0))throw new InvalidDataException("Invalid PVF rune reward pool");return c with { Pools=c.Pools.Select(p=>p with { Items=p.Items.Concat(
  Enumerable.Range(490986000,200).Where(id=> (id%20<15?id%20%3:3)==p.Rarity && RuneBoxCatalog.RuneMeta((uint)id)!=null)).Distinct().ToArray() }).ToArray() };});
 public static List<(long Item,long Count)> Draw(ushort mode,Random random){
  int count,bright=0;
  switch(mode){case 0:case 6:count=21;break;case 1:int roll=random.Next(4);count=roll<2?25+roll:21;if(roll>=2)bright=roll+2;break;case 2:count=12+random.Next(2);break;default:throw new InvalidDataException("Unsupported Evildom reward mode");}
  var result=new List<(long,long)>{(Data.Value.Material,1)};
  for(int i=0;i<count;i++){int roll=random.Next(10000);foreach(var pool in Data.Value.Pools){if(roll<pool.Weight){result.Add((pool.Items[random.Next(pool.Items.Length)],1));break;}roll-=pool.Weight;}}
  if(bright>0)result.Add((10310787,bright));return result;
 }
 public static int RuneRarity(uint itemId){foreach(var p in Data.Value.Pools)if(Array.IndexOf(p.Items,(int)itemId)>=0)return p.Rarity;return 1;}
 public static int[] ItemsForRarity(int rarity){foreach(var p in Data.Value.Pools)if(p.Rarity==rarity)return p.Items;return Array.Empty<int>();}
 public static int MaxRuneRarity => Data.Value.Pools.Max(p=>p.Rarity);
 public static uint DrawRune(int targetRarity,Random random){
  var pool=Data.Value.Pools.FirstOrDefault(p=>p.Rarity==targetRarity)??throw new InvalidDataException("Rune rarity pool unavailable");
  return (uint)pool.Items[random.Next(pool.Items.Length)];
 }
 public static uint DrawRandomRune(Random random){
  int roll=random.Next(10000);
  foreach(var pool in Data.Value.Pools){if(roll<pool.Weight)return (uint)pool.Items[random.Next(pool.Items.Length)];roll-=pool.Weight;}
  var fallback=Data.Value.Pools[0];return (uint)fallback.Items[random.Next(fallback.Items.Length)];
 }
}
public static partial class Packets {
 public static bool IsRoomBossActor(uint map,ushort actor)=>TryGetRoom(map,out var room)&&room.Item3.Any(m=>m.Item1==actor&&m.Item4==3);
}
public sealed partial class GameServer {
 private async Task<bool> SendEvildomBossDropsAsync(Stream stream,GameSession s,ushort actor){
  if(s.SpecialRunKind!=5||s.Evildom==null||DateTimeOffset.UtcNow>=s.Evildom.ExpiresAt||!s.Evildom.Roles.TryGetValue(s.DungeonId,out byte role)||role!=4||SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId||!Packets.IsRoomBossActor(s.MapId,actor))return false;
  var rewards=EvildomBossRewards.Draw(s.SpecialPartyMode,Random.Shared);var drops=new List<DungeonGroundDrop>();
  ushort scene=(ushort)(1000+s.GroundDrops.Count);
  foreach(var item in rewards){uint key=(uint)(70000+scene);var drop=new DungeonGroundDrop(key,scene++,item.Item,item.Count,s.MapId);s.GroundDrops[key]=drop;drops.Add(drop);}
  await SendAsync(stream,s,0,38,GroundDeathWithPot(s,actor,0,drops),"evildom-boss-ground38");
  _log.Write($"DIAG evildom-boss-ground char={s.Selected.Id} map={s.MapId} actor={actor} rows={drops.Count}");return true;
 }
}
