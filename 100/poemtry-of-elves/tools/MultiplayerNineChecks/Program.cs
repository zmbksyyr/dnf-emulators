#nullable disable
using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var channel=Path.GetFullPath("channel_info_s100.etc");
var root=Directory.CreateTempSubdirectory("multiplayer-nine-").FullName;
Directory.SetCurrentDirectory(root);
Directory.CreateDirectory("state");
int count=0;
void Check(bool ok,string label){
    if(!ok)throw new Exception("FAIL "+label);
    count++;
}
void Pass(string label)=>Console.WriteLine($"PASS {count} {label}");
var flags=BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public|BindingFlags.Static;
object Invoke(object owner,string name,params object[] args)=>
    (owner as Type??owner.GetType()).GetMethod(name,flags).Invoke(owner is Type?null:owner,args);
T Field<T>(object owner,string name)=>(T)owner.GetType().GetField(name,flags).GetValue(owner);
void Set(object owner,string name,object value)=>owner.GetType().GetField(name,flags).SetValue(owner,value);
CharRow Row(int id,int job=0,byte grow=49)=>new(id,"sim"+id,0,"p"+id,100,job,CharStore.NewState(job,100,grow));
byte[] U(int n)=>GetBytes((ushort)n);
byte[] I(int n)=>GetBytes(n);
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);
if(Environment.GetEnvironmentVariable("PVF_PATH") is {Length:>0} path){
    Check(File.Exists(path) && PvfResources.Initialize(cfg,null,root),"local PVF provider");
    Console.WriteLine("V34 skills "+SkillBranches.Warmup());
}
var groups=new List<string>();
for(int job=0;job<16;job++)
for(byte grow=0;grow<=5;grow++){
    var list=CharStore.GetEquipment(Row(1,job,grow) with {Level=1,StateJson=CharStore.NewState(job,1,grow)});
    if((job is 9 or 10 ? grow==0 : grow>0 && grow<=((int[]) [5,4,5,5,4,4,4,4,5,0,0,5,4,4,4,4])[job])){
        Check(list.Count==6 && list.Select(t=>t.EquipSlot).Order().SequenceEqual(Enumerable.Range(11,6)),"starter slots "+job+"-"+grow);
        foreach(var item in list.OrderBy(x=>x.EquipSlot)){
            Check(item.ItemId!=0,"starter item");
            groups.Add($"{job},{grow},{item.EquipSlot},{item.ItemId}");
        }
    }
}
Check(groups.Count==378,"63 starter sets");
var signature=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(string.Join("\n",groups))));
Check(signature=="2227AEB0E9129DD2E10037B1F7183F9BD5E2B53554F44C076BF6AC988AC6133C","V34 create equipment reference "+signature);
Pass("63 jobs, six exact create slots each");
foreach(int lv in Enumerable.Range(1,100))
    for(int n=0;n<2;n++)Check(EquipmentMetadata.WornSlot(DungeonRewards.Card(lv)) is >=11 and <=23,"card "+lv);
Pass("ordinary cards exclude cosmetics");
Check(SkillBranches.Get(4,49,49).Costs is [40],"sp");
Check(SkillBranches.Get(6,122,49).Prereq is [50,1,37,1],"pre");
Check(SkillBranches.Get(14,68,49).Prereq.Length==0,"remove pre");
foreach(var (job,id) in new[]{(4,253),(4,298),(4,299),(8,138),(8,139)})Check(SkillBranches.Get(job,id,49).Active,"active "+job+"/"+id);
Pass("eight skill fields");

var main=Row(1);
var json=JsonNode.Parse(main.StateJson).AsObject();
var materials=new long[]{490014022,10317421,10317419,10312876};
var slots=new Dictionary<long,int>();
var inventory=new JsonArray();
foreach(long m in materials){
    var at=CharStore.CategoryRange(m).Start;
    while(slots.ContainsValue(at))at++;
    slots[m]=at;
    inventory.Add(new JsonArray(at,m,m==10317419?300:m==10312876?100:m==490014022?2:1));
}
json["inventory"]=inventory;
json["worn_talisman"]=JsonSerializer.SerializeToNode(new CharStore.TalismanItem[]{new(34,100400003,[1,2,3])});
json["talisman_inventory"]=JsonSerializer.SerializeToNode(new CharStore.TalismanItem[]{
    new(2,100400002,[1,2,3]),new(80,10605128,[]),new(320,10605128,[])});
main=main with{StateJson=json.ToJsonString()};
var second=Row(2);
var partner=Row(3) with{AccountId=main.AccountId,Slot=1};
var ticket=Row(4);
ticket=ticket with{StateJson=JadeInventory.AddCompass(ticket.StateJson,7,490015182,JadeInventory.CreateCompass(490015182))};
var ledger=JsonSerializer.Serialize(new{Capsules=320,Hires=new[]{new{Id=7,Grade=0,Job=1,Grow=1}}});
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new {
    Characters=new[]{main,second,partner,ticket},NextCharId=5,AdventureLedgers=new{sim1=ledger},AdventureGroups=new{sim1="group"}
}));
var store=new CharStore(cfg,log,root);
GameServer Create(CharStore db)=>new GameServer(cfg,db,log,table:ChannelTable.Load(channel,log));
var game=Create(store);
var online=Field<ConcurrentDictionary<int,GameSession>>(game,"_online");
GameSession Login(int id)=>online[id]=new GameSession{Authed=true,Account=store.FindCharacter(id).AccountId,Phase="Town",Selected=store.FindCharacter(id),Stream=new MemoryStream(),GamePort=20008,Town=38};
var a=Login(1);var b=Login(2);var c=Login(3);var payer=Login(4);
async Task Op(GameSession who,ushort op,byte[] body)=>await (Task)Invoke(game,"DispatchAsync",who.Stream,who,"sim",op,body);
List<byte[]> PacketsFor(GameSession who,int op){
    var bytes=((MemoryStream)who.Stream).ToArray();
    var packets=new List<byte[]>();
    for(int i=0;i<bytes.Length;){
        int end=i+ToInt32(bytes,i+3);
        if(end<=i+15||end>bytes.Length)throw new Exception("packet size");
        if(ToUInt16(bytes,i+1)==op)packets.Add(bytes[(i+16)..end]);
        i=end;
    }
    return packets;
}
uint Item(int slot)=>CharStore.GetTalismanItems(a.Selected).Single(x=>x.Slot==slot).Item;
long Quantity(long id)=>CharStore.GetInventory(a.Selected).Where(x=>x.ItemId==id).Sum(x=>x.Count);
CharRow Probe(CharRow row,ushort op,byte[] command)=>(CharRow)Invoke(store,"WorkshopRune",row,op,command,null);
var blocked=main with{StateJson=(string)Invoke(typeof(CharStore),"WithSortLock",main.StateJson,CharStore.TalismanSortLockBase+320,true)};
Check(Probe(blocked,1652,U(320))==null,"locked rune");
var full=JsonNode.Parse(main.StateJson);
full["talisman_inventory"]=JsonSerializer.SerializeToNode(Enumerable.Range(80,241).Select(i=>new CharStore.TalismanItem(i,10605128,[])));
Check(Probe(main with{StateJson=full.ToJsonString()},1652,U(320))==null,"full rune bag");
await Op(a,1652,U(320));
Check(Item(81)==10605128 && CharStore.GetTalismanItems(a.Selected).Count==3,"unplug");
await Op(a,1651,[..U(320),..U(81),..I(10605128)]);
Check(Item(320)==10605128,"native rune equip");
Check(PacketsFor(a,2).Count==2 && PacketsFor(a,19).Count==2,"actor and skills refreshed on rune removal and equip");
byte[] header=new byte[13];
await Op(a,1766,[..header,..I(slots[490014022]),..I(2)]);
Check(Quantity(490014022)==0 && CharStore.GetTalismanItems(a.Selected).Single(x=>x.Slot==2).Sockets.Distinct().Count()==3,"reforge");
await Op(a,1818,[..header,..U(2),..I(100400002),..U(slots[10317421])]);
Check(Quantity(10317421)==1,"rapid repeat");
await Task.Delay(1050);
await Op(a,1818,[..header,..U(2),..I(100400002),..U(slots[10317421])]);
Check(Quantity(10317421)==0,"retune");
byte[] up=[..header,..U(2),..I(100400002)];
byte[] upgrade=[..header,0,..U(80),..I(10605128),..I(10612911)];
var before=a.Selected;
await Op(a,1819,up);
Check(a.Selected==before,"wrong area");
a.Town=92;a.Area=0;
await Op(a,1820,[..upgrade[..20],..I(10612912)]);
Check(a.Selected==before,"cross family");
await Op(a,1819,up);
Check(Item(2)==100401044 && Quantity(10317419)==100 && Quantity(10312876)==50,"upgrade talisman");
await Op(a,1819,up);
Check(Quantity(10317419)==100,"talisman replay");
await Op(a,1820,upgrade);
Check(Item(80)==10612911 && Quantity(10317419)==0 && Quantity(10312876)==0,"upgrade rune");
before=a.Selected;
await Op(a,1820,upgrade);
await Op(a,1820,[1]);
Check(before==a.Selected && store.FindCharacter(2)==second,"no replay, unrelated intact");
Pass("rune edit, materials, town, replay, item identity");
async Task MoveArmor(bool wear){
    int start=(int)a.Stream.Position;
    int slot=CharStore.ActorSlotForEquipSlot(12);
    byte[] move=[(byte)(wear?0:3),..U(wear?9:slot),..I(400170168),..I(1),(byte)(wear?3:0),..U(wear?slot:9),..I(0),..I(0),..I(1),0,0];
    await Op(a,19,move);
    var bytes=((MemoryStream)a.Stream).ToArray();
    var notifications=new List<int>();
    for(int i=start;i<bytes.Length;i+=ToInt32(bytes,i+3))if(bytes[i]==0)notifications.Add(ToUInt16(bytes,i+1));
    Check(CharStore.GetEquipment(a.Selected).Any(x=>x.EquipSlot==12)==wear,"wear status "+wear);
    Check(notifications.Contains(14) && notifications.IndexOf(19)>notifications.LastIndexOf(14),"mastery refresh order "+string.Join(",",notifications));
}
await MoveArmor(false);
await MoveArmor(true);
before=a.Selected;
Pass("armor unequip and equip, worn notification before mastery refresh");

byte[] Train(int hero,int hire,int capsules)=>[0,..I(hero),..I(hire),..I(capsules)];
JsonNode Ledger()=>JsonSerializer.SerializeToNode(Invoke(store,"AdventureSnapshot",a.Account));
int Wallet()=>Ledger()["Points"][3].GetValue<int>();
int Capsules()=>Ledger()["Capsules"].GetValue<int>();
var untouched=c.Selected;
await Op(a,1802,Train(2,0,17));
await Op(a,1802,Train(3,7,17));
await Op(a,1802,Train(3,0,int.MaxValue));
Check(Capsules()==320,"other accounts and forged amounts rejected");
Set(a,"EpicSequence",(ushort)477);
await Op(a,1802,Train(3,0,13));
await Op(a,1802,Train(3,0,13));
Set(a,"EpicSequence",null);
Check(Capsules()==307 && Wallet()==200 && Ledger()["Training"]["3"]["Experience"].GetValue<int>()==650000,"real member level 10");
Check(c.Selected==untouched && a.Selected==before,"no character exp writes");
Check(PacketsFor(c,1880).Count!=0 && PacketsFor(b,1880).Count==0,"account-only refresh");
await Op(a,1836,Train(3,0,1)[..9]);
Check(Wallet()==200,"no double claim");
await Op(a,1802,Train(0,7,6));
Check(Capsules()==301 && Wallet()==250,"hire milestone");
await Op(a,1802,Train(3,0,247));
Check(Capsules()==54 && Wallet()==1050 && Ledger()["Training"]["3"]["RewardLevel"].GetValue<int>()==50,"character cap");
await Op(a,1802,Train(3,0,1));
Check(Capsules()==54 && Wallet()==1050,"no charge at cap");
Check(JsonSerializer.SerializeToNode(Invoke(new CharStore(cfg,log,root),"AdventureSnapshot",a.Account))["Capsules"].GetValue<int>()==54,"durable ledger");
Pass("adventure member and hire EXP, caps, account isolation and restart");

var control=game.Activities.Read();
game.Activities.Update(control.Revision,true,control.Events.Where(e=>e.Id==4171).Select(e=>e with{Enabled=true}).ToArray());
var dungeon=SeasonCatalog.Data.Dungeons.First(x=>x.Id==SeasonCatalog.Destiny);
var season=new SeasonRun(dungeon);
typeof(SeasonRun).GetProperty("Presets").SetValue(season,new byte[5]);
Set(season,"Owner",a.Selected.Id);
a.Season=season;a.Phase="Dungeon";a.DungeonId=dungeon.Id;
byte[] card=[..I(0),..I(2),..I(400050198)];
int Picked()=>Field<System.Collections.IDictionary>(season,"Picks").Count;
await Op(a,1896,[..I(0),..I(2),..I(1)]);
Check(Picked()==0,"foreign destiny card");
await Op(a,1896,card);
await Op(a,1896,card);
Check(Picked()==1,"one valid card per node");
Set(season,"PaidPoints",324);
Set(season,"PaidChests",5);
var state=store.FindCharacter(1);
await Op(a,1894,new byte[8]);
await Op(a,1894,new byte[8]);
var results=PacketsFor(a,1894);
Check(results.Count==2 && results[0].SequenceEqual(results[1]) && results[0].Length==57,"destiny statement");
Check(ToInt32(results[0],5)==324 && ToInt32(results[0],9)==490023499 && ToInt32(results[0],17)==-1 && ToInt32(results[0],25)==490023501,"paid rewards only");
Check(store.FindCharacter(1)==state,"statement display has no payout");
a.Season=null;
Pass("destiny whitelist, repeated choice and payment statement");
var hub=Field<PartyHub>(game,"_parties");
var party=hub.Join(0,a.Account,(uint)a.Selected.Id).PartyId;
hub.Join(party,b.Account,(uint)b.Selected.Id);
var now=DateTimeOffset.UtcNow;
var oz=new OzmaRun(1,now);
var link=Field<object>(oz,"Link");
GameSession[] members=[a,b];
foreach(var p in members){
    p.PartyId=party;p.SpecialRunPartyId=party;p.SpecialRunMembers=2;p.SpecialRunKind=8;p.DungeonEnteredAt=now;
    p.Ozma=oz;p.Phase="Dungeon";p.DungeonId=100000592;
}
Invoke(link,"Start",members,hub);
bool Meter(int id,string op,int sec=0,int val=0)=>(bool)Invoke(oz,"MeterEvent",id,op,now,now.AddSeconds(sec),val);
byte[] ReadMeter()=>(byte[])Invoke(oz,"MeterSnapshot");
int Value(int id){
    var table=ReadMeter();
    for(int pos=4;pos<table.Length;pos+=13)if(ToInt32(table,pos)==id)return ToInt32(table,pos+4);
    return -1;
}
Check(Meter(1,"enter") && Meter(2,"enter") && ReadMeter().Length==30,"two meters");
await Op(a,1898,[63]);
Check(Value(1)==63 && Value(2)==100,"per-player sanity");
Check(PacketsFor(b,2066).Last().SequenceEqual(ReadMeter()) && !PacketsFor(c,2066).Any(),"linked peers only");
await Op(a,1898,[100]);
Check(Value(1)==63 && !(bool)Invoke(oz,"CheckThrone",100000610u,1,now),"block fake refill and throne");
Meter(1,"camp");Meter(1,"tick",15);
Check(Value(1)==78,"camp ticks");
Meter(2,"expand",15);Meter(1,"tick",20);
Check(Value(1)==88 && ToInt32(ReadMeter(),12)==130 && (bool)Invoke(oz,"CheckThrone",100000610u,1,now.AddSeconds(20)),"support recovery");
Check(!Meter(1,"report",20,1) && Value(1)==88,"late report");
Pass("Ozma peer broadcast, throne limit, camp and support");
var crow=new BlackCrowRun(BlackCrowRun.Weekly,0,DateTimeOffset.UtcNow);
foreach(var p in members){p.Ozma=null;p.BlackCrow=crow;p.SpecialRunKind=11;p.DungeonId=BlackCrowRun.Weekly;p.MapId=100001857;}
byte[] Rescue(uint map)=>(byte[])Invoke(crow,"Rescue",map,new int[]{1,2});
byte[] Use(int id,uint map,bool reset,bool clear,params uint[] enemies)=>(byte[])Invoke(crow,"UseRescue",id,map,reset,clear,enemies);
foreach(uint map in new uint[]{100001857,100001859,100001861,100001868,100003917,100003919,100003921,100003928,100001863,100003035,100003067})
    Console.WriteLine("room "+map+" "+string.Join(",",Packets.BaseRoomMonsters(map).Select(m=>m.Item2).Distinct()));
var maps=(byte[])Invoke(crow,"RescueRooms");
Check(maps.Length==24 && maps.SequenceEqual((byte[])Invoke(crow,"RescueRooms")),"stable rescue layout");
Check(Rescue(100001857)!=null && Rescue(100001857)==null && Rescue(100001863)!=null,"one rescue per map");
Check(Use(1,100001857,false,false)==null && Use(1,100001857,false,false,109012120)!=null && Use(1,100001857,false,false,109012120)==null,"target and cooldown");
Check(Use(1,100001864,true,false)==null && Use(1,100001863,true,true)==null,"reset only in cleared area");
Check(Use(1,100001864,true,true)!=null && Use(1,100001864,true,true)==null && Use(2,100001864,true,true)!=null,"per-member reset");
var owners=(byte[])Invoke(crow,"RescueStatus",0u,0);
Check(ToUInt32(owners,6)==2 && ToUInt16(owners,10)==1 && ToUInt16(owners,24)==2,"two distinct owners");
var shared=new BlackCrowRun(BlackCrowRun.Weekly,0,DateTimeOffset.UtcNow);
foreach(var p in members){
    p.BlackCrow=shared;
    await (Task)Invoke(game,"CrowRoomAsync",p,true);
    Check(PacketsFor(p,2003).Last().Length==5 && PacketsFor(p,2004).Last().Length==24,"invasion and APC layout sync");
    var mobs=Packets.BaseRoomMonsters(p.MapId);
    Check(mobs.Any(m=>m.Item2==109012126) && mobs.Any(m=>m.Item2!=109012126),"rescue trigger and enemy");
    p.KilledByMap[p.MapId]=mobs.Where(m=>m.Item2!=109012126).Select(m=>(uint)m.Item1).ToHashSet();
}
Check((bool)Invoke(game,"RoomClearedFor",a),"rescue trigger never blocks gate");
b.MapId++;
await (Task)Invoke(game,"CrowRoomAsync",a,false);
Check(PacketsFor(a,2005).Count==0,"stray member blocks rescue");
b.MapId=a.MapId;
b.PlayerDead=true;
await (Task)Invoke(game,"CrowRoomAsync",a,false);
await (Task)Invoke(game,"CrowRoomAsync",b,false);
Check(PacketsFor(a,2005).Count==1 && PacketsFor(b,2005).Count==1 && ToUInt16(PacketsFor(a,2005).Single(),4)==1,"one living rescuer, team notice");
b.PlayerDead=false;
foreach(var p in members)p.MapId=100001859;
await Op(b,1852,[]);
Check(PacketsFor(b,1852).Last()[0]==0,"non-owner denied");
await Op(a,1852,[]);
Check(PacketsFor(a,1852).Last()[0]==1 && PacketsFor(b,2005).Count==2,"Jenna valid target peer update");
await Op(a,1852,[]);
Check(PacketsFor(a,1852).Last()[0]==0,"APC repeat denied");
foreach(var p in members){
    p.MapId=100001864;p.KilledByMap[p.MapId]=Packets.BaseRoomMonsters(p.MapId).Select(m=>(uint)m.Item1).ToHashSet();
}
await Op(a,1853,[]);
await Op(a,1853,[]);
Check(PacketsFor(a,1853).Select(p=>p[0]).SequenceEqual(new byte[]{1,0}),"one cooldown reset");
Pass("Black Crow rescue, use limit, cooldown, reset, party broadcasts and detours");

// Persist a paid ticket and simulate a restart between mailbox and character writes.
var cat=MiangCatalog.Current;
MiangCatalog.CompassDef Target(long id)=>(MiangCatalog.CompassDef)Invoke(typeof(CharStore),"ReturnType",cat.FindCompass(id));
var normal=cat.FindCompass(490015182);
var damaged=Target(normal.ItemId);
Check(damaged!=null && damaged.Damaged && !damaged.Party && damaged.Floor==normal.Floor && Target(damaged.ItemId)==null,"same floor, non-recursive");
Check(Target(490016004)?.ItemId==490016481 && Target(490016481)==null,"trial conversion");
var paid=JadeInventory.ReadCompasses(payer.Selected).Single();
var key=Guid.NewGuid();
(CharRow[] Rows,uint ErrorCode) Admit(bool preview)=>
    ((CharRow[],uint))Invoke(store,"CommitMiangAdmission",new[]{ticket},paid,normal,DateTimeOffset.UtcNow,preview,key);
Check(Admit(true).ErrorCode==0 && store.FindCharacter(4)==ticket,"no claim before entry");
var admitted=Admit(false);
Check(admitted.ErrorCode==0 && admitted.Rows!=null,"accepted charge "+admitted.ErrorCode);
payer.Selected=admitted.Rows[0];
Check(JadeInventory.ReadCompasses(payer.Selected).Count==0 && Admit(false).Rows==null,"single debit");
var claim=JsonNode.Parse(payer.Selected.StateJson)["miang_open_return"];
var stats=claim["Stats"].Deserialize<byte[]>();
Check(stats.Length==12 && stats[8]>0 && claim["Owner"].GetValue<int>()==4,"persisted owner");
payer.Selected=(CharRow)Invoke(store,"WriteCompassClaim",payer.Selected,key,false,8);
stats[8]--;
var charged=File.ReadAllBytes("state/store.json");
async Task Recover(GameServer host,GameSession actor,Guid token)=>await (Task)Invoke(host,"RecoverCompassAsync",actor,token,null);
await Recover(game,payer,Guid.NewGuid());
Check(store.FindCharacter(4)==payer.Selected && payer.Selected.StateJson.Contains("miang_open_return"),"wrong run ignored");
var durable=new CharStore(cfg,log,root);
var restarted=Create(durable);
var reconnected=new GameSession{Authed=true,Selected=durable.FindCharacter(4),Account="sim4",Stream=new MemoryStream(),Phase="Town"};
Field<ConcurrentDictionary<int,GameSession>>(restarted,"_online")[4]=reconnected;
await Task.WhenAll(Recover(restarted,reconnected,Guid.Empty),Recover(restarted,reconnected,Guid.Empty));
JsonNode[] Mail()=>JsonNode.Parse(File.ReadAllText("state/mails.json")).AsArray().Where(x=>x["MiangReceipt"]?.ToString()==key.ToString("N")).ToArray();
Check(Mail().Length==1 && !durable.FindCharacter(4).StateJson.Contains("miang_open_return"),"one mail after concurrent retry");
var line=Mail().Single();
var attachment=line["Items"][0];
Check(line["ToCharId"].GetValue<int>()==4 && attachment["ItemId"].GetValue<int>()==damaged.ItemId && attachment["RawItem"].Deserialize<byte[]>()[128..140].SequenceEqual(stats),"remaining stats and correct recipient");
// The mailbox survived but the save before clearing the pending flag was restored.
File.WriteAllBytes("state/store.json",charged);
durable=new CharStore(cfg,log,root);restarted=Create(durable);reconnected.Selected=durable.FindCharacter(4);
Field<ConcurrentDictionary<int,GameSession>>(restarted,"_online")[4]=reconnected;
await Recover(restarted,reconnected,Guid.Empty);
Check(Mail().Length==1 && !durable.FindCharacter(4).StateJson.Contains("miang_open_return"),"restart receipt idempotence");
Check(durable.FindCharacter(2)==second && durable.FindCharacter(3)==partner,"unrelated characters unchanged");
Pass("Miang admission, remaining counters, trial, wrong run, concurrent recovery, restart dedup");

if(Environment.GetEnvironmentVariable("FRESHROOT_TEST_DB_PORT") is {Length:>0}){
    using var pg=new TestSupport.TestDatabase("nine");
    pg.Seed(main,partner,ticket);
    var live=pg.Open();
    Check(live.PostgresUp,"PG connection");
    using(var conn=new Npgsql.NpgsqlConnection(pg.Cfg.ConnectionString)){
        conn.Open();
        using var cmd=new Npgsql.NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,-18830,@b)",conn);
        cmd.Parameters.AddWithValue("a",main.AccountId);
        var temp=JsonNode.Parse(ledger);
        temp["Capsules"]=13;
        cmd.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(temp.ToJsonString()));
        Check(cmd.ExecuteNonQuery()==1,"PG test ledger");
    }
    object TrainPg(CharRow actor)=>Invoke(live,"AdventureAction",actor,(ushort)1802,Train(3,0,13),0L,false);
    var tasks=new[]{main,partner}.Select(p=>Task.Run(()=>TrainPg(p))).ToArray();
    var writes=await Task.WhenAll(tasks);
    Check(writes.Count(x=>Field<CharRow>(x,"Item1")!=null)==1,"one concurrent spender");
    var book=JsonSerializer.SerializeToNode(Invoke(pg.Open(),"AdventureSnapshot",main.AccountId));
    Check(book["Capsules"].GetValue<int>()==0 && book["Points"][3].GetValue<int>()==200,"PG atomic debit and bonus");
    var actual=live.FindCharacter(1);
    CharRow UpgradePg()=>(CharRow)Invoke(live,"WorkshopRune",actual,(ushort)1819,up,null);
    var concurrent=await Task.WhenAll(Task.Run(UpgradePg),Task.Run(UpgradePg));
    Check(concurrent.Count(x=>x!=null)==1,"PG one of two concurrent upgrades");
    var saved=pg.Open().FindCharacter(1);
    Check(CharStore.GetTalismanItems(saved).Single(x=>x.Slot==2).Item==100401044 &&
        CharStore.GetInventory(saved).Single(x=>x.ItemId==10317419).Count==100,"PG materials");
    var pgKey=Guid.NewGuid();
    var result=((CharRow[] Rows,uint ErrorCode))Invoke(live,"CommitMiangAdmission",new[]{live.FindCharacter(4)},paid,normal,DateTimeOffset.UtcNow,false,pgKey);
    Check(result.ErrorCode==0 && pg.Open().FindCharacter(4).StateJson.Contains(pgKey.ToString()),"PG ticket claim and debit");
    Check(Invoke(live,"WriteCompassClaim",live.FindCharacter(4),pgKey,true,-1)!=null &&
        !pg.Open().FindCharacter(4).StateJson.Contains("miang_open_return"),"PG clear cancels claim");
    Pass("PostgreSQL concurrent capsule spend, rune upgrade, ticket commit and clear");
}
if(Environment.GetEnvironmentVariable("NINE_SNAPSHOT") is {Length:>0} snapshot){
    string other=Path.Combine(root,"readonly-test");Directory.CreateDirectory(Path.Combine(other,"state"));
    var file=Path.Combine(other,"state/store.json");
    byte[] raw=File.ReadAllBytes(snapshot);
    File.WriteAllBytes(file,raw);
    var checkStore=new CharStore(cfg,log,other);
    var roster=JsonNode.Parse(raw)["Characters"].Deserialize<CharRow[]>();
    foreach(var character in roster){
        var restored=checkStore.FindCharacter(character.Id);
        Check(restored==character && CharStore.GetEquipment(restored).SequenceEqual(CharStore.GetEquipment(character)) &&
              CharStore.GetInventory(restored).SequenceEqual(CharStore.GetInventory(character)),"legacy save read");
    }
    Check(raw.SequenceEqual(File.ReadAllBytes(file)),"save unchanged on open");
    Pass("read-only legacy load characters="+roster.Length);
}
Console.WriteLine("PASS total "+count);
