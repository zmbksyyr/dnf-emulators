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
var root=Directory.CreateTempSubdirectory("multiplayer-third-").FullName;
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
var encoding=Encoding.GetEncoding(54936);
foreach(bool database in args.Contains("--file-only") ? new[]{false} : new[]{false,true})
{
    Console.WriteLine(database?"PostgreSQL":"file");
    using var pg=database?new TestSupport.TestDatabase("third"):null;
    var provider=pg?.Cfg??cfg;
    var home=pg?.Root??root;
    var logger=pg?.Log??log;

    int Slot(int item)=>((ValueTuple<int,int>)Invoke(typeof(CharStore),"CategoryRange",(long)item)).Item1;
CharRow Player(int id)
{
    bool novice=id is >=4 and <=7;
    int level=id==5?70:novice?69:100;
    byte grow=novice?(byte)17:(byte)49;
    var node=JsonNode.Parse(CharStore.NewState(0,level,grow)).AsObject();
    node["gold"]=30000000;
    node["tutorial_finished"]=true;
    node["completed_quests"]=new JsonArray(6170,12408,3280);
    node["preserve"]=new JsonObject{["legacy"]="kept"};
    node["fatigue"]=id==8?3:156;
    if(id==4)
    {
        node["skill_tree_expanded"]=true;
        node["skill_tree_active"]=1;
        node["skill_tree_inactive"]=node["skills"].DeepClone();
        node["skill_tree_inactive_sp_spent"]=31;
        node["sp_spent"]=37;
    }
    if(id==6)node["skill_switch"]=new JsonObject{["skill"]=123};
    if(id==7)node["grow_type"]=33;
    var bag=new List<int[]>();
    void Add(int item,int n=1)
    {
        int slot=Slot(item);
        while(bag.Any(b=>b[0]==slot))slot++;
        bag.Add([slot,item,n]);
    }
    if(id==1)Add(10307551);
    if(id==25)Add(490710472);
    if(id is 9 or 10 or 11 or 12)
    {
        Add(10093452,2);Add(10093343);
        for(int i=0;i<9;i++)Add(10092904+i);
        for(int i=0;i<(id==10?2:27);i++)Add(10092857+i);
        if(id==11)node["sort_lock"]=new JsonObject{[bag.First(b=>b[1]==10092857)[0].ToString()]=1};
        if(id==12)for(int i=9;i<=64;i++)bag.Add([i,400170163,1]);
    }
    if(id==13)node["ruby_floors_03"]=new JsonObject{["week"]="2000-01-01",["cleared"]=60};
    if(id==14)node["hope_day"]=Invoke(typeof(CharStore),"DungeonCountsDay",DateTimeOffset.UtcNow).ToString();
    if(id==14)node["hope_daily"]=6;
    if(id==22)
    {
        for(int i=9;i<=64;i++)bag.Add([i,400170163,1]);
        for(int i=65;i<=120;i++)bag.Add([i,490021205,1]);
        for(int i=121;i<=176;i++)bag.Add([i,10158700,1]);
    }
    if(id==23)
    {
        node["hope_week"]=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow);
        node["hope_weekly"]=30;
    }
    node["inventory"]=JsonSerializer.SerializeToNode(bag);
    string account=id is >=15 and <=21?"six":id is 13 or 22?"team":"sim"+id;
    return Row(id) with{AccountId=account,Level=level,Slot=id is >=15 and <=21?id-15:id==22?1:0,StateJson=node.ToJsonString()};
}
var initial=Enumerable.Range(1,25).Select(Player).ToArray();
var prior=Enumerable.Range(31,5).Select(i=>new{Character=i,Floor=5,Item=10312271}).ToArray();
var ledger=JsonSerializer.Serialize(new{Ruby=new{Week=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow),Earned=prior,Taken=Array.Empty<int>(),Appear=10000}});
if(database)
{
    pg.Seed(initial);
    using var sql=new Npgsql.NpgsqlConnection(pg.Cfg.ConnectionString);
    sql.Open();
    using var cmd=new Npgsql.NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES('team',-18830,@b)",sql);
    cmd.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(ledger));
    Check(cmd.ExecuteNonQuery()==1,"PG ledger");
}
else File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=initial,NextCharId=26,AdventureLedgers=new{team=ledger}}));
CharStore Open()=>new CharStore(provider,logger,home);
    var db=Open();
    Check(db.PostgresUp==database,"storage mode");
    db.SetAdventureGroup("team","group");
    var table=ChannelTable.Load(channel,logger);
    var game=new GameServer(provider,db,logger,table:table);
    var live=Field<ConcurrentDictionary<int,GameSession>>(game,"_online");
    GameSession Login(int id){
        var row=db.FindCharacter(id);
        return live[id]=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Town=6,Area=1,Stream=new MemoryStream()};
    }
    ushort tick=0;
    List<byte[]> Frames(GameSession who,int op,byte cls=0){
        var data=((MemoryStream)who.Stream).ToArray();var list=new List<byte[]>();
        for(int i=0;i<data.Length;){
            int end=i+ToInt32(data,i+3);
            if(end<i+16||end>data.Length)throw new Exception("wire size");
            if(data[i]==cls&&ToUInt16(data,i+1)==op)list.Add(data[(i+16)..end]);
            i=end;
        }
        return list;
    }
    void Clear(){foreach(var p in live.Values){p.Stream.SetLength(0);p.Stream.Position=0;}}
    async Task Op(GameSession who,ushort cmd,byte[] body,ushort? seq=null){
        Clear();
        Set(who,"EpicSequence",seq??++tick);
        await (Task)Invoke(game,"DispatchAsync",who.Stream,who,"isolated",cmd,body);
        if(cmd!=39)Check(who.Selected==db.FindCharacter(who.Selected.Id),"session consistent "+cmd);
    }
    bool Ack(GameSession who,ushort op,bool ok=true)=>Frames(who,op,1) is [var reply] && reply.Length>0 && reply[0]==(ok?1:0);
    long Qty(GameSession who,int item)=>CharStore.GetInventory(db.FindCharacter(who.Selected.Id)).Where(x=>x.ItemId==item).Sum(x=>x.Count);
    async Task Deny(GameSession who,ushort op,byte[] body,ushort? seq=null){
        var old=db.FindCharacter(who.Selected.Id);
        await Op(who,op,body,seq);
        Check(Ack(who,op,false) && old==db.FindCharacter(old.Id),"deny without mutation "+op);
    }
Type Internal(string name)=>typeof(GameServer).Assembly.GetType("FreshRoot."+name,true);
T Prop<T>(object o,string key)=>(T)o.GetType().GetProperty(key,flags).GetValue(o);
SirocoQuestChain.Layout Route(GameSession p)=>Field<SirocoQuestChain.Layout>(p,"ActiveDungeonRoute");
byte[] Enter(int id)=>[..I(id),2,..new byte[20]];
byte[] Move(int x,int y)=>[(byte)x,(byte)y,..new byte[62]];
byte[] Death(int actor)=>[..I(actor),..new byte[66]];
byte[] Use(GameSession p,int item)=>[..U(CharStore.GetInventory(p.Selected).First(z=>z.ItemId==item).Slot),0,..I(1),..I(item),..I(0)];
byte[] Change(int branch)=>[..new byte[13],(byte)branch,0];
async Task Load(GameSession p){
    await Op(p,37,[]);
    Check(p.Phase=="Dungeon" && Ack(p,37),"load "+p.DungeonId+" / "+p.MapId);
}
async Task Exit(GameSession p){
    await Op(p,42,[]);
    Check(p.Phase=="Town" && Route(p)==null && p.DungeonId==0,"exit");
}
async Task Restore(GameSession p)=>await (Task)Invoke(game,"RestoreThirdAsync",p.Stream,p);
var untouched=db.FindCharacter(3);
var low=Login(4);
var original=low.Selected;
await Op(low,16,[..I(7142),0]);
Check(Ack(low,16) && low.MapId==76032,"preview room");
await Load(low);
await Deny(low,777,Change(2));
await Op(low,39,Death(402));await Op(low,46,[]);
await Exit(low);
Check(original==db.FindCharacter(4),"preview read-only");
await Deny(Login(5),777,Change(2));
await Deny(Login(6),777,Change(2));
await Deny(Login(7),777,Change(2));
await Deny(low,777,Change(1));await Deny(low,777,Change(7));
await Op(low,777,Change(2),60000);
Check(Ack(low,777) && CharStore.GetGrowType(low.Selected)==18 && CharStore.GetGold(low.Selected)==30000000,"career free, awakening retained");
Check(CharStore.GetActiveSkillTree(low.Selected)==1 && CharStore.GetSpSpent(low.Selected)==0 &&
    CharStore.GetInactiveSpSpent(low.Selected)==0 && CharStore.GetSkills(low.Selected).Keys.Order().SequenceEqual(CharStore.GetInactiveSkillTree(low.Selected).Keys.Order()),"both trees");
await Deny(low,777,Change(1),60000);
await Op(low,777,Change(1));
Check(Ack(low,777) && CharStore.GetGold(low.Selected)==30000000-100113 && CharStore.GetGrowType(low.Selected)==17,"career paid");
Pass("career preview isolation, awakening, locks, two skill trees, cost and replay");
var land=Login(9);
byte[] Assembly(GameSession p,int item)=>[..I(CharStore.GetInventory(p.Selected).First(x=>x.ItemId==item).Slot),0,1,0,0,1];
foreach(int bad in new[]{10,11,12}){
    var p=Login(bad);
    await Deny(p,25,Assembly(p,10092904));
}
int[] products=[100300097,100321882,100312032,100300098,100321883,100312033,100300099,100321884,100312034];
for(int i=0;i<9;i++){
    await Op(land,25,Assembly(land,10092904+i));
    Check(Ack(land,25) && Qty(land,products[i])==1 && Qty(land,10092904+i)==0,"drawing "+i);
}
Check(Enumerable.Range(10092857,27).All(n=>Qty(land,n)==0),"27 parts");
Pass("9 crystal recipes, missing/locked/full inventory");
await Deny(land,16,Enter(4000));
land.Town=40;land.Area=0;
await Op(land,16,Enter(4000));
Check(Ack(land,16) && land.MapId==11200 && Route(land).Rooms.Length==86,"island start");
await Load(land);
await Deny(land,45,Move(7,0));
await Op(land,39,Death(804));
Check(land.RoomKills.Contains(804),"island monster");
await Op(land,39,Death(804));
Check(Frames(land,38).Count==0,"duplicate monster");
await Op(land,45,Move(7,9));await Load(land);
Check(land.MapId==11214,"island shortcut");
var chest=Death(37224);chest[4]=chest[5]=255;chest[37]=1;
var island=Field<object>(land,"Land");
await Op(land,39,chest);
Check(!land.Selected.StateJson.Contains("11214-37224-0"),"no key no payment");
await Op(land,39,Death(975));
Check(!land.RoomKills.Contains(975),"friendly actor");
foreach(int actor in new[]{976,977,978})await Op(land,39,Death(actor));
Check(Prop<int>(island,"Keys")==2,"rescue keys");
await Op(land,39,chest);
Check(Prop<int>(island,"Keys")==1,"one key paid");
Check(land.Selected.StateJson.Contains("11214-37224-0"),"island chest credited");
var paid=land.Selected;
await Op(land,39,chest);Check(land.Selected==paid,"same chest cannot reopen");
var capsules=Qty(land,10093343);
await Op(land,44,Use(land,10093343));
Check(Ack(land,44) && Qty(land,10093343)==capsules,"hold warp cost");
var dest=Route(land).Rooms.Single(z=>z.Id==38039);
await Op(land,45,Move(dest.X,dest.Y));
Check(Ack(land,45) && Qty(land,10093343)==capsules-1 && land.MapId==dest.Id,"commit warp");
await Load(land);
var trip=Field<object>(land,"Land");
byte[] hunt=[0,0,..I(59822),..I(88),..I(37246),..I(0),1];
await Deny(land,520,hunt);
Set(trip,"start",Environment.TickCount64-121000);
await Op(land,520,hunt);
Check(Ack(land,520) && Prop<bool>(trip,"ChaserPresent"),"night hunter");
await Op(land,39,Death(8000));await Op(land,39,Death(8000));
Check(Prop<int>(trip,"Keys")==9 && !Prop<bool>(trip,"ChaserPresent"),"hunter keys once");
Set(trip,"start",Environment.TickCount64-1800001);
await Op(land,46,[]);
Check(land.SettlementPublished && Frames(land,34).Count==1,"30-minute expiry");
await Op(land,72,[1,2]);Check(Ack(land,72) && land.Phase=="Town","land exit choice");
await Deny(land,16,Enter(4000));
await Op(land,44,Use(land,10093452));Check(Ack(land,44) && Qty(land,10093452)==1,"ticket");
await Deny(land,44,Use(land,10093452));
await Op(land,16,Enter(4000));await Load(land);await Exit(land);
await Deny(land,16,Enter(4000));
var full=Login(22);full.Town=40;full.Area=0;
await Op(full,16,Enter(4000));await Load(full);
await Op(full,45,Move(7,9));await Load(full);
foreach(int actor in new[]{976,977,978})await Op(full,39,Death(actor));
await Op(full,39,chest);
await Op(full,39,chest);
Check(MailCount(22)==1 && !full.Selected.StateJson.Contains("lost_land_chest_mail"),"full bag chest by mail once");
await Exit(full);await Restore(full);
Check(MailCount(22)==1,"no mail repeat after exit");
Pass("island entry, time, sealed tower, keys, night hunter, warp, full bag, duplicate kills and ticket");

var hub=Field<PartyHub>(game,"_parties");
void Pair(GameSession a,GameSession b)
{
    a.PartyId=hub.Join(0,a.Account,(uint)a.Selected.Id).PartyId;
    b.PartyId=hub.Join(a.PartyId,b.Account,(uint)b.Selected.Id).PartyId;
}
var leader=Login(1);var mate=Login(2);var exhausted=Login(8);
leader.Town=54;leader.Area=4;
await Op(leader,15,I(0));
Check(Frames(leader,537).Any(r=>r.SequenceEqual(new byte[]{75,33,0,0,6,30})),"C15 hope counts");
var preview=db.FindCharacter(1);
await Op(leader,1590,[]);
Check(Frames(leader,1590,1).Single().SequenceEqual(new byte[]{1,0,0,0,0}) && preview==db.FindCharacter(1),"hope preview no cost");
await Deny(leader,1590,[1]);
await Op(leader,15,I(0));
leader.Town=6;leader.Area=1;
Pass("C15 C1590 C15 no double spend");
Pair(leader,exhausted);
await Deny(leader,16,Enter(8523));
Check(exhausted.Selected==db.FindCharacter(8) && !leader.Selected.StateJson.Contains("hope_admission"),"party validation rollback");
await Deny(Login(14),16,Enter(8523));await Deny(Login(23),16,Enter(8523));
Pair(leader,mate);
await Deny(mate,16,Enter(8523));
await Op(leader,16,Enter(8523));
Check(Ack(leader,16) && Ack(mate,16) && Frames(leader,29).Single().SequenceEqual(Frames(mate,29).Single()),"shared N29");
await Load(leader);await Load(mate);
await Deny(leader,45,Move(0,0));
await Op(mate,39,Death(1));
Check(leader.RoomKills.Count==0,"unknown actor");
var hopeCells=(System.Collections.IDictionary)Internal("OperationHope").GetField("Cells",flags).GetValue(null);
byte[] CombatDeath(int actor,int size){
    var data=new byte[size];I(actor).CopyTo(data,0);data[4]=1;data[37]=1;
    return data;
}
var solo=Login(24);var opener=Login(25);
await Op(solo,16,Enter(8523));await Load(solo);
Check(solo.MapId==550040,"Hope solo start");
var objDeath=CombatDeath(402,88);objDeath[4]=objDeath[5]=255;
await Op(solo,39,objDeath);
Check(solo.RoomKills.Count==0 && Frames(solo,38).Count==0,"object report cannot kill monster");
foreach(int actor in new[]{403,404,402,407,405,408,406,410,409,411}){
    var report=CombatDeath(actor,88);
    await Op(solo,39,report);
    Check(ToUInt16(Frames(solo,38).Single())==actor,"V34 death confirmation");
    var ground=solo.GroundDrops.Count;var kills=solo.RoomKills.Count;
    await Op(solo,39,report,tick);
    Check(Frames(solo,38).Single().Length==9 && ground==solo.GroundDrops.Count && kills==solo.RoomKills.Count,"retry confirmation without duplicate rewards");
}
await Deny(solo,45,Move(0,0));
for(int a=412;a<402+Prop<int[]>(hopeCells[solo.MapId],"Monsters").Length;a++)await Op(solo,39,CombatDeath(a,74));
await Op(solo,45,Move(0,0));Check(Ack(solo,45),"solo second room");await Load(solo);
await Exit(solo);
int giftSlot=CharStore.GetInventory(opener.Selected).Single(x=>x.ItemId==490710472).Slot;
await Op(opener,160,[..U(giftSlot),..I(1),0,0,..I(400990653),0,0]);
Check(Ack(opener,160) && Qty(opener,490710472)==0 && Frames(opener,13).Any(p=>p.Length==156 && p[0]==7),"peer opens pet box after Hope exit");
Pass("Hope solo V34 C39, replay, move, exit and other player's pet box");
(byte X,byte Y)[] route=[(0,0),(1,1),(1,0),(3,1),(3,0),(6,0),(7,0)];
for(int i=0;i<=route.Length;i++)
{
    int n=Prop<int[]>(hopeCells[leader.MapId],"Monsters").Length;
    for(int j=0;j<n;j++)await Op(j%2==0?leader:mate,39,j%2==0?CombatDeath(402+j,88):Death(402+j));
    Check(leader.RoomKills.SetEquals(mate.RoomKills) && leader.RoomKills.Count==n,"mirrored kills "+i);
    if(i==route.Length)break;
    var move=Move(route[i].X,route[i].Y);
    if(i==0)
    {
        await Deny(mate,45,move);
        live.TryRemove(2,out _);
        await Deny(leader,45,move);
        live[2]=mate;
        var originalMate=mate.Selected;
        mate.Selected=mate.Selected with {StateJson=mate.Selected.StateJson+" "};
        await Deny(leader,45,move);
        mate.Selected=originalMate;
        Check(CharStore.GetFatigue(db.FindCharacter(1))==156,"stale peer rollback");
    }
    await Op(leader,45,move);
    Check(Ack(leader,45) && Ack(mate,45) && leader.MapId==mate.MapId && Frames(leader,29).Single().SequenceEqual(Frames(mate,29).Single()),"move both "+i);
    await Load(leader);await Load(mate);
}
Check(new[]{leader,mate}.All(p=>p.SettlementStarted && CharStore.GetFatigue(p.Selected)==140 && p.Selected.StateJson.Contains("pending_hope_card")),"hope 4 charges + durable flip");
await Op(leader,46,[]);Check(Frames(leader,35).Count==1,"native result");
await Op(leader,70,[]);await Op(leader,71,[0]);
Check(Ack(leader,71) && Qty(leader,10307917) is 130 or 140 or 200,"free card");
var once=leader.Selected;
await Op(leader,71,[0]);await Op(leader,46,[]);
Check(leader.Selected==once && !once.StateJson.Contains("pending_hope_card"),"no duplicate");
await Op(leader,72,[1,2]);
Check(leader.Phase=="Town" && Ack(leader,72),"leader returns first");
await Op(mate,46,[]);
Check(Frames(mate,35).Count==1,"reward survives leader leaving");
mate=Login(2);
await Restore(mate);var recovered=mate.Selected;
await Restore(mate);
Check(mate.Selected==recovered && Qty(mate,10307917) is 130 or 140 or 200,"resume once");
var ticket=CharStore.GetInventory(leader.Selected).Single(i=>i.ItemId==10307551);
await Op(leader,507,[..U(ticket.Slot),0,..I(0),..I(9),..I(0),..I(0)]);
Check(Ack(leader,507) && Qty(leader,10307551)==0 && JsonNode.Parse(leader.Selected.StateJson)["hope_daily"].GetValue<int>()==0,"restore ticket");
Pass("Hope shared entry, rollback, mirrored kills, room costs, card, reconnect and ticket");

GameSession Tower(int id){
    var p=Login(id);p.Town=38;p.Area=5;return p;
}
var tower=Tower(15);
await Op(tower,16,Enter(100002473));
Check(Ack(tower,16) && Frames(tower,2052).Single().Length==243 && tower.MapId==100003239,"grave gate");
await Load(tower);
await Deny(tower,45,Move(0,0));
for(int i=1;i<=100;i++)
{
    var here=Route(tower).Rooms[tower.Room];
    await Op(tower,45,Move(0,here.Y-1));
    Check(Ack(tower,45) && Frames(tower,29).Count==1,"grave advance "+i);
    await Load(tower);
    if(i==1){
        await Op(tower,39,Death(401));
        Check(Frames(tower,2053).Count==0,"invalid floor actor");
        await Deny(tower,45,Move(0,9));
    }
    await Op(tower,39,Death(402+i));
    Check(Frames(tower,2053).Count==1,"grave kill "+i);
    await Op(tower,39,Death(402+i));
    Check(Frames(tower,2053).Count==0,"one stage payment "+i);
}
Check(tower.MapId==100003254,"summit");
await Op(tower,1893,new byte[13]);
Check(Ack(tower,1893),"floor payout");
int MailCount(int actor){
    var path=Path.Combine(home,"state","mails.json");
    if(!File.Exists(path))return 0;
    return JsonNode.Parse(File.ReadAllText(path)).AsArray().Count(m=>m["ToCharId"].GetValue<int>()==actor && m["DungeonReceipt"]!=null);
}
Check(MailCount(15)==1,"single payout");
await Op(tower,1893,new byte[13]);await Exit(tower);
Check(MailCount(15)==1,"no repeated mail");
var retry=Tower(16);
await Op(retry,16,Enter(100002473));await Load(retry);
await Op(retry,45,Move(0,10));await Load(retry);
await Op(retry,39,Death(403));
Check(Frames(retry,2053).Count==1,"pending payout");
var account=Prop<object>(Invoke(db,"GraveRead","six"),"Grave");
Check(Prop<int>(account,"Total")<=1500,"weekly coin cap");
var due=(System.Collections.IDictionary)Prop<object>(account,"Due");
retry=Tower(16);await Restore(retry);await Restore(retry);
Check(MailCount(16)==(due.Contains(16)?1:0),"reconnect payout exactly once");
for(int id=17;id<=20;id++)
{
    var p=Tower(id);await Op(p,16,Enter(100002473));Check(Ack(p,16),"seat "+id);
    if(id==17){
        await Load(p);await Op(p,45,Move(0,10));await Load(p);
        Set(Field<object>(p,"Grave"),"<Deadline>k__BackingField",Environment.TickCount64-1);
        await Op(p,39,Death(403));Check(Frames(p,2053).Count==0,"timeout");
    }
    await Exit(p);
}
await Deny(Tower(21),16,Enter(100002473));
var mailRetry=Tower(8);
await Op(mailRetry,16,Enter(100002473));await Load(mailRetry);
await Op(mailRetry,45,Move(0,10));await Load(mailRetry);
await Op(mailRetry,39,Death(403));
Check(MailCount(8)==0,"pending until reconnect");
mailRetry=Tower(8);await Restore(mailRetry);
Check(MailCount(8)==1,"delivered after disconnect");
await Restore(mailRetry);
Check(MailCount(8)==1,"reconnect cannot re-deliver");
Pass("Grave 100 floors, timeout, six seats, mail, cap and replay");

var ruby=Login(13);
await Deny(ruby,16,Enter(9700));
ruby.Town=42;ruby.Area=0;
await Deny(ruby,16,Enter(9702));await Deny(ruby,16,Enter(100000640));
var rubyType=Internal("RubyFloor03");
object Floor()=>Invoke(rubyType,"Find",ruby);
async Task Climb()
{
    var route=Route(ruby);
    var run=Floor();
    var actors=Field<System.Collections.IDictionary>(run,"Actors");
    var doors=Field<Dictionary<uint,int>>(run,"Doors");
    await Load(ruby);
    var queue=new Queue<uint>();queue.Enqueue(route.First);
    var paths=new Dictionary<uint,List<SirocoQuestChain.Room>>{[route.First]=[route.Rooms.Single(r=>r.Id==route.First)]};
    while(queue.TryDequeue(out uint at))
    {
        var here=paths[at][^1];
        foreach(var cell in route.Rooms)
        {
            int dir=(cell.X-here.X,cell.Y-here.Y) switch{(1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0};
            int opp=(dir>>2)|((dir&3)<<2);
            if(paths.ContainsKey(cell.Id) || (doors[at]&dir)==0 || (doors[cell.Id]&opp)==0)continue;
            paths[cell.Id]=[..paths[at],cell];
            queue.Enqueue(cell.Id);
        }
    }
    Check(paths.ContainsKey(route.Boss),"boss reachable "+route.Dungeon);
    foreach(var step in paths[route.Boss])
    {
        if(step.Id!=ruby.MapId){
            await Op(ruby,45,Move(step.X,step.Y));Check(Ack(ruby,45),"ruby room "+step.Id);
            await Load(ruby);
        }
        foreach(var actor in (ValueTuple<ushort,uint,byte,byte,byte,byte>[])actors[step.Id])
            await Op(ruby,39,Death(actor.Item1));
    }
    Check(ruby.SettlementStarted && ruby.Op31Sent,"ruby floor clear "+ruby.DungeonId);
    await Op(ruby,46,[]);
    Check(ruby.SettlementPublished && Frames(ruby,1738).Count==1,"ruby settlement");
    await Op(ruby,46,[]);
    Check(Frames(ruby,34).Count==0,"only one result");
}
await Op(ruby,16,Enter(9700));
Check(Ack(ruby,16) && ruby.DungeonId==9700,"weekly reset");
bool tomb=false;
for(int i=1;i<=60;i++)
{
    Check(ruby.DungeonId==(i<=50?9699+i:100000579+i),"floor "+i);
    await Climb();
    uint portal=Prop<uint>(Floor(),"Portal");
    if(portal!=0 && !tomb){
        tomb=true;
        var before=CharStore.GetFatigue(ruby.Selected);
        await Op(ruby,16,Enter((int)portal));
        Check(Ack(ruby,16) && CharStore.GetFatigue(ruby.Selected)==before-3,"portal linked");
        await Climb();
        byte[] mix=[..I(3),..I(0),..I(1),..I(2),..I(-1),..I(-1)];
        await Op(ruby,1875,mix);
        Check(Ack(ruby,1875),"tomb mix");
        await Deny(ruby,1875,mix);
    }
    if(i==60)break;
    int next=i<50?9700+i:100000580+i;
    if(portal==0)await Op(ruby,72,[1,0]);else await Op(ruby,16,Enter(next));
    Check(Ack(ruby,16),"next floor "+next);
}
Check(tomb && CharStore.GetFatigue(ruby.Selected)==33,"60 floors plus tomb cost");
await Exit(ruby);
await Deny(ruby,16,Enter(9700));
await Restore(ruby);
byte[] selection=[..I(0),..I(1),..I(2),..I(3),..I(4)];
full.Town=42;full.Area=0;
await Restore(full);
await Deny(full,1719,selection);
Check(Prop<int>(Invoke(db,"RubyOfferFor03",ruby.Selected),"Remaining")==5,"full bag preserves account prizes");
await Deny(ruby,1719,[..I(0),..I(0),..I(-1),..I(-1),..I(-1)]);
await Op(ruby,1719,selection);
Check(Ack(ruby,1719) && CharStore.GetInventory(ruby.Selected).Sum(v=>v.Count)==5,"five boxes");
await Deny(ruby,1719,selection);
var reopened=Open();
Check(Prop<int>(Invoke(reopened,"RubyOfferFor03",reopened.FindCharacter(13)),"Remaining")==0,"persisted selection");
Check(reopened.FindCharacter(3)==untouched,"unrelated character unchanged");
foreach(var row in initial)Check(JsonNode.Parse(reopened.FindCharacter(row.Id).StateJson)["preserve"]["legacy"].GetValue<string>()=="kept","legacy field");
Pass("Ruby all 60 floors, hidden tomb, one mix, 5 boxes, weekly reset, reload and unrelated saves");

}
if(Environment.GetEnvironmentVariable("THIRD_SNAPSHOT") is {Length:>0} snapshot)
{
    string folder=Path.Combine(root,"old");
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    string file=Path.Combine(folder,"state/store.json");
    var bytes=File.ReadAllBytes(snapshot);File.WriteAllBytes(file,bytes);
    var old=new CharStore(cfg,log,folder);
    var roster=JsonNode.Parse(bytes)["Characters"].Deserialize<CharRow[]>();
    foreach(var item in roster){
        Check(old.FindCharacter(item.Id)==item,"old character");
        Check((int)Invoke(typeof(CharStore),"CareerChangeCount",item)>=0,"legacy career count");
_ = Invoke(typeof(CharStore),"HopeSpent",item,DateTimeOffset.UtcNow);
_ = Invoke(old,"RubyOfferFor03",item);
Check(old.FindCharacter(item.Id)==item,"unchanged on read");
    }
    Check(File.ReadAllBytes(file).SequenceEqual(bytes),"file unchanged");
    Pass("read-only existing snapshots characters="+roster.Length);
}
Console.WriteLine("PASS total "+count);
