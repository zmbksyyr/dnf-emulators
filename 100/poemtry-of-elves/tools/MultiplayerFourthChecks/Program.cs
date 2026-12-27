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
var root=Directory.CreateTempSubdirectory("multiplayer-fourth-").FullName;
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
foreach(bool database in new[]{false,true})
{
    Console.WriteLine(database?"PostgreSQL":"file");
    using var pg=database?new TestSupport.TestDatabase("fourth"):null;
    var provider=pg?.Cfg??cfg;
    var home=pg?.Root??root;
    var logger=pg?.Log??log;

    int Slot(int item)=>((ValueTuple<int,int>)Invoke(typeof(CharStore),"CategoryRange",(long)item)).Item1;
CharRow Player(int id)
{

    var node=JsonNode.Parse(CharStore.NewState(0,100,49)).AsObject();
    node["gold"]=id==8?100:150000000;
    node["completed_quests"]=id==9?new JsonArray(6170):new JsonArray(8751,6170);
    node["preserve"]=new JsonObject{["legacy"]="kept"};
    node["fatigue"]=id==7?0:156;
    node["tutorial_finished"]=true;
    var bag=new List<int[]>();
    void Add(int item,int n=1)
    {
        int slot=Slot(item);
        while(bag.Any(b=>b[0]==slot))slot++;
        bag.Add([slot,item,n]);
    }
    if(id==4)
    {
        int first=AwakeningProfiles.Get(0,1,3).Selectable[0];
        node["skills"]=JsonSerializer.SerializeToNode(new int[][]{[first,1,0]});
        node["accepted_quests"]=new JsonArray(6532,6597);
        bag.Add([367,3037,10000]);
    }
    if(id==5)
    {
        Add(10316033);for(int i=490019290;i<=490019296;i++)Add(i);
        Add(490019299,9);Add(490019636,2);
    }
    node["inventory"]=JsonSerializer.SerializeToNode(bag);
    return Row(id) with{AccountId=id>=20?"team":id==5?"maker":"sim"+id,Slot=id>=20?id-20:0,StateJson=node.ToJsonString()};
}
var initial=Enumerable.Range(1,23).Select(Player).ToArray();
var ledger=JsonSerializer.Serialize(new{Expedition=new{Level=50,Book=new{Groups=Enumerable.Range(1,8).Concat([21,22]).ToDictionary(n=>n,n=>10)}}});
if(database)
{
    pg.Seed(initial);
    using var sql=new Npgsql.NpgsqlConnection(pg.Cfg.ConnectionString);
    sql.Open();
    using var cmd=new Npgsql.NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES('maker',-18830,@b)",sql);
    cmd.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(ledger));
    Check(cmd.ExecuteNonQuery()==1,"PG ledger");
}
else File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=initial,NextCharId=24,AdventureLedgers=new{maker=ledger}}));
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
async Task Load(GameSession p){
    await Op(p,37,[]);
    Check(p.Phase=="Dungeon" && Ack(p,37),"load "+p.DungeonId+" / "+p.MapId);
}
async Task Exit(GameSession p){
    await Op(p,42,[]);
    Check(p.Phase=="Town" && Route(p)==null && p.DungeonId==0,"exit");
}
async Task Restore(GameSession p)=>await (Task)Invoke(game,"RestoreFourthAsync",p.Stream,p);
var untouched=db.FindCharacter(3);
var hub=Field<PartyHub>(game,"_parties");
void Pair(GameSession a,GameSession b)
{
    a.PartyId=hub.Join(0,a.Account,(uint)a.Selected.Id).PartyId;
    b.PartyId=hub.Join(a.PartyId,b.Account,(uint)b.Selected.Id).PartyId;
}

Task Call(string name,params object[] args)=>(Task)Invoke(game,name,args);
var endpoint=table.Endpoints.Single(e=>e.Def.Group==117);
Check(table.GroupOrder.Contains(117u) && endpoint.Def.Dungeon=="[ilrustrea]" &&
    table.Endpoints.Any(e=>e.Def.Group==108 && e.Port!=endpoint.Port) && table.ScriptText.Contains("400001053"),"independent channel");
GameSession Sail(int id)
{
    var p=Login(id);p.GamePort=endpoint.Port;p.Town=47;p.Area=2;
    return p;
}
var guest=Login(6);
await Deny(guest,16,Enter(400001053));
await Deny(guest,1858,I(1));
await Deny(guest,36,[..I(47),2,..I(0)]);
await Deny(Sail(9),1858,I(1));
Set(game,"_expeditionOpened",Environment.TickCount64-1000000);
var a=Sail(1);var b=Sail(2);var spectator=Sail(10);
await Restore(a);await Restore(b);await Restore(spectator);
Check(Frames(a,2013).Count==1 && Frames(a,2015).Single().Length==105 && Frames(a,2013).Single().SequenceEqual(Frames(b,2013).Single()),"field sync");
var field=Invoke(game,"FieldFor",a,2u);
int spot=Enumerable.Range(0,128).First(i=>Invoke(field,"Pick",i) is {} pick && Prop<int>(Prop<object>(pick,"Group"),"Id")==210);
int experience=Prop<int>(Prop<object>(Invoke(field,"Pick",spot),"Group"),"Experience");
var tired=Sail(7);var temp=Sail(11);await Restore(tired);await Restore(temp);Pair(temp,tired);
await Deny(temp,1858,I(spot));Check(CharStore.GetFatigue(temp.Selected)==156 && Invoke(field,"Pick",spot)!=null,"all or none");
Pair(a,b);
await Deny(b,1858,I(spot));
await Op(a,1858,I(spot));
Check(Ack(a,1858)&&Ack(b,1858)&&a.MapId==b.MapId&&a.DungeonId==400001053 && Invoke(field,"Pick",spot)==null,"party enters");
Check(Frames(spectator,2013).Count>=1 && Frames(a,29).Single().SequenceEqual(Frames(b,29).Single()),"reservation broadcast");
Check(CharStore.GetFatigue(a.Selected)==152 && CharStore.GetFatigue(b.Selected)==152,"one payment");
await Deny(spectator,1858,I(spot));
await Load(a);await Load(b);
await Deny(b,45,Move(1,0));
await Op(a,45,Move(1,0));Check(a.MapId==400002420 && b.MapId==a.MapId,"shared room");
await Load(a);await Load(b);
var run=Field<object>(a,"Expedition");
var actors=(ValueTuple<ushort,uint,byte,byte,byte,byte>[])Invoke(run,"Placements",a.MapId);
await Op(a,39,Death(402));Check(a.RoomKills.Count==0,"invalid actor");
foreach(var actor in actors)
{
    await Op(a,39,Death(actor.Item1));
    Check(a.RoomKills.Contains(actor.Item1)&&b.RoomKills.Contains(actor.Item1),"mirrored kill");
    await Op(b,39,Death(actor.Item1));Check(Frames(a,38).Count==0,"duplicate death");
}
Check(a.Op31Sent && b.Op31Sent && a.SettlementStarted && b.SettlementStarted,"clear both");
Check(a.GroundDrops.Count==actors.Length && b.GroundDrops.Count==actors.Length,"personal ground rows");
{
    uint key=a.GroundDrops.Keys.First();
    await Deny(b,43,GetBytes(key));
    var ground=a.GroundDrops[key];long n=Qty(a,(int)ground.Item);
    await Op(a,43,GetBytes(key));
    Check(Ack(a,43) && a.GroundDrops[key].Picked && Qty(a,(int)ground.Item)==n+ground.Count,"own pickup");
    await Deny(a,43,GetBytes(key));
}
await Op(a,46,[]);Check(Frames(a,2015).Count==1 && Frames(a,34).Count==1 && Frames(a,261).Count==1,"expedition result");
await Op(a,46,[]);Check(Frames(a,34).Count==0,"one result");
await Op(b,46,[]);await Exit(a);await Exit(b);
foreach(var p in new[]{a,b})Check(Prop<int>(Invoke(Open(),"ExpeditionProfile",p.Selected),"Experience")==experience,"one gain each");
Pass("expedition prerequisites, shared field, party entry, room, death, pickup, result, reload");
var maker=Sail(5);await Restore(maker);
await Op(maker,1859,[5]);Check(Ack(maker,1859)&&Qty(maker,490019298)==600,"account level reward");
await Deny(maker,1859,[5]);await Deny(maker,1859,[99]);
await Op(maker,1860,[0]);Check(Ack(maker,1860)&&Qty(maker,490019636)==3,"daily");
await Deny(maker,1860,[0]);
await Op(maker,44,Use(maker,490019636));Check(Ack(maker,44)&&Qty(maker,490019636)==2,"capsule");
await Op(maker,1862,[..I(3),..I(0)]);Check(Ack(maker,1862)&&Qty(maker,490020245)==1,"monster collection");
await Deny(maker,1862,[..I(3),..I(0)]);
await Op(maker,1861,[0,0,1]);Check(Ack(maker,1861)&&Qty(maker,10316033)==0,"craft");
await Deny(maker,1861,[1,0,1]);
await Op(maker,1861,[2,0,6]);Check(Ack(maker,1861),"accelerate");
await Op(maker,1861,[1,0,1]);Check(Ack(maker,1861)&&Qty(maker,10319954)==1,"collect");
await Deny(maker,1861,[1,0,1]);
await Op(maker,36,[..I(47),5,..U(836),..U(383)]);
Check(maker.Area==5 && Frames(maker,2014).Count>=1,"boss region");
await Deny(maker,1858,I(1)); // 600 tokens cannot pay hard mode
await Op(maker,1859,[50]);Check(Ack(maker,1859),"level 50");
await Op(maker,1858,I(1));
Check(Ack(maker,1858) && maker.DungeonId==400001010 && Qty(maker,490019298)==9600 &&
    CharStore.GetFatigue(maker.Selected)==126,"boss ticket and fatigue");
await Load(maker);await Deny(maker,45,Move(2,2));
await Op(maker,45,Move(1,2));await Load(maker);
await Op(maker,45,Move(2,2));await Load(maker);
await Op(maker,39,Death(403));await Op(maker,46,[]);
Check(maker.SettlementPublished && maker.GroundDrops.Count>0,"hard boss result");
await Exit(maker);await Op(maker,1860,[4]);
Check(Ack(maker,1860) && Qty(maker,490019298)==12100,"daily boss");
await Op(maker,1858,I(0));await Load(maker);
Set(Field<object>(maker,"Expedition"),"_deadline",Environment.TickCount64-10L);
await Deny(maker,45,Move(1,2));await Exit(maker);
Check(!maker.Selected.StateJson.Contains("ilrustrea_instance"),"timeout release");
Pass("account levels, daily, workshop, collection, boss, payment, timeout");

var caster=Login(4);
caster.AcceptedQuests.Add(6532);caster.AcceptedQuests.Add(6597);
int spell=AwakeningProfiles.Get(0,1,3).Selectable[0];
int cost=Enumerable.Range(1,100).First(n=>(bool)Invoke(Internal("EventSkillUseCN"),"PaidCost",0,spell,n));
byte[] Cast(int skill)=>[0,..U(skill),..new byte[12]];
byte[] Charge(int n,int slot=367)
{
    List<byte> r=[];
    void Number(int k){while(k>=128){r.Add((byte)(128|(k&127)));k>>=7;}r.Add((byte)k);}
    r.AddRange([8,2,16]);Number(slot);r.Add(24);Number(3037);r.Add(32);Number(n);
    byte[] raw=[16,0,26,(byte)r.Count,..r,32,0];return [..I(raw.Length),..raw,0];
}
int Left(uint code)=>(int)(uint)Invoke(Internal("TitleAchievements"),"Remaining",caster.Selected,code);
await Deny(caster,18,Charge(cost));
caster.Phase="Dungeon";caster.MapId=555;caster.DungeonId=5416;caster.DungeonEnteredAt=DateTimeOffset.UtcNow;
Check(CharStore.GetSkills(caster.Selected).ContainsKey(spell),"learned");
await Deny(caster,18,Charge(cost,366));
await Deny(caster,18,Charge(16));
await Op(caster,18,Charge(cost),43000);
Check(Ack(caster,18)&&Qty(caster,3037)==10000-cost && Left(6532)==10000,"cube fee validated");
await Deny(caster,18,Charge(cost),43000);
await Op(caster,38,Cast(spell),43001);
Check(Left(6532)==10000-cost&&Left(6597)==499 && Frames(caster,561).Count>=1,"cast "+spell+" fee="+cost+" remaining="+Left(6532)+"/"+Left(6597));
await Op(caster,38,Cast(spell),43001);
await Op(caster,38,Cast(spell));
Check(Left(6597)==499 && Qty(caster,3037)==10000-cost,"no double debit or credit");
await Op(caster,18,Charge(cost));caster.MapId++;
await Op(caster,38,Cast(spell));Check(Left(6597)==499,"cross-room receipt");
await Op(caster,18,Charge(cost));await Op(caster,38,Cast(65535));await Op(caster,38,Cast(spell));
Check(Left(6532)==10000-cost && Left(6597)==499,"unlearned and consumed receipt");
caster.PlayerDead=true;await Deny(caster,18,Charge(cost));
Pass("15-byte C38, single receipt, 6532 and 6597, replays, map and life checks");

var week=Login(20);
byte[] Claim(int tier)=>[..new byte[17],..I(tier)];
await Restore(week);
Check(!game.Activities.Active(2615)&&Frames(week,2110).Count==0,"weekly disabled");
await Deny(week,1919,Claim(0));
void Toggle(bool on)=>game.Activities.Update(game.Activities.Read().Revision,true,[new ActivityControl.Entry(2615,"每周任务",on)]);
Toggle(true);
await Restore(week);
Check(Frames(week,2110).Last().Length==225,"weekly view");
await Deny(week,1919,Claim(0));
async Task Week(GameSession player,string kind,string key=null)
{
    await Call("WeeklyProgressAsync",player.Stream,player,Enum.Parse(Internal("WeeklyEvent"),kind),key);
}
week.DungeonId=5416;week.SettlementStarted=week.SettlementPublished=true;
week.DungeonEnteredAt=DateTimeOffset.UtcNow;
await Week(week,"Clear");await Week(week,"Clear");
Check(ToInt32(Frames(week,2110).Last(),0)==0,"duplicate receipt");
week.DungeonEnteredAt=DateTimeOffset.UtcNow.AddSeconds(1);
await Week(week,"Clear");
Check(ToInt32(Frames(week,2110).Last(),0)==20,"weekly 20 points");
week.DungeonId=0;week.SettlementStarted=week.SettlementPublished=false;
await Op(week,1919,Claim(0));
Check(Ack(week,1919)&&Frames(week,1919,1).Single().Length==13 && Frames(week,2110).Last()[4]==1,"claim");
await Deny(week,1919,Claim(0));await Deny(week,1919,Claim(1));await Deny(week,1919,Claim(-1));
await Week(week,"Raid","one");await Week(week,"Raid","one");await Week(week,"Raid","two");
Check(ToInt32(Frames(week,2110).Last(),0)==50,"unique raid credit");
await Op(week,1919,Claim(1));Check(Ack(week,1919),"tier 2");
foreach(int id in new[]{21,22,23})
{
    var alt=Login(id);await Restore(alt);await Op(alt,1919,Claim(0));
    Check(Ack(alt,1919,id!=23),"account three-character cap "+id);
}
var stateTask=(Task)Invoke(game,"EnsureAuctionStateAsync");await stateTask;
var state=Prop<object>(stateTask,"Result");
object[] Mails(string prefix)=>Prop<System.Collections.IEnumerable>(state,"Mails").Cast<object>().Where(m=>Prop<string>(m,"DungeonReceipt")?.StartsWith(prefix)==true).ToArray();
Check(Mails("weekly:").Length==4,"one mail per tier and character");
week.SettlementStarted=week.SettlementPublished=true;
for(int i=0;i<11;i++){
    week.DungeonId=i==0?9739u:100000214u;
    week.DungeonEnteredAt=DateTimeOffset.UtcNow.AddSeconds(2+i);
    await Week(week,"Clear");
}
Check(ToInt32(Frames(week,2110).Last(),0)==100,"points cap");
week.DungeonId=0;week.SettlementStarted=week.SettlementPublished=false;
Toggle(false);Toggle(true);await Deny(week,1919,Claim(2));
foreach(int i in new[]{2,3,4})
{
    await Op(week,1919,Claim(i));Check(Ack(week,1919),"tier "+i);
}
Check(Mails("weekly:").Length==7,"five tiers");
int Day(DateTimeOffset n)=>(int)Invoke(Internal("AdventureLedger"),"Day",n);
var thursday=new DateTimeOffset(2026,12,24,6,0,0,TimeSpan.FromHours(8));
Check(Day(thursday.AddSeconds(-1))/7+1==Day(thursday)/7,"06:00 Thursday");
var oldWeek=Field<(int Character,int Week,long Revision,int Day)>(week,"WeeklyView");
object[] nextWeek={week,Enum.Parse(Internal("WeeklyEvent"),"Login"),DateTimeOffset.UtcNow.AddDays(7),null,null,-1,-1};
var nextBook=Invoke(db,"RecordWeek",nextWeek);
Check(Prop<int>(nextBook,"Points")==0 && Prop<int>(nextBook,"Week")==oldWeek.Week+1,"week rollover");
await Deny(week,1919,Claim(0));
Toggle(false);await Deny(week,1919,Claim(0));
Pass("weekly inactive, account progress, 3-character limit, paid mail and duplicates");
var now=DateTimeOffset.UtcNow;
var oz=new OzmaRun(12,now){Phase=2,Finished=true,ChaosLevel=3};
Check((int)Invoke(game,"LootPool",oz,100000612u)==3 && (int)Invoke(game,"LootPool",oz,100000610u)==-1,"final only");
var raid=new[]{Login(12),Login(13),Login(14),Login(8)};
foreach(var peer in raid)
{
    peer.PartyId=peer.SpecialRunPartyId=(uint)(peer.Selected.Id is 12 or 13?101:102);
    peer.Ozma=oz;peer.SpecialRunKind=8;peer.DungeonId=100000612;peer.GamePort=20011;
}
var firstBid=raid[0];var highBid=raid[2];
await Call("SettleOtherRaidSquadsAsync",firstBid);
Check(raid.Take(2).All(p=>p.Selected.StateJson.Contains("raid_pending")),"original card reservations");
var sales=Field<System.Collections.IList>(game,"_sales");
Check(sales.Count==1,"one sale");
var sale=sales[0];
Invoke(game,"StartRaidSale",oz,100000612u,raid.ToList(),now);
Check(sales.Count==1 && Field<Array>(sale,"Players").Length==4,"shared across two squads, deduped");
foreach(var peer in raid){peer.SpecialRunKind=0;peer.SpecialRunPartyId=0;peer.Ozma=null;peer.DungeonId=0;}
async Task Advance(object auction,DateTimeOffset time)=>await Call("AdvanceRaidSaleAsync",auction,time);
await Advance(sale,now);
var lots=Field<Array>(sale,"Lots");
Check(lots.Length is >=3 and <=5,"pool");
foreach(var p in raid)Check(Frames(p,2068).Count==1 && ToInt32(Frames(p,2069).Single(),0)==4,"same eligible view");
byte[] Bid(int n)=>[0,..I(n)];
int price=Prop<int>(lots.GetValue(0),"Cost")+100;
await Deny(firstBid,1901,Bid(price));
await Advance(sale,now.AddSeconds(11));
await Deny(guest,1901,Bid(price));await Deny(raid[3],1901,Bid(price));
await Deny(firstBid,1901,Bid(100000001));
int gold0=CharStore.GetGold(firstBid.Selected),gold1=CharStore.GetGold(highBid.Selected);
await Op(firstBid,1901,Bid(price),44001);
Check(Ack(firstBid,1901) && CharStore.GetGold(firstBid.Selected)==gold0-price,"escrow");
await Deny(firstBid,1901,Bid(price+1),44001);
await Deny(highBid,1901,Bid(price));
await Op(highBid,1901,Bid(++price));
Check(Ack(highBid,1901) && CharStore.GetGold(firstBid.Selected)==gold0 && CharStore.GetGold(highBid.Selected)==gold1-price,"outbid atomic refund");
await Restore(highBid);
Check(CharStore.GetGold(highBid.Selected)==gold1-price && highBid.Selected.StateJson.Contains("raid_bid_hold"),"active hold persists");
foreach(var peer in raid)live.TryRemove(peer.Selected.Id,out _);
await Advance(sale,now.AddSeconds(30));
Check(!db.FindCharacter(14).StateJson.Contains("raid_bid_hold") && db.FindCharacter(14).StateJson.Contains("pending_week_raid"),"offline award pending");
await Advance(sale,now.AddSeconds(30));
foreach(var peer in raid)
{
    var back=Login(peer.Selected.Id);back.GamePort=20011;await Restore(back);await Restore(back);
}
Check(Mails("loot:").Length==1 && Mails("share:").Length==3 && Prop<int>(Mails("loot:")[0],"ToCharId")==14,"one item and three shares");
Check(Mails("share:").Sum(m=>Prop<long>(m,"Gold"))==price,"conservation");
Check(db.FindCharacter(12).StateJson.Contains("raid_pending"),"normal cards untouched");
for(int n=1;n<lots.Length;n++)
{
    await Advance(sale,now.AddSeconds(30+30*n-19));await Advance(sale,now.AddSeconds(30+30*n));
}
Check(sales.Count==0 && Mails("loot:").Length==1,"no-bid lots");
var another=new OzmaRun(12,now){Finished=true,ChaosLevel=1};
var alone=live[12];
Invoke(game,"StartRaidSale",another,100000612u,new List<GameSession>{alone},now);
var single=sales[0];await Advance(single,now);await Advance(single,now.AddSeconds(11));
int reserved=Prop<int>(Field<Array>(single,"Lots").GetValue(0),"Cost");
await Op(alone,1901,Bid(reserved));Check(Ack(alone,1901),"orphan seed");
sales.Clear();await Restore(alone);await Restore(alone);
Check(!alone.Selected.StateJson.Contains("raid_bid_hold") &&
    Mails("refund:").Length==1 && Prop<long>(Mails("refund:")[0],"Gold")==reserved,"restart refund once");
Pass("two-squad auction, original raid reservations, escrow, overbid, dropped sessions, offline settlement and dividend");
var reopened=Open();
Check(reopened.FindCharacter(3)==untouched,"unrelated character unchanged");
foreach(var row in initial)Check(JsonNode.Parse(reopened.FindCharacter(row.Id).StateJson)["preserve"]["legacy"].GetValue<string>()=="kept","legacy field");
Pass("legacy keys and unrelated saves");

}
if(Environment.GetEnvironmentVariable("FOURTH_SNAPSHOT") is {Length:>0} snapshot)
{
    string folder=Path.Combine(root,"old");
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    string file=Path.Combine(folder,"state/store.json");
    var bytes=File.ReadAllBytes(snapshot);File.WriteAllBytes(file,bytes);
    var old=new CharStore(cfg,log,folder);
    var roster=JsonNode.Parse(bytes)["Characters"].Deserialize<CharRow[]>();
    foreach(var item in roster){
        Check(old.FindCharacter(item.Id)==item,"old character");
        _ = Invoke(old,"ExpeditionProfile",item);
_ = Invoke(typeof(CharStore),"HopeSpent",item,DateTimeOffset.UtcNow);
_ = Invoke(old,"RubyOfferFor03",item);
Check(old.FindCharacter(item.Id)==item,"unchanged on read");
    }
    Check(File.ReadAllBytes(file).SequenceEqual(bytes),"file unchanged");
    Pass("read-only existing snapshots characters="+roster.Length);
}
Console.WriteLine("PASS total "+count);
