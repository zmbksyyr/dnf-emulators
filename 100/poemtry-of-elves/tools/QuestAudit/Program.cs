
using FreshRoot;
using System.Reflection;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using static System.BitConverter;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var path=Path.GetFullPath("src/FreshRoot");
var channel=Path.GetFullPath("channel_info.etc");
string root=Directory.CreateTempSubdirectory("QuestAudit-").FullName;
if(args.Length!=0)Environment.SetEnvironmentVariable("PVF_PATH",Path.GetFullPath(args[0]));
Directory.SetCurrentDirectory(root);
if(args.Length!=0)PvfResources.Initialize(null,null,root);
int checks=0;
var errors=new List<string>();
void Check(bool ok,string text){checks++;if(!ok){Console.WriteLine("FAIL "+text);errors.Add(text);}}
var series=JsonSerializer.Deserialize<Dictionary<uint,JsonElement>>(File.ReadAllText(path+"/quest-series.json"));
var profile=JsonDocument.Parse(File.ReadAllText(path+"/awakening-profiles.json")).RootElement;
var all=JsonDocument.Parse(File.ReadAllText(path+"/quest-catalog.json")).RootElement.EnumerateArray().ToDictionary(t=>t.GetProperty("Id").GetUInt32());
string Init(byte grow,int lv,uint[] done,uint[] active=null,object[] inv=null,int gold=0) =>
 JsonSerializer.Serialize(new {level=lv,job=0,grow_type=grow,completed_quests=done,accepted_quests=active??[],inventory=inv??[],gold,exp=CharStore.TotalExpForLevel(lv),tutorial_finished=true,fatigue_day=CharStore.FatigueDay(DateTimeOffset.UtcNow),fatigue=156});
CharRow Build(uint id,int lv=100,byte grow=1,uint[] done=null,uint[] active=null,int job=0,int gold=0,object[] inv=null)=>
 new((int)id,"audit"+id,0,"T"+id,lv,job,Init(grow,lv,done??[],active,inv,gold));
uint[] Prev(uint id)=>all[id].GetProperty("Previous").Deserialize<uint[]>();
var days=series.Where(r=>r.Value.GetProperty("Daily").GetBoolean()).Select(k=>k.Key).ToArray();
Check(days.Length==24,"24 live daily quests");
foreach(var (id,r) in series){
 var tag=r.GetProperty("Mode").GetString();
 var src=all[id];uint parent=EpicQuests.ParentOf(id);
 var who=src.GetProperty("Targets").Deserialize<int[][]>().FirstOrDefault()??[-1,-1,-1];
 int job=who[0]>=0?who[0]:src.GetProperty("Job").GetString() switch{"`[at swordman]`"=>11,"`[mage]`"=>3,"`[gunner]`"=>2,"`[at gunner]`"=>5,"`[gun blader]`"=>15,_=>0};
 byte grow=(byte)((Math.Max(0,who[2])<<4)+(who[1]>=0?who[1]:src.GetProperty("Grow").GetInt32()>=0?src.GetProperty("Grow").GetInt32():1));
 var can=Build(1,id==6067?95:Math.Max(1,src.GetProperty("Min").GetInt32()),grow,id==6067?[6066]:Prev(id),parent>0?[parent]:[],job);
 if(id is >=12443 and <=12446){
  var blade=JsonNode.Parse(can.StateJson).AsObject();blade["blade_song"]=new JsonObject{["is_blade_song_char"]=true,["is_blade"]=true};can=can with{StateJson=blade.ToJsonString()};
 }
 if(id is >=3100 and <=3144 or >=2905 and <=2907 or >=6141 and <=6144 or 6157){
  Check(!QuestCatalog.CanRequestStory(can,id),"unread book "+id);
  var book=JsonNode.Parse(can.StateJson).AsObject();book["story_books"]=new JsonArray(id);can=can with{StateJson=book.ToJsonString()};
 }
 if(id is 8672 or 8935)Check(QuestCatalog.EffectiveCompleted(can).Contains(id),"auto-unlocked channel "+id);
 else Check(QuestCatalog.CanRequestStory(can,id),"request "+id);
 if(parent!=0)Check(!QuestCatalog.CanRequestStory(can with{ StateJson=Init(grow,can.Level,Prev(id)) },id),"orphan "+id);
 Check(QuestCatalog.Exists(id)&&!QuestCatalog.IsRetired(id),"series id "+id);
 Check(NpcQuests.Handles(id)||CharStore.WisdomQuest(id)||QuestCollectionDrops.Handles(id)||EpicQuests.IsHunt(id)||EpicQuests.IsQuestClear(id)||EpicQuests.IsMapChild(id),"objective "+id);
 if(tag=="map")Check(SirocoQuestChain.ForQuest(id) is {} route&&route.Rooms.All(m=>Packets.IsMapDataReady(m.Id)),"map "+id);
 if(tag=="clear" && id is >=9000 and <=9144){
  var d=r.GetProperty("Args")[0].GetUInt32();
  Check(Packets.IsDungeonSupported(d),"destination "+id+" "+d);
  int lv=all[id].GetProperty("Min").GetInt32();
  var expected=(CharStore.TotalExpForLevel(lv+1)-CharStore.TotalExpForLevel(lv))*(id==9000?5UL:4UL)/100;
  Check(QuestRewards.Resolve(Build(1,lv),id,0).Item1==expected,"percent "+id);
 }
 if(EpicQuests.IsHunt(id)){
  var e=EpicQuests.GetHunt(id);
  Check(e.Targets.Length is >0 and <=3&&e.Targets.All(t=>t.Count is >0 and <=511),"target widths "+id);
 }
 if(QuestCollectionDrops.Handles(id)){
  var q=QuestCollectionDrops.Get(id);var req=QuestCollectionDrops.Required(q);
  Check(q.Rules.All(x=>x.Length>=8&&req.ContainsKey(x[4])),"valid collection "+id);
 }
}
var allClass=new HashSet<uint>();
foreach(var p in profile.EnumerateArray()){
 int stage=p.GetProperty("Stage").GetInt32(),job=p.GetProperty("Job").GetInt32(),branch=p.GetProperty("Branch").GetInt32();
 if(stage>2)continue;
 foreach(uint id in p.GetProperty("Quests").Deserialize<uint[]>()){
  allClass.Add(id);
  var row=Build(1,100,(byte)(branch+16*(stage-1)),Prev(id),job:job);
  Check(QuestCatalog.CharacterEligible(row,id),"career "+id+" job="+job+" branch="+branch);
  Check(QuestCatalog.CanRequestStory(row,id),"career request "+id);
  Check(NpcQuests.Handles(id)||QuestCollectionDrops.Handles(id)||EpicQuests.IsHunt(id)||CharStore.WisdomQuest(id),"career proof "+id);
  if(SirocoQuestChain.ForQuest(id) is {} route)
   Check(route.Rooms.All(m=>Packets.IsMapDataReady(m.Id)),"awakening route "+id);
 }
}
Console.WriteLine($"COVER series={series.Count} careers={allClass.Count} daily={days.Length} failures={errors.Count}");
Check(CharStore.FatigueDay(DateTimeOffset.Parse("2026-12-24T05:59:59+08:00"))=="20261223"&&
 CharStore.FatigueDay(DateTimeOffset.Parse("2026-12-24T06:00:00+08:00"))=="20261224","China daily boundary");
foreach(uint id in new uint[]{12462,12463,12498,12499})
 Check(SirocoQuestChain.ForQuest(id)?.Boss==53546,"first awakening story "+id);
foreach(uint id in new uint[]{8884,8885,8886,8891,8892,8893,8895,8896,9758,9759,20743})
 Check(QuestCatalog.Exists(id)&&!QuestCatalog.IsRetired(id),"active special "+id);
var hq=QuestRewards.Resolve(Build(90),8896,0);
Check(hq.Gold==100 && hq.Items.Count(i=>i.Item==490025849 && i.Count==15)==1,"growth HQ gold and cards once");
var exile=QuestCatalog.EffectiveCompleted(Build(91,active:[12350]));
Check(!exile.Contains(12422u) && !exile.Contains(12312u),"keep exile story NPCs visible");
var legacy=Build(92,active:[5154]);
var state5154=JsonNode.Parse(legacy.StateJson).AsObject();
state5154["quest_hunt_ready"]=new JsonObject{["5154"]=true};
Check(EpicQuests.HuntRemaining(legacy,5154)==1 && EpicQuests.HuntRemaining(legacy with {StateJson=state5154.ToJsonString()},5154)==0,"legacy 5154 proof");
var rows=new List<CharRow> {
 Build(1,95,1,[6066]),Build(2,95,1,[6422]),Build(3,100,33,[6413]), Build(4,100,33,[12313]), Build(5,100,33,[12301,6413]),
 Build(6,100,1,[8682,8643]),Build(7,100,1,[3778,12830]),Build(8,50,1,[3427]),Build(9,75,17),Build(10,100,33),Build(11,60,1,[5653]),
 Build(12,100,1,[8774]),Build(13,60,1,[],[674],gold:145571),Build(14,100,33,[],[]),
 Build(15,100,1,[3778],[10019]),Build(16,100,1,[2941],[2942]),Build(17,100,1,[13613],[13602]),
 Build(18,100,1,[3356],[3368]),Build(19,90,1,[],[2635]),Build(20,90,1,[],[675]),
 Build(21,75,1,[5760],[4099]),Build(22,100,1,[5653],[5654]),Build(23,100,33,[6412],[6413]),
 Build(24,100,1,[],[13031]),Build(25,100,1,[],[674]),Build(26,100,1,[3427],[974],inv:Enumerable.Range(9,455).Select(a=>(object)new[]{a,2000000+a,1}).Concat(new object[]{new[]{465,3034,1000},new[]{466,3035,1000},new[]{467,3155,100},new[]{468,3150,100}}).ToArray())
};
var reset=JsonNode.Parse(Init(1,100,days.Append(6067u).ToArray()))!.AsObject();
reset["fatigue_day"]="2020-02-02";
reset["epic_hunt_counts"]=JsonSerializer.SerializeToNode(days.Append(674u).ToDictionary(x=>x,x=>new[]{1}));
rows.Add(Build(27) with{StateJson=reset.ToJsonString()});
Directory.CreateDirectory("state");
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=rows,NextCharId=28}));
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);var db=new CharStore(cfg,log,root);
var server=new GameServer(cfg,db,log,table:ChannelTable.Load(channel,log));
var ev=server.Activities.Read();
server.Activities.Update(ev.Revision,true,ev.Events.Where(e=>e.Id is 4171 or 2552 or 4182).Select(e=>e with {Enabled=true}).ToArray());
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(server);
var dispatch=typeof(GameServer).GetMethod("DispatchAsync",flags);
GameSession s=null;
void Sync(CharRow r){s.Selected=r;s.Roster=[r];s.AcceptedQuests=CharStore.GetAcceptedQuests(r);}
void Select(int i){s=new(){Account="audit"+i,Stream=new MemoryStream(),Phase="Town",Town=38,Area=0,Authed=true,GamePort=20012};Sync(db.FindCharacter(i));online[i]=s;}
bool Done(uint q)=>CharStore.GetCompletedQuests(s.Selected).Contains(q);
long Count(long id)=>QuestCollectionDrops.Held(s.Selected,id);
void Give(long item,int n){var r=db.AddInventoryItem(s.Account,s.Selected.Id,item,n);if(r.Row==null)throw new Exception("fixture give "+item);Sync(r.Row);}
async Task Op(ushort op,ushort id,byte[] raw=null){
 ((MemoryStream)s.Stream).SetLength(0);
 await (Task)dispatch.Invoke(server,[s.Stream,s,"sim",op,raw??(byte[])[..GetBytes(op),..GetBytes(id),0,0]]);
}
async Task Accept(ushort id){await Op(31,id);Check(s.AcceptedQuests.Contains(id),"accept "+id);}
async Task Finish(ushort id){await Op(34,id);Check(Done(id)&&!s.AcceptedQuests.Contains(id),"finish "+id);}
async Task Reject(ushort id){await Op(34,id);Check(!Done(id),"premature "+id);}
void Hunt(uint d,uint code,int difficulty,bool changed=true,int kind=0){
 var r=db.RecordEpicHuntKill(s.Selected,d,code,difficulty:difficulty,kind:kind);Check(r.Changed==changed,"kill "+code+" "+difficulty);if(r.Row!=null)Sync(r.Row);}
Select(1);await Accept(6067);await Reject(6067);await Op(33,6067);await Finish(6067);
Select(2);await Op(31,6067);Check(!s.AcceptedQuests.Contains(6067u),"wrong previous");await Reject(6067);await Reject(29999);await Op(34,0,[34]);await Op(31,0,[31]);
foreach(int n in new[]{3,4}){Select(n);Check(QuestCatalog.CanRequestStory(s.Selected,6420),"alternative "+n);}
Select(5);Check(!QuestCatalog.CanRequestStory(s.Selected,12313),"exclusive scroll");
Select(6);Check(!QuestCatalog.CanRequestStory(s.Selected,8683),"collision 8683");
Select(7);Check(!QuestCatalog.CanRequestStory(s.Selected,13200),"collision 13200");
Select(8);await Accept(974);await Reject(974);
Give(3034,1000);Give(3035,1000);Give(3155,100);Give(3150,100);await Finish(974);
Check(Count(3034)==0&&Count(3150)==0&&Count(1111)==20,"materials and reward");
await Op(34,974);Check(Count(1111)==20,"no duplicate reward");
await Accept(975);await Reject(975);Hunt(53,62110,1,false);Hunt(52,62110,2,false);Hunt(53,62110,2);await Finish(975);
await Accept(976);Give(10089420,1);await Finish(976);
await Accept(977);await Reject(977);Give(3052,10);await Finish(977);Check(CharStore.GetGrowType(s.Selected)==17&&Count(3052)==0,"first awakening");
Select(9);await Accept(4926);await Op(33,4926);await Finish(4926);
foreach(ushort id in new ushort[]{5143,5144,5145,5146,4929}){
 await Accept(id);await Reject(id);
 if(id==5143)Give(3051,10);else if(id==5145)Give(3052,40);else Sync(db.SetWisdomReady(s.Selected,id,true));
 await Finish(id);
}
Check(CharStore.GetGrowType(s.Selected)==33&&Count(3052)==0,"second awakening");
Select(10);await Accept(8884);await Op(33,8884);await Finish(8884);
Select(11);await Accept(5654);await Accept(5654);Check(Count(4365)==1,"chalice once");await Op(32,5654);await Accept(5654);Check(Count(4365)==1,"chalice after reaccept");Give(4366,4);await Finish(5654);Check(Count(4365)==0,"consume chalice");
Select(12);await Accept(8775);await Reject(8775);await Op(33,8775);await Finish(8775);
Select(13);Hunt(163,63021,1,false);Hunt(163,63021,2);Hunt(163,59018,2);await Reject(674);Hunt(163,59046,2);await Finish(674);
await Accept(649);Give(3033,1000);Give(3036,1000);await Reject(649);Check(Count(3033)==1000&&Count(0)==149999,"aborted debit");
Sync(db.GrantDungeonLoot(s.Selected,"seed",[],1));await Finish(649);Check(Count(3033)==0&&Count(0)==0&&(CharStore.GetEquipSlotStat(s.Selected)&1)!=0,"slot unlocked");
Select(14);foreach(ushort id in new ushort[]{8891,8892,8893}){await Accept(id);await Op(33,id);await Finish(id);}
Check(Count(0)==200&&Count(490025141)==1,"dimension reward");
Select(15);var drop=db.GrantQuestCollections(s.Selected,9599,0,69318,draw:()=>0);Sync(drop.Row);Check(Count(10157840)==3,"anton daily");await Finish(10019);await Op(34,10019);Check(Count(10157918)==10,"daily single receipt");
Select(16);
Hunt(5097,53764,0,false);
foreach(uint d in new uint[]{5097,5097,5097,5098}){
 await Reject(2942);
 var progress=db.RecordEpicHuntKill(s.Selected,d,d,fact:"clear");Check(progress.Changed,"ekon "+d);Sync(progress.Row);
}
await Finish(2942);
Select(17);
Check(Packets.DungeonRooms(4000).Contains(11224u)&&Packets.DungeonRooms(4000).Contains(11232u)&&
 Packets.BaseRoomMonsters(11224).Any(m=>m.Item2==59807)&&Packets.BaseRoomMonsters(11232).Any(m=>m.Item2==69619),"forgotten land manor");
Hunt(4000,37080,0,false);
var rescued=db.RecordEpicHuntKill(s.Selected,4000,37080,13602);Check(rescued.Changed,"mermaid object");Sync(rescued.Row);await Finish(13602);
Select(18);Sync(db.SetWisdomReady(s.Selected,3368,true));await Finish(3368);Check(CharStore.GetGrowType(s.Selected)==17,"story awakening");
Select(19);Hunt(311,63767,2);Hunt(314,63796,2);await Finish(2635);
Select(20);Hunt(82,61710,2);Hunt(82,56503,2);Hunt(82,56502,2);await Finish(675);
Select(21);drop=db.GrantQuestCollections(s.Selected,120,0,56048,draw:()=>0);Sync(drop.Row);Check(Count(4730)>0,"shonan drops");
Select(23);await Reject(6413);await Op(33,12313);await Reject(6413);
Sync(db.MeetEnlightenmentNpc(s.Selected));await Finish(6413);
Check(Count(10313702)==1&& !Done(12313)&&QuestCatalog.CanRequestStory(s.Selected,6420),"legacy scroll");
Select(24);Hunt(40,999,0,true,3);Check(EpicQuests.GetHuntCounts(s.Selected,13031).SequenceEqual(new[]{1,1}),"daily kill and boss");
Select(25);Hunt(163,63021,2);await Op(32,674);await Accept(674);Check(EpicQuests.GetHuntCounts(s.Selected,674).Sum()==0,"cancel reset");
Select(26);Check(QuestCollectionDrops.Remaining(s.Selected,974)==0,"full inventory fixture has all materials");await Reject(974);Check(Count(3034)==1000&&Count(3150)==100&&s.AcceptedQuests.Contains(974u),"inventory full preserves hand-in");
Select(27);var current=db.RefreshDailyFatigue(s.Selected,DateTimeOffset.UtcNow);Sync(current);
Check(days.All(i=>!Done(i))&&Done(6067)&&EpicQuests.GetHuntCounts(current,674)[0]==1&&EpicQuests.GetHuntCounts(current,13031)[0]==0,"day reset isolates daily quests");
Console.WriteLine($"RESULT {checks} checks failures={errors.Count} {string.Join(",",errors.Take(8))}");
return errors.Count==0?0:1;
