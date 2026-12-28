using FreshRoot;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

void Assert(bool value, string message) { if (!value) throw new Exception(message); }
var asm = typeof(CharStore).Assembly;
using var profileStream = asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n => n.EndsWith("awakening-profiles.json")))!;
var profiles = JsonSerializer.Deserialize<JsonElement>(profileStream).EnumerateArray().ToArray();
using var discountStream = asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n => n.EndsWith("awakening-sp-discounts.json")))!;
var rules = JsonSerializer.Deserialize<JsonElement>(discountStream).EnumerateArray().ToArray();
Assert(rules.Length==62 && rules.All(r=>r.GetProperty("Quest").GetUInt32()==SkillQuestDiscounts.QuestId),"Unexpected discount catalog");
int checks = 0;
foreach (var rule in rules)
{
 int job = rule.GetProperty("Job").GetInt32(), skill = rule.GetProperty("Skill").GetInt32();
 var profile = profiles.First(p => p.GetProperty("Job").GetInt32() == job && p.GetProperty("Stage").GetInt32() == 3 &&
  p.GetProperty("Selectable").EnumerateArray().Any(s => s.GetInt32() == skill));
 int branch = profile.GetProperty("Branch").GetInt32();
 var fresh = new CharRow(1,"isolated",0,"case",100,job,JsonSerializer.Serialize(new {grow_type=branch | 0x30, skills=new[]{new[]{1,1,102}}, completed_quests=Array.Empty<int>()}));
 // Use the real serializer to write the quest key used by this server.
 var withQuest = typeof(CharStore).GetMethod("WithCompletedQuests", BindingFlags.Static|BindingFlags.NonPublic)!
  .Invoke(null, new object[]{fresh.StateJson,new List<uint>{6413}}) as string;
 var free = fresh with {StateJson=withQuest!};
 Assert(!CharStore.GetSkills(fresh).ContainsKey(skill),$"{job}:{skill} was granted without the quest");
 var expectedDef = SkillBranches.Get(job,skill,(byte)(branch|0x30));
 Assert(CharStore.GetSkills(free).GetValueOrDefault(skill).Level == SkillCatalog.Cap(expectedDef!,100),$"{job}:{skill} free rank differs from PVF cap");
 var inactive = free with {StateJson=free.StateJson.Replace($"\"grow_type\":{branch|0x30}",$"\"grow_type\":0")};
 Assert(!CharStore.GetSkills(inactive).ContainsKey(skill),$"{job}:{skill} granted to an unadvanced character");
 var other = free with {StateJson=free.StateJson.Replace($"\"grow_type\":{branch|0x30}",$"\"grow_type\":{((branch % 5) + 1)|0x30}")};
 Assert(!CharStore.GetSkills(other).ContainsKey(skill),$"{job}:{skill} granted to another career");
 var def=SkillBranches.Get(job,skill,(byte)(branch|0x30));
 Assert(def != null && Enumerable.Range(1,SkillCatalog.Cap(def,100)).All(rank=>SkillQuestDiscounts.Cost(job,skill,def,rank,true)==0),$"{job}:{skill} still charges SP");
 Assert(SkillQuestDiscounts.Cost(job,skill,def!,1,false)==SkillCatalog.Cost(def!,1),$"{job}:{skill} lost normal paid cost");
 Assert(!CharStore.GetDuelSkills(free).ContainsKey(skill),$"{job}:{skill} leaked into duel grants");
 checks++;
}
Console.WriteLine($"PASS {checks} job/skill rules: quest gate, PVF rank cap, career gate, SP discount, duel isolation");

var root=Path.Combine(AppContext.BaseDirectory,"isolated-"+Guid.NewGuid().ToString("N"));
var config=new AppConfig {Database=new AppConfig.DbConfig {Port=1}};
var log=new FileLog(root); var store=new CharStore(config,log,root);
const string account="isolated-account";
Assert(!store.PostgresUp && store.CreateAccount(account,"isolated-password"),"Isolation failed");
var game=new GameServer(config,store,log);
var created=store.CreateCharacter(account,"AwakeAsura",0,0)!;
var row=store.SetLevel(account,created.Id,100)!;
row=store.SetGrowType(row,0x34);
var quests=Enumerable.Range(1,3).SelectMany(stage=>AwakeningProfiles.Get(0,4,stage).Quests).Distinct().ToArray();
row=store.SetCompletedQuests(account,row.Id,quests)!;
Assert(CharStore.GetSkills(row).GetValueOrDefault(243).Level==4,"Third awakening didn't supply rank 4");
// No stored rank for 243. Granting four ranks must not reimburse an extra 500 SP.
var initial=SkillBranches.Initial(CharStore.GetGrowType(row),row.Level,row.Job).ToDictionary(a=>a[0],a=>(Level:a[1],Slot:a[2]));
Assert(initial[230].Level==1,"Expected one starter rank for skill 230");
initial[230]=(9,initial[230].Slot);
row=store.SetSkillsAndSpSpent(account,row.Id,initial,1000)!;
Assert(CharStore.GetSkills(row)[243].Level==4,"Missing derived rank");
row=store.NormalizeSkillQuestDiscount(row)!;
Assert(row!=null && CharStore.GetSpSpent(row)==1000-8*35,"Legacy refund includes unpurchased ranks");
Assert(store.NormalizeSkillQuestDiscount(row!)==null && CharStore.GetSpSpent(store.FindCharacter(created.Id)!)==720,"Legacy discount replay");
Console.WriteLine("PASS legacy refund excludes derived ranks and runs once");
var session=new GameSession{Selected=row,Phase="Town",Account=account,GamePort=config.GamePort};
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
var reset=typeof(GameServer).GetMethod("HandleSkillResetAsync",flags)!;
var train=typeof(GameServer).GetMethod("HandleSkillTrainingAsync",flags)!;
async Task Call(MethodInfo handler,byte[] body){using var wire=new MemoryStream();await (Task)handler.Invoke(game,new object[]{wire,session,body})!;Assert(wire.Length>0,"No protocol response");}
await Call(reset,new byte[]{0,0});
Assert(CharStore.GetSkills(session.Selected!).GetValueOrDefault(243).Level==4,"Manual reset removed second awakening");
await Call(reset,new byte[]{0,1});
Assert(CharStore.GetSkills(session.Selected!).GetValueOrDefault(243).Level==4,"Auto-allocation reset removed second awakening");
var payload=Convert.FromHexString("0021BA00000A4E010001E60000085C0000113500000A32000029330000012F0000133400000A0800000119000009B000000A520100014F010003F100000BEA00000D150000011600002163000010640000152000001A3E0000213900001F01000001110000011400002A020000271301000512010005D4000005D2000005D3000005A100000101F9E48649");
await Call(train,payload);
row=store.FindCharacter(created.Id)!;
Assert(CharStore.GetSkills(row).GetValueOrDefault(243).Level==4,"Captured auto-allocation omitted free awakening");
Assert(CharStore.GetSpSpent(row)==15200-8*35-17*15,"Captured auto-allocation SP cost changed");
using(var raw=JsonDocument.Parse(row.StateJson))Assert(raw.RootElement.GetProperty("skills").EnumerateArray().Any(s=>s[0].GetInt32()==243&&s[1].GetInt32()==4),"Free awakening wasn't persisted");
Console.WriteLine("PASS captured auto-allocation: reset -> auto-allocation preserves rank 4, 14665 SP after quest 6413 (skill 230 x8, skill 92 x17), saved rank 4");
await Call(reset,new byte[]{0,0});
Assert(CharStore.GetSkills(session.Selected!).GetValueOrDefault(243).Level==4 && CharStore.GetSpSpent(session.Selected!)==0,"Repeated reset failed");
await Call(train,new byte[]{0,1,243,0,1,1,0});
Assert(CharStore.GetSkills(store.FindCharacter(created.Id)!).GetValueOrDefault(243).Level==4,"Refund lowered the free floor");
Console.WriteLine("PASS repeated reset and manual refund guard");
foreach(int level in new[]{84,85,90,95,100})
{
 var lower=row with{Level=level};
 var skills=new Dictionary<int,(int Level,int Slot)>();
 AwakeningFreeSkills.Apply(lower,skills);
 int expected=level<85?0:1+(level-85)/5;
 Assert(skills.GetValueOrDefault(243).Level==expected,$"Level {level} didn't yield rank {expected}");
}
Console.WriteLine("PASS level progression: 84/85/90/95/100 -> 0/1/2/3/4");
var live=store.FindCharacter(created.Id)!;
var townSpent=CharStore.GetSpSpent(live);
var setDuel=typeof(CharStore).GetMethod("SetDuelSkillsAndSpSpent",flags)!;
var skillset=CharStore.GetDuelSkills(live);
var floor=skillset.GetValueOrDefault(230).Level;
skillset[230]=(9,102);
var legacy=(CharRow)setDuel.Invoke(store,new object[]{account,live,skillset,1000L,true,null!})!;
var migrated=store.NormalizeDuelSkillQuestDiscount(legacy)!;
Assert(migrated!=null && CharStore.GetDuelSpSpent(migrated)==1000-(9-floor)*35,"duel SP refund");
Assert(store.NormalizeDuelSkillQuestDiscount(migrated!)==null&&CharStore.GetSpSpent(migrated!)==townSpent,"duel migration repeated or town affected");
Console.WriteLine("PASS duel SP one-time discount, town unchanged");
foreach(byte mode in new byte[]{1,2}){
var type=typeof(GameServer).GetNestedType("DuelRoom",BindingFlags.NonPublic)!;
var room=Activator.CreateInstance(type,new object[]{(ushort)42,(byte)0,new byte[]{65},(short)0,null!,mode,false})!;
var seats=(Array)type.GetProperty("Seats")!.GetValue(room)!;
for(int i=0;i<2;i++){
var seat=seats.GetValue(i)!;
typeof(GameServer).GetMethod("AddDuelMember",flags)!.Invoke(game,new object[]{room,seat,new GameSession{Selected=live with{Id=i+1}}});
Assert((byte)seat.GetType().GetProperty("State")!.GetValue(seat)! ==(mode==1?0:i+1),"wrong seat");
}}
Console.WriteLine("PASS individual and team seats");

System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var duel=new GameServer(config,store,log);
var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(duel)!;
var lobby=(HashSet<GameSession>)typeof(GameServer).GetField("_duelLobby",flags)!.GetValue(duel)!;
var rooms=(System.Collections.IDictionary)typeof(GameServer).GetField("_duelRooms",flags)!.GetValue(duel)!;
var members=(System.Collections.IDictionary)typeof(GameServer).GetField("_duelMembership",flags)!.GetValue(duel)!;
GameSession Player(CharRow actor){
    var player=new GameSession {Authed=true,Selected=actor,Stream=new MemoryStream(),Account=actor.AccountId,
        GamePort=ChannelTable.FreeDuelPort,Phase="DuelLobby",Roster=[actor]};
    online[actor.Id]=player;
    lobby.Add(player);
    return player;
}
var owner=Player(store.FindCharacter(live.Id)!);
var observer=Player(live with {Id=live.Id+100,AccountId="spectator"});
var route=typeof(GameServer).GetMethod("RouteDuelAsync",flags)!;
async Task Send(GameSession p,ushort op,byte[] data){
    Assert(await (Task<bool>)route.Invoke(duel,[p,op,data])!,"duel routing");
}
var leave=typeof(GameServer).GetMethod("LeaveDuelAsync",flags)!;
byte[] RoomRequest(string text,byte trailer){
    byte[] name=System.Text.Encoding.GetEncoding(936).GetBytes(text);
    return [0,..BitConverter.GetBytes(name.Length),..name,0,0,0,trailer,0];
}
foreach(byte tail in new byte[]{1,3}){
    observer.Stream!.SetLength(0);
    await Send(owner,50,RoomRequest("决斗场练习中",tail));
    Assert(rooms.Count==1 && members.Contains(owner) && observer.Stream!.Length==0,"practice must not be public");
    var practice=members[owner]!;
    var roomClass=practice.GetType();
    ushort number=(ushort)roomClass.GetProperty("Id")!.GetValue(practice)!;
    Assert((byte)roomClass.GetProperty("Mode")!.GetValue(practice)! ==6,"practice mode");
    await Send(observer,51,[..BitConverter.GetBytes(number),0]);
    Assert(!members.Contains(observer) && observer.Phase=="DuelLobby","no joining a practice room");
    observer.Stream!.SetLength(0);
    owner.Stream!.SetLength(0);
    await Send(owner,53,[1]);
    Assert(owner.Stream!.Length==0 && observer.Stream!.Length==0,"practice ready must not start a match");
    await Send(owner,54,[2]);
    Assert((byte)roomClass.GetProperty("Mode")!.GetValue(practice)! ==6,"practice mode is fixed");
    owner.Stream!.SetLength(0);
    await (Task)leave.Invoke(duel,[owner,false])!;
    var frames=((MemoryStream)owner.Stream!).ToArray();
    bool cleared=false;
    for(int pos=0;pos<frames.Length;pos+=BitConverter.ToInt32(frames,pos+3))
        if(frames[pos]==0 && BitConverter.ToUInt16(frames,pos+1)==43)cleared=true;
    Assert(cleared,"private seat cleanup reaches owner");
    Assert(rooms.Count==0 && !members.Contains(owner) && owner.Phase=="DuelLobby" && observer.Stream!.Length==0,"practice cleanup");
}
await Send(owner,50,RoomRequest("普通房间",1));
Assert(rooms.Count==0,"compact practice trailer is not a public room");
observer.Stream!.SetLength(0);
await Send(owner,50,RoomRequest("普通房间",0));
Assert(rooms.Count==1 && observer.Stream!.Length>0,"ordinary room visible");
ushort id=(ushort)rooms.Keys.Cast<object>().Single();
await Send(observer,51,[..BitConverter.GetBytes(id),0]);
Assert(members.Contains(observer),"ordinary join");
await (Task)leave.Invoke(duel,[observer,false])!;
await (Task)leave.Invoke(duel,[owner,false])!;
Assert(rooms.Count==0,"ordinary room releases");
Console.WriteLine("PASS both practice requests, private room, ready, cleanup, ordinary room visibility and join");
var savedPve=CharStore.GetSkills(owner.Selected!).OrderBy(p=>p.Key).ToArray();
var passives=typeof(GameServer).Assembly.GetType("FreshRoot.DuelSkillRules")!.GetMethod("AwakeningPassives")!;
foreach(int stage in new[]{2,3}){
    var rows=(IEnumerable<int[]>)passives.Invoke(null,[0,(byte)0x34,stage])!;
    var first=rows.First();
    int ability=first[0];
    using var output=new MemoryStream();
    byte[] allocate=[0,1,(byte)ability,(byte)(ability>>8),0,1,1,0,0,0,0];
    await (Task)train.Invoke(duel,[output,owner,allocate])!;
    Assert(output.Length>16 && output.ToArray()[16]==1,"duel auto-allocation");
    var ranks=CharStore.GetDuelSkills(store.FindCharacter(live.Id)!);
    Assert(ranks[ability]==(0,108+stage),"awakening passive placement");
    Assert(ranks.Values.Select(x=>x.Slot).Distinct().Count()==ranks.Count,"distinct duel slots");
    Assert(savedPve.SequenceEqual(CharStore.GetSkills(owner.Selected!).OrderBy(p=>p.Key)),"PvE unaffected");
}
Console.WriteLine("PASS auto-allocation, duel passive slots, PvE isolation");
Console.WriteLine("ALL CHECKS PASSED");
