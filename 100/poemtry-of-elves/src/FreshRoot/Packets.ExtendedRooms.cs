using System;using System.Collections.Generic;using System.IO.Compression;using System.Linq;using System.Text.Json;
namespace FreshRoot;
public static partial class Packets {
 // Use the native map placement in 29. A separate spawn (296) can be
 // boarded but failed to trigger MOVE_MAP at the North Gate.
 // The client keeps the parked walker and escort across normal room changes.
 // Suppress their original placements only on return. Never mark them killed.
 // Rebuilding a room also recreates broken barricades 10273/10274.
 // Only reuse rooms loaded in this run, never on fresh dungeon entry.
 public static bool RetainGateRoom(uint dungeon,uint quest)
    => dungeon==88 && quest is 3528 or 3529 or 3533;
 public static byte[] GateStoryRoom(uint map,uint seed,HashSet<uint>? killed,bool revisiting){
    if(!revisiting) return StartMap(map,seed,killed);
    var exclude=new HashSet<uint>(killed ?? new HashSet<uint>());
    foreach(var actor in BaseRoomMonsters(map))
        if(actor.Item2 is 61235 or 27011 || (map==92416 && actor.Item2==812 && actor.Item4==5)) exclude.Add(actor.Item1);
    return StartMap(map,seed,exclude);
 }
 private sealed record ExtendedRoom(uint Id,byte X,byte Y,long[][] Monsters,int[] Enemies,Dictionary<int,int>? Phases=null,Dictionary<int,uint>? Teams=null);
 private static readonly Lazy<Dictionary<uint,ExtendedRoom>> ExtendedQuestRooms=new(()=>{
  var asm=typeof(Packets).Assembly;
  var map=new Dictionary<uint,ExtendedRoom>();
  using(var gzRaw=PvfAssetCache.Open("FreshRoot.epic-quest-rooms.json.gz")){
   if(gzRaw!=null){using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);foreach(var r in JsonSerializer.Deserialize<ExtendedRoom[]>(gz)!)map[r.Id]=r;}
  }
  using var input=PvfAssetCache.Open("FreshRoot.extended-quest-rooms.json");
  foreach(var r in JsonSerializer.Deserialize<ExtendedRoom[]>(input)!)map[r.Id]=r;
  foreach(var r in SeriesMaps.Value.Rooms)map.TryAdd(r.Id,r);
  foreach(var r in StormData.Value.Rooms){
   var elite=r.Monsters.FirstOrDefault(m=>StormMaterials.IsAioliteEnemy(r.Id,(uint)m[1]));
   if(elite!=null && elite[3]==0)elite[3]=1;
   map[r.Id]=r;
  }
  // White Night Q3204: cinematic 213/215 references APC 0 in the base
  // room, 214 references APC 0 and 1 on the layer. Enemy actors end at 456.
  // Keep the friendly cast out of Enemies, including after a revisit.
  if(map.TryGetValue(53480,out var hall))
   map[53480]=hall with { Monsters=hall.Monsters.Append(new long[]{457,2001,30,5,0,255}).ToArray() };
  if(map.TryGetValue(53501,out var scene))
   map[53501]=scene with { Monsters=scene.Monsters.Append(new long[]{458,55423,30,5,0,255})
       .Append(new long[]{459,2010,30,5,0,255}).ToArray() };
  // Quest APCs use their own zero-based placement indexes. Only hostile
  // APCs join Enemies. Actor ids follow the last monster of each layout.
  void AddCast(uint id, int actor, params (int Code,int Level,bool Boss)[] cast) {
   if(!map.TryGetValue(id,out var room))return;
   var people=cast.Select((c,i)=>new long[]{actor+i,c.Code,c.Level,c.Boss?8:5,0,255}).ToArray();
   map[id]=room with {
    Monsters=room.Monsters.Concat(people).ToArray(),
    Enemies=room.Enemies.Concat(people.Where(p=>p[3]==8).Select(p=>(int)p[0])).ToArray()
   };
  }
  AddCast(53493,451,(2010,30,false),(55423,30,false));
  AddCast(53627,403,(60409,70,false));
  AddCast(70147,402,(6517,40,false));
  AddCast(76114,414,(10700,80,false),(2000,91,false),(10701,70,false),(27001,58,false));
  AddCast(70300,441,(806,60,true),(5009,60,false));
  AddCast(91519,455,(41102,60,true));
  // Storm Pass 3322: cinematic 539 waits for one of the two 20607 APCs
  // to remain. Placement 0 is hostile, 1 is friendly. 480 is a dummy boss.
  if(map.TryGetValue(92139,out var bwanga)) {
   map[92139]=bwanga with {
    Monsters=bwanga.Monsters.Append(new long[]{481,20607,46,5,0,255})
        .Append(new long[]{482,20607,46,5,0,255}).ToArray(),
    Enemies=new[]{475,476,477,481},
    Teams=new(){{475,100},{476,100},{477,100},{480,100},{481,100}}
   };
  }
  // 3528_92270.map has 13 enemies, character-team AT-5T and two soldiers.
  var lost=map[92270];
  map[92270]=lost with {Teams=lost.Enemies.ToDictionary(a=>a,_=>100u)};
  AddCast(92270,464,(10448,69,false),(10448,69,false));
  // Ghent North Gate 3529 and 3533 place the usable AT-5T on team 200.
  // Keep its native monster index 4 even when revisiting a cleared room.
  foreach(uint id in new uint[]{92271,92291}) {
   var gate=map[id];
   var walker=(int)gate.Monsters.Single(m=>m[1]==61235)[0];
   map[id]=gate with {
    Teams=gate.Enemies.ToDictionary(actor=>actor,actor=>actor==walker?200u:100u),
    Enemies=gate.Enemies.Where(actor=>actor!=walker).ToArray()
   };
  }
  // Maiwenn is an APC at index zero in these three North Gate quest entries.
  AddCast(92263,466,(27011,69,false));
  AddCast(92280,540,(27011,69,false));
  AddCast(92271,512,(27011,69,false));
  // Supply Cut 3548: scenes 2227-2229 reference the escort from 92416.
  AddCast(92416,472,(812,72,false));
  // Keep native monster indexes 0..4 for the cinematics. Scene 2229
  // destroys the off-screen dummy at index 4 without a combat death.
  if(map.TryGetValue(92425,out var supply) && supply.Monsters.Length==5
     && supply.Monsters[4][1]==63821)
   map[92425]=supply with { Enemies=supply.Enemies.Where(a=>a!=supply.Monsters[4][0]).ToArray() };
  // Hamelin 3344_76329.map explicitly assigns team 100 to the boss and seven rats.
  if(map.TryGetValue(76329,out var hamelin))
   map[76329]=hamelin with { Teams=hamelin.Enemies.ToDictionary(actor=>actor,_=>100u) };
  // 3352_76384.map: code 1 is an off-screen placeholder. ElevatorSummon
  // (object 1112) binds Cyclops via special placement 0, like map 16408.
  // Reuse actor 423 to keep the next room's actors starting at 424.
  if(map.TryGetValue(76384,out var lift))
   map[76384]=lift with {
    Monsters=new long[][] { new long[]{423,56716,50,0,1,0} },
    Enemies=new[]{423}
   };
  // Grozny, quest 3347: two allies and a cinematic dummy, no combat gate.
  map.TryAdd(76330,new ExtendedRoom(76330,0,0,Array.Empty<long[]>(),Array.Empty<int>()));
  map.TryAdd(76331,new ExtendedRoom(76331,1,0,new long[][]{
   new long[]{402,75067,48,0,0,255},new long[]{403,75072,48,0,0,255},
   new long[]{404,75099,48,3,0,255}},Array.Empty<int>(),Teams:new(){{404,100}}));
  using var sub=PvfAssetCache.Open("FreshRoot.story-sub-rooms.json");
  foreach(var r in JsonSerializer.Deserialize<ExtendedRoom[]>(sub)!)map.TryAdd(r.Id,r);
  // 37055_21424.map: preserve the native placement order for scene 16415.
  int[] guards={61243,61244,61243,61243,61244,61244,61243};
  map[37055]=new ExtendedRoom(37055,0,4,
   guards.Select((code,i)=>new long[]{5600+i,code,77,0,0,255}).ToArray(),
   Enumerable.Range(5600,guards.Length).ToArray());
  LoadStoryCast(map);
  // Episode tower: APC placement 0 is the boss. The sword at placement 1
  // in the last scene is needed by cinematic 13704, not a second clear gate.
  void TowerRoom(uint id,int boss,int companion=0){
   var actors=new List<long[]>{new long[]{402,boss,95,8,0,255}};
   if(companion!=0)actors.Add(new long[]{403,companion,95,5,0,255});
   map.Add(id,new ExtendedRoom(id,0,0,actors.ToArray(),new[]{402},Teams:new(){{402,100}}));
  }
  TowerRoom(100000151,25434);
  TowerRoom(100000152,5447);
  TowerRoom(100000153,10453);
  TowerRoom(100000154,481,482);
  // Watcher of the Rift. Dungeon number 100002576 is also an unrelated Blade map id.
  map[100003453]=new(100003453,0,0,Array.Empty<long[]>(),Array.Empty<int>());
  {
   int[] codes=[109013270,109013255,109013255,109013255,109013255,109013254,109013254,109013254,109013255,109013255,109013255,109013255,109013254,109013254,109013254,109013254,109013254,109013276];
   int[] triggers=[2,-1,-1,-1,-1,-1,-1,-1,-1,1,1,1,1,1,1,1,1,3];
   var actors=Enumerable.Range(402,codes.Length).ToArray();
   var mobs=codes.Select((code,i)=>new long[]{actors[i],code,100,i==codes.Length-1?3:0,0,255}).ToArray();
   map[100003512]=new(100003512,1,0,mobs,actors,
    Phases:actors.Where(id=>triggers[id-402]>0).ToDictionary(id=>id,id=>triggers[id-402]),
    Teams:actors.ToDictionary(id=>id,_=>100u));
  }
  return map;
 });
 private static void LoadExtendedQuestRooms(){foreach(var r in ExtendedQuestRooms.Value.Values)StartMapRooms[r.Id]=(r.X,r.Y,r.Monsters.Select(m=>((ushort)m[0],(uint)m[1],(byte)m[2],(byte)m[3],(byte)m[4],(byte)m[5])).ToArray());}
 public static uint WisdomRewardActor(uint map)=>ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Phases!=null?(uint)r.Phases.FirstOrDefault(p=>p.Value==8).Key:0u;
 public static ushort WisdomPhase(uint map,ushort actor)=>ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Phases!=null&&r.Phases.TryGetValue(actor,out int phase)?(ushort)phase:(ushort)0;
 public static uint NativeMonsterTeam(uint map,ushort actor)=>
     BladeAllyMap(map) ? (IsStoryExtra(map,actor)?0u:100u) :
     TutorialCatalog.Map(map) is {} tr?tr.Teams.GetValueOrDefault(actor):ExtendedQuestRooms.Value.TryGetValue(map,out var r)&&r.Teams!=null?r.Teams.GetValueOrDefault(actor):WisdomPhase(map,actor)!=0?100u:0u;
 public static bool IsWisdomBossMap(uint map)=>map is 100000222u or 100000491u or 100000492u or 100000493u;
 public static bool IsExtendedQuestMap(uint map)=>ExtendedQuestRooms.Value.ContainsKey(map);
 public static int ClearedEnemyCount(uint map,HashSet<uint> killed)=>
     BladeClearActors(map) is {} targets ? targets.Count(killed.Contains) :
     TutorialCatalog.Map(map) is {} tr?tr.Enemies.Count(a=>killed.Contains((uint)a)):ExtendedQuestRooms.Value.TryGetValue(map,out var room)?room.Enemies.Count(a=>killed.Contains((uint)a)):killed.Count;
 public static bool IsExtendedFriend(uint map,uint actor)=>
     BladeAllyMap(map) ? IsStoryExtra(map,actor) :
     TutorialCatalog.Map(map) is {} tr?!tr.Enemies.Contains((int)actor):ExtendedQuestRooms.Value.TryGetValue(map,out var room)&&room.Monsters.Any(m=>m[0]==actor)&&!room.Enemies.Contains((int)actor);
}
