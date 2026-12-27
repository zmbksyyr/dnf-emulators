using System;using System.IO;using System.IO.Compression;using System.Linq;using System.Text.Json;using System.Collections.Generic;
namespace FreshRoot;
public static class SirocoQuestChain {
 public sealed record Room(uint Id,byte X,byte Y,bool Layer);
 public sealed record Layout(uint Quest,uint Dungeon,uint First,uint Boss,uint Target,Room[] Rooms,byte Maze=255);
 internal static readonly Lazy<HashSet<uint>> ExistingQuestIds=new(()=>{
  var asm=typeof(SirocoQuestChain).Assembly;
  var set=new HashSet<uint>();
  using(var input=PvfAssetCache.Open("FreshRoot.siroco-quest-layouts.json"))
   foreach(var l in JsonSerializer.Deserialize<Layout[]>(input)!)set.Add(l.Quest);
  using(var gzRaw=PvfAssetCache.Open("FreshRoot.epic-quest-layouts.json.gz")){
   if(gzRaw!=null){using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);foreach(var l in JsonSerializer.Deserialize<Layout[]>(gz)!)set.Add(l.Quest);}
  }
  using(var sub=PvfAssetCache.Open("FreshRoot.story-sub-layouts.json"))
   foreach(var l in JsonSerializer.Deserialize<Layout[]>(sub)!)set.Add(l.Quest);
  return set;
 });
 internal static readonly Lazy<HashSet<uint>> ExistingLayoutDungeons=new(()=>{
  var asm=typeof(SirocoQuestChain).Assembly;
  var set=new HashSet<uint>();
  using(var input=PvfAssetCache.Open("FreshRoot.siroco-quest-layouts.json"))
   foreach(var l in JsonSerializer.Deserialize<Layout[]>(input)!)set.Add(l.Dungeon);
  using(var gzRaw=PvfAssetCache.Open("FreshRoot.epic-quest-layouts.json.gz")){
   if(gzRaw!=null){using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);foreach(var l in JsonSerializer.Deserialize<Layout[]>(gz)!)set.Add(l.Dungeon);}
  }
  using(var sub=PvfAssetCache.Open("FreshRoot.story-sub-layouts.json"))
   foreach(var l in JsonSerializer.Deserialize<Layout[]>(sub)!)set.Add(l.Dungeon);
  return set;
 });
 public static readonly Lazy<Layout[]> Layouts=new(()=>{
  var asm=typeof(SirocoQuestChain).Assembly;
  using var input=PvfAssetCache.Open("FreshRoot.siroco-quest-layouts.json");
  var main=JsonSerializer.Deserialize<Layout[]>(input)!;
  var known=main.Select(l=>l.Quest).ToHashSet();
  using var gzRaw=PvfAssetCache.Open("FreshRoot.epic-quest-layouts.json.gz");
  if(gzRaw==null)return main;
  using var gz=new GZipStream(gzRaw,CompressionMode.Decompress);
  var extra=JsonSerializer.Deserialize<Layout[]>(gz)!;
  // Dungeon 61 maze 5 is keyed by child 3425; the active parent is 3347.
  var layouts=main.Concat(extra.Where(l=>!known.Contains(l.Quest))).ToList();
  if(!layouts.Any(l=>l.Quest==3347))
   layouts.Add(new Layout(3347,61,76330,76331,0,new[]{new Room(76330,0,0,false),new Room(76331,1,0,false)},5));
  // Hamelin maze 4 specifies boss 76329 over the ordinary map at (3,0).
  // Movement resolves the first matching coordinate, so remove the shadowing room.
  int hamelin=layouts.FindIndex(l=>l.Quest==3344 && l.Dungeon==51 && l.Target==76329);
  if(hamelin>=0){
   var layout=layouts[hamelin];
   layouts[hamelin]=layout with { Boss=76329, Rooms=layout.Rooms.Where(r=>r.Id!=76327).ToArray() };
  }
  using var sub=PvfAssetCache.Open("FreshRoot.story-sub-layouts.json");
  layouts.AddRange(JsonSerializer.Deserialize<Layout[]>(sub)!);
  // A handmade series route takes precedence over the generic PVF layout.
  var series=Packets.SeriesLayouts.ToArray();
  var seriesIds=series.Select(l=>l.Quest).ToHashSet();
  layouts.RemoveAll(l=>seriesIds.Contains(l.Quest));
  layouts.AddRange(series);
  foreach(var al in AutogenDungeons.StoryLayouts){
   if(layouts.Any(l=>l.Quest==al.Quest))continue;
   layouts.Add(new Layout(al.Quest,al.Dungeon,al.First,al.Boss,al.Target,al.Rooms.Select(r=>new Room(r.Id,r.X,r.Y,false)).ToArray(),al.Maze));
  }
  // D5100 has one four-room maze, shared by all second-awakening branches.
  foreach(uint id in ClassQuestRules.SecondFinal)
   if(!layouts.Any(l=>l.Quest==id))
    layouts.Add(new Layout(id,5100,95261,95264,95264,
     [new(95261,0,0,false),new(95262,1,0,false),new(95263,2,0,false),new(95264,3,0,false)],0));
  // D94 maze 0 has two successive drops at the same coordinate.
  int cartel=layouts.FindIndex(l=>l.Quest==3600 && l.Dungeon==94);
  if(cartel>=0 && !layouts[cartel].Rooms.Any(r=>r.Id==37055)){
   var route=layouts[cartel];
   layouts[cartel]=route with { Rooms=route.Rooms.Append(new Room(37055,0,4,true)).ToArray() };
  }
  // The four Tower of Despair episode mazes share an entry, but not a clear flag.
  for(byte maze=0;maze<4;maze++){
   uint quest=6062u+maze, room=100000151u+maze;
   if(!layouts.Any(l=>l.Quest==quest))
    layouts.Add(new Layout(quest,100000004,room,room,room,new[]{new Room(room,0,0,false)},maze));
  }
  return layouts.ToArray();
 });
 public static bool Handles(uint quest)=>ExileRange(quest)!=null||EpicQuests.IsNpcRange(quest)||quest is 12302 or 12312 or 12314||Layouts.Value.Any(l=>l.Quest==quest);
 public static Layout ForQuest(uint quest)=>Layouts.Value.SingleOrDefault(l=>l.Quest==quest);
 // Some clients send only the parent when a single map objective is pending.
 // Never synthesize a hunt, a collection or a choice between several routes.
 public static HashSet<uint> RouteIds(IEnumerable<uint> accepted){
  var ids=accepted.ToHashSet();
  foreach(var parent in ids.Where(EpicQuests.IsQuestClear).ToArray()){
   var subs=EpicQuests.RequiredSubs(parent);
   if(subs.Any(ids.Contains) || ForQuest(parent)!=null)continue;
   var candidates=subs.Where(id=>ForQuest(id)!=null).ToArray();
   if(candidates.Length==1 && EpicQuests.IsMapChild(candidates[0]))ids.Add(candidates[0]);
  }
  return ids;
 }
 public static Layout ForDungeon(uint dungeon,IEnumerable<uint> accepted,uint hint=0){
  var ids=RouteIds(accepted);
  var choices=Layouts.Value.Where(l=>l.Dungeon==dungeon && ids.Contains(l.Quest)).ToArray();
  if(hint!=0){
   var match=choices.FirstOrDefault(l=>l.Quest==hint);
   if(match!=null)return match;
   var child=choices.FirstOrDefault(l=>EpicQuests.ParentOf(l.Quest)==hint);
   if(child!=null)return child;
   var parent=choices.FirstOrDefault(l=>l.Quest==EpicQuests.ParentOf(hint));
   if(parent!=null && ids.Contains(hint))return parent;
  }
  return choices.FirstOrDefault();
 }
 public static void ApplyDungeonInfo(byte[] packet, Layout layout){
  if(layout==null)return;
  var mazes=Layouts.Value.Where(l=>l.Dungeon==layout.Dungeon).ToArray();
  packet[7]=layout.Maze!=255?layout.Maze:checked((byte)Array.FindIndex(mazes,l=>l.Quest==layout.Quest));
  var boss=layout.Rooms.First(r=>r.Id==layout.Boss);
  packet[8]=boss.X;packet[9]=boss.Y;
 }
 public static int[] ExileRange(uint q)=>q switch{12112=>new[]{9,0,0,0,1300,500},12121=>new[]{6,3,0,0,1000,500},12142=>new[]{80,0,0,0,1300,500},12151=>new[]{38,2,11,152,1000,200},12350=>new[]{39,1,192,194,520,155},12354 or 12383=>new[]{92,0,11,176,2000,230},12385=>new[]{80,0,1000,180,400,200},12388=>new[]{80,3,160,110,400,230},12392 or 12395 or 12399=>new[]{80,0,11,176,2000,230},12363=>new[]{39,0,725,155,1000,300},12364=>new[]{92,0,7,137,2000,400},12217=>new[]{77,0,0,0,2000,2000},8662=>new[]{39,0,698,66,280,180},_=>EpicQuests.Range(q)};
 public static bool RangeReached(GameSession s,uint quest){
  if(!s.Authed||s.Selected==null||s.Account!=s.Selected.AccountId||s.Phase!="Town"||!s.AcceptedQuests.Contains(quest)||!QuestCatalog.CharacterEligible(s.Selected,quest))return false;
  var r=ExileRange(quest);if(r!=null)return s.Town==r[0]&&s.Area==r[1]&&s.X>=r[2]&&s.X<=r[2]+r[4]&&s.Y>=r[3]&&s.Y<=r[3]+r[5];
  if(EpicQuests.IsNpcRange(quest))return true;
  return quest is 12302 or 12312 or 12314&&s.Town==40&&s.Area==3&&Math.Abs(s.X-515)<=2000&&Math.Abs(s.Y-102)<=2000;
 }
}
