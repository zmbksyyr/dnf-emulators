using FreshRoot;
using System.Reflection;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var dir=Directory.CreateTempSubdirectory("V34-rewards-").FullName;
Directory.SetCurrentDirectory(dir);
Directory.CreateDirectory("state");
var cfg=new AppConfig();
cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(dir);
int passed=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name); Console.WriteLine("ok "+name);passed++;}
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
const BindingFlags stat=BindingFlags.Static|BindingFlags.NonPublic;
var now=DateTimeOffset.UtcNow;
string State(object o)=>JsonSerializer.Serialize(o);
CharRow Hero(int n,string state)=>new(n,n==8?"a2":"a"+n,n==8?1:0,"hero"+n,100,11,state);
var heroes=Enumerable.Range(1,12).Select(n=>Hero(n,State(new{level=100,job=11,grow_type=53,gold=100000,
    completed_quests=n==8?new[]{3104,3105,111}:Array.Empty<int>(),
    inventory=new int[][]{[65,490003266,3],[66,490006925,2],[67,490707894,1],[9,100050882,1]}}))).ToArray();
heroes[10]=Hero(11,State(new{inventory=new int[][]{[65,24,3],[66,25,1]},sort_lock=new Dictionary<string,int>{{"66",1}}}));
var guild=new Guild{Id=1,Master=1,Name="测试",Members=heroes.ToDictionary(x=>x.Id,x=>new Guild.Member(x.Name))};
var book=new CharStore.GuildBook{Guilds=[guild],Next=2};
File.WriteAllText("state/store.json",State(new{Characters=heroes,GuildRegistry=book,AccountCargoCapacity=new{a4=1}}));
var db=new CharStore(cfg,log,dir);
var server=new GameServer(cfg,db,log);
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!;
GameSession Player(int n){
 var row=db.FindCharacter(n);
 return online[n]=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Stream=new MemoryStream(),Town=38,Area=1};
}
object Store(string name,params object[] a)=>typeof(CharStore).GetMethod(name,flags)!.Invoke(db,a);
object Static(string name,params object[] a)=>typeof(CharStore).GetMethod(name,stat)!.Invoke(null,a);
async Task Call(string name,params object[] a)=>await (Task)typeof(GameServer).GetMethod(name,flags)!.Invoke(server,a)!;
async Task Op(GameSession s,ushort op,byte[] payload)=>await Call("DispatchAsync",s.Stream,s,"audit",op,payload);
List<(ushort Op,byte[] Body)> Drain(GameSession s){
 var sink=(MemoryStream)s.Stream;var bytes=sink.ToArray();sink.SetLength(0);sink.Position=0;
 var rows=new List<(ushort,byte[])>();
 for(int i=0;i<bytes.Length;){
 int n=ToInt32(bytes,i+3);if(n<16||i+n>bytes.Length)throw new Exception("invalid frame");
 rows.Add((ToUInt16(bytes,i+1),bytes[(i+16)..(i+n)]));i+=n;}
 return rows;
}
foreach(int grow in new[]{5,21,37,53}){
 var items=CharStore.Level100HighestMailItems(Hero(1,State(new{grow_type=grow})));
 Check(items.Count==6 && items.Contains((10313513u,5L)),"armor "+grow);
}
CharRow Loot(CharRow row,long item,long count=1)=> (CharRow)Static("PlanDungeonLoot",row,"quest:test",new List<(long,long)>{(item,count)},0,0,0u);
for(int stage=0;stage<4;stage++){
 int size=24+8*stage;
 CharRow Full(int count)=>Hero(1,State(new{inventory_expansion_stage=stage,inventory=Enumerable.Range(9,count).Select(n=>new[]{n,400260322,1}).ToArray()}));
 Check(Loot(Full(size),400260322)==null,"full "+size);
 var last=Loot(Full(size-1),400260322);
 Check(last!=null && CharStore.GetInventory(last).Any(i=>i.Slot==size+8),"last "+size);
}
var food=Loot(heroes[0],24,3);
Check(PetInventory.Read(food).Single() is {Slot:216,Item:24,Serial:3} && !CharStore.GetInventory(food).Any(i=>i.ItemId==24),"pet food");
Check(Loot(food,24,3)==food,"receipt");
var petfull=Hero(1,State(new{pet_inventory=Enumerable.Range(216,56).Select(i=>new PetItem(i,25,1))}));
Check(Loot(petfull,24)==null,"full pet inventory");
var migrated=(CharRow)Store("MoveLegacyPets",db.FindCharacter(11));
Check(PetInventory.Read(migrated).Single() is {Item:24,Serial:3} && CharStore.GetInventory(migrated).Single().ItemId==25,"legacy pet lock preserved");
Check((CharRow)Store("MoveLegacyPets",migrated)==migrated,"legacy migration idempotent");
var a=Player(1);var b=Player(2);
await Call("PublishVolumesAsync",b.Stream,b);
var volumes=Drain(b).Single(x=>x.Op==703).Body;
Check(volumes.Length==100 && ToUInt32(volumes,8)==3104 && ToUInt32(volumes,56)==3105,"book account");
byte[] Group(int act,int id=0,string name="",string key="",int target=0){
 byte[] p=new byte[118];GetBytes(id).CopyTo(p,13);p[18]=(byte)(key==""?0:1);
 Encoding.ASCII.GetBytes(name).CopyTo(p,23);Encoding.ASCII.GetBytes(key).CopyTo(p,104);
 GetBytes(target).CopyTo(p,109);GetBytes(act).CopyTo(p,114);return p;
}
Guild ReadGuild()=>db.ReadGuildBook().Guilds.Single();
await Op(a,1774,Group(1,name:"Team",key:"4321"));
var create=Drain(a);
Check(ReadGuild().Circles.Count==1 && create.Any(x=>x.Op==1912&&x.Body.Length==1320)&&create.Any(x=>x.Op==1914&&x.Body.Length==12004),"group create");
await Op(b,1774,Group(7,1,key:"0000"));
Check(ReadGuild().Circles.Single().Users.Count==1,"group private");
await Op(b,1774,Group(7,1,key:"4321"));
Check(ReadGuild().Circles.Single().Users.SetEquals([1,2]),"group join");
var stranger=Player(3);
Drain(b);Drain(stranger);
await Op(a,17,[73,..new byte[6],..GetBytes(2),65,66]);
Check(Drain(b).Any(x=>x.Op==1910&&x.Body.Length==313) && !Drain(stranger).Any(x=>x.Op==1910),"private group chat");
await Op(b,1774,Group(2,1));
Check(ReadGuild().Circles.Count==1,"group permission");
await Op(a,1774,Group(8,1));
Check(ReadGuild().Circles.Single().Leader==1,"leader cannot orphan group");
await Op(a,1774,Group(3,1,target:2));
await Op(a,1774,Group(8,1));
await Op(b,1774,Group(8,1));
Check(ReadGuild().Circles.Count==0,"leader transfer and leave");
await Op(a,1499,[1,0,1,0]);await Op(a,1498,[]);
var ranks=Drain(a);
Check(ranks.Any(x=>x.Op==1499&&x.Body.Length==86)&&ranks.Any(x=>x.Op==1498&&x.Body.Length==117),"guild ranking");
await Op(a,1297,[..new byte[13],..GetBytes(490003266),5]);
Check(ReadGuild().Envelopes.Single().Total==4000 && CharStore.GetInventory(a.Selected).Single(i=>i.ItemId==490003266).Count==2,"send envelope");
await Op(b,1298,[..new byte[13],..GetBytes(1)]);
await Op(b,1296,[..new byte[13],..GetBytes(1)]);
Check(Drain(b).Any(x=>x.Op==1296 && x.Body.Length==41),"red packet history");
int wallet=db.GetCera(b.Selected);
Check(wallet>0 && ReadGuild().Envelopes[0].Claims.Count==1,"claim wallet");
bool TryTake(int n,int id,DateTimeOffset at){
 try{Store("TakeEnvelope",db.FindCharacter(n),id,at);return true;}
 catch(TargetInvocationException e) when(e.InnerException is GuildOpException){return false;}
}
Check(!TryTake(8,1,now) && db.GetCera(b.Selected)==wallet,"alt cannot take again");
Check(!TryTake(9,1,now.AddDays(2)),"expired");
foreach(int who in new[]{3,4,5})Check(TryTake(who,1,now),"claim "+who);
var race=await Task.WhenAll(new[]{6,7,9}.Select(who=>Task.Run(()=>TryTake(who,1,now))));
Check(race.Count(x=>x)==1,"one winner for last share");
var reopen=new CharStore(cfg,log,dir);
Check(reopen.ReadGuildBook().Guilds.Single().Envelopes[0].Claims.Sum(x=>x.Amount)==4000 &&
 new[]{2,3,4,5,6,7,9}.Sum(i=>reopen.GetCera(reopen.FindCharacter(i)))==4000,"restart conserved Cera");
await Op(a,1297,[..new byte[13],..GetBytes(490003266),2]);
Check(CharStore.GetInventory(a.Selected).Single(i=>i.ItemId==490003266).Count==2,"invalid shares retain item");
var use=Player(10);
byte[] potion=[66,0,0,..GetBytes(0),..GetBytes(490006925),..new byte[4]];
await Op(use,44,potion);await Op(use,44,potion);
var until=JsonNode.Parse(use.Selected.StateJson)["pc_rest_guard_until"]?.GetValue<long>()??0;
Check(CharStore.GetInventory(use.Selected).Single(i=>i.ItemId==490006925).Count==1 &&
 Math.Abs(until-DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds())<60000,"guard once");
Check((int)Static("GuardDuration",10005909L)==30 && (int)Static("GuardDuration",490007908L)==60,"other guards");
byte[] order=[..GetBytes(3037),..GetBytes(3),..GetBytes(280),..GetBytes(0),0];
await Op(use,21,order);Check(CharStore.GetGold(use.Selected)==100000,"no cube in town");
use.Phase="Dungeon";use.DungeonId=100000151;use.MapId=100000222;
await Op(use,21,order);
Check(CharStore.GetGold(use.Selected)==97000 && CharStore.GetInventory(use.Selected).Any(i=>i.Slot==367 && i.ItemId==3037 && i.Count==3),"cube fixed slot");
await Op(use,21,[..GetBytes(3037),..GetBytes(999),..GetBytes(280),..GetBytes(0),0]);
Check(CharStore.GetGold(use.Selected)==97000,"no overdraft");
use.PlayerDead=true;await Op(use,21,order);Check(CharStore.GetGold(use.Selected)==97000,"no cube while dead");
use.PlayerDead=false;
var rules=typeof(CharStore).Assembly.GetType("FreshRoot.AttendanceStoneCN")!;
bool Fits(long item,long gear)=>(bool)rules.GetMethod("Accepts",stat)!.Invoke(null,[item,gear])!;
Check(Fits(490707894,100050882)&&!Fits(490707895,100050882)&&!Fits(490708031,100050882),"stone scope");
Check(Fits(490019418,100050882)&&Fits(490022661,100050882)&&Fits(490707228,101000860),"generic and weapon");
var saved=db.TransportEpic(db.FindCharacter(4),67,9);
Check(saved.Row!=null&&!CharStore.GetInventory(saved.Row).Any(x=>x.Slot==9||x.Slot==67),"cargo move");
use.DungeonEnteredAt=now;use.WisdomBossMap=use.MapId;
bool Pending()=>(bool)typeof(GameServer).GetMethod("PendingGuideResult",flags)!.Invoke(server,[use])!;
Check(!Pending(),"no credit retreat");
use.SettlementStarted=true;use.KilledByMap[use.MapId]=new();
Check(!Pending(),"no credit empty map");
var catalog=typeof(Packets).GetField("ExtendedQuestRooms",stat).GetValue(null);
var layouts=(System.Collections.IDictionary)catalog.GetType().GetProperty("Value").GetValue(catalog);
var room=layouts[use.MapId];
var enemies=(int[])room.GetType().GetProperty("Enemies").GetValue(room);
use.KilledByMap[use.MapId]=enemies.Select(i=>(uint)i).ToHashSet();
Console.WriteLine($"Wisdom enemies {Packets.RoomMonsterCount(use.MapId)} matched {Packets.ClearedEnemyCount(use.MapId,use.KilledByMap[use.MapId])}");
Check(Pending(),"guide eligible");
use.SettlementPublished=true;Check(!Pending(),"no credit twice");
var myths=EquipmentCatalog.Wear.Keys.Where(i=>EquipmentMetadata.Level(i)==100 && EquipmentMetadata.Rarity(i)==7).ToList();
Check(myths.Count>0 && myths.All(m=>Fits(10325866,m) && Fits(490708031,m) && Fits(490709688,m)&& !Fits(490707894,m)),"myth rules "+myths.Count);
Check(!Fits(10325866,100050882),"myth-only");
use.SettlementPublished=false;
use.WisdomLootGranted=true;
use.Op31Sent=true;
Drain(use);
await Op(use,42,[]);
var exit=Drain(use);
Console.WriteLine("guide exit "+use.Phase+" ops "+string.Join(",",exit.Select(e=>e.Op).Take(45)));
Check(exit.Any(x=>x.Op==34) && use.Phase=="Town","lost C46 settled before return");
await Op(use,46,[]);
Check(!Drain(use).Any(x=>x.Op==34),"late C46 after return");
var retry=Player(12);
retry.DungeonId=100000151;retry.MapId=retry.WisdomBossMap=100000222;
retry.Phase="Dungeon";retry.DungeonEnteredAt=now;retry.SettlementStarted=true;
retry.KilledByMap[retry.MapId]=enemies.Select(i=>(uint)i).ToHashSet();
retry.Op31Sent=true;retry.WisdomLootGranted=true;
await Op(retry,72,[1,0]);
Check(Drain(retry).Count(x=>x.Op==34)==1,"pending clear on retry");
Console.WriteLine($"PASS {passed} V34 reward checks");
