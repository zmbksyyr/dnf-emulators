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
var root=Directory.CreateTempSubdirectory("multiplayer-fifth-").FullName;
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
foreach(var method in new[]{"LoadTalismanPool","LoadSaintTalismanPool"}){
var pool=(Array)typeof(CharStore).GetMethod(method,flags,null,Type.EmptyTypes,null).Invoke(null,null);
Check(pool.Length>0,method);
foreach(var entry in pool){
var id=(uint)entry.GetType().GetProperty("Id").GetValue(entry);
Check(CharStore.IsTalisman(id),"unrecognized talisman "+id);
}
Pass(method+" pool "+pool.Length);
}
Check(!CharStore.IsTalisman(4004000999L)&&!CharStore.IsTalisman(400400999),"reject unrelated item");
var encoding=Encoding.GetEncoding(54936);
foreach(bool database in new[]{false,true})
{
    Console.WriteLine(database?"PostgreSQL":"file");
    using var pg=database?new TestSupport.TestDatabase("fifth"):null;
    var provider=pg?.Cfg??cfg;
    var home=pg?.Root??root;
    var logger=pg?.Log??log;

    int Slot(int item)=>((ValueTuple<int,int>)Invoke(typeof(CharStore),"CategoryRange",(long)item)).Item1;
    int[] items=[490019565,490019566,490019567,490019568,490023515,490710904,490019783,490026070,490026071,490025098,490019630,490019639,10149044];
    var books=(Dictionary<long,uint>)typeof(CharStore).GetField("Books",flags).GetValue(null);
    items=[..items,..books.Keys.Select(i=>(int)i)];
    var initial=Enumerable.Range(1,items.Length+46).Select(i=>{
        var row=Row(i);
        if(i==2 || i==3 || i==4 || i==1)row=row with {AccountId="maker",Slot=i-1};
        if(i==items.Length+9)row=row with {AccountId="sim"+(items.Length+8),Slot=1};
        var node=JsonNode.Parse(row.StateJson).AsObject();
        node["completed_quests"]=new JsonArray(6170,8751,3280,6071);
        node["tutorial_finished"]=true;
        node["fatigue"]=156;
        node["preserve"]="old";
        var bag=new List<int[]>();
        void Add(int id,int count=1){
            int sl=Slot(id);while(bag.Any(b=>b[0]==sl))sl++;
            bag.Add([sl,id,count]);
        }
        if(i<=items.Length)Add(items[i-1],i==12?1:2);
        if(i==7)Add(100051011);
        if(i==8)Add(100322826);
        if(i==9)Add(400300504);
        if(i==12)Add(490019648,8);
        if(i==13)node["inventory_locks"]=new JsonObject{[Slot(items[i-1]).ToString()]=true};
        int j=i-items.Length;
        if(j is >=1 and <=4)node["pet_inventory"]=JsonSerializer.SerializeToNode(new PetItem[]{new(0,new uint[]{2681358,2747354,100330807,100980071}[j-1],119,"pet",2,3,71)});
        if(j is >=5 and <=7){
            Add(10307466,3);
            node["dazzlement"]=JsonSerializer.SerializeToNode(new{Week=j==6?"prior":CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow),Floor=7,Keys=3,Chest=new[]{10307439,10307440,10307441}});
        }
        if(j>=11)node["completed_quests"]=new JsonArray(6170,8751,3280,6071,6308,3616,5760,5759,6211,8891,5143,5145);
        if(j==11 || j==12 || j==26)Add(10316420);
        if(j==13)Add(4726);
        if(j==14)Add(4727);
        if(j==15 || j==16){
            node["grow_type"]=17;
            node["accepted_quests"]=new JsonArray(j==15?5144:5146);
        }
        if(j is 18 or 19)node["grief_tower_cn"]=JsonSerializer.SerializeToNode(new{Day="20210101",Passed=j==18?49:99});
        if(j==30)Add(490019631,2);
        if(j==35)Add(490019558,2);
        if(j==36)Add(490019568,2);
        if(j==37)Add(490019639);
        if(j==38){Add(490019639);Add(490019648,7);}
        if(j==39)Add(490019565,2);
        if(j==31)Add(490711015,11);
        if(j==32){Add(490025141);Add(490024517,30);}
        if(j==10)node["menu_contacts"]=JsonSerializer.SerializeToNode(new ContactBook{Blocked=[new(1,"p1")]});
        node["inventory"]=JsonSerializer.SerializeToNode(bag);
        return row with {StateJson=node.ToJsonString()};
    }).ToArray();
long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
var ledger=JsonSerializer.Serialize(new{Level=35,Privilege=new{Season=8,Start=now-120,Until=now+3600},
    Challenges=new{Finished=new Dictionary<int,int>{{10003,1}}},Expedition=new{Level=50,Book=new{Groups=Enumerable.Range(1,8).Concat([21,22]).ToDictionary(n=>n,n=>10)}}});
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
    var table=ChannelTable.Load(channel,logger);
    var game=new GameServer(provider,db,logger,table:table);
    var live=Field<ConcurrentDictionary<int,GameSession>>(game,"_online");
    GameSession Login(int id){
        var row=db.FindCharacter(id);
        return live[id]=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Town=6,Area=1,Stream=new MemoryStream()};
    }
    Set(game,"_expeditionOpened",Environment.TickCount64-1000000);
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
    byte[] Use(int id)=>[..U(Slot(id)),0,..I(1),..I(id),..I(0)];
    int port=table.Endpoints.Single(e=>e.Def.Group==117).Port;
    for(int i=1;i<=4;i++){
        var p=Login(i);var body=Use(items[i-1]);
        await Deny(p,44,body);
        p.GamePort=port;p.Town=47;p.Area=2;p.BackpackInitSent=true;
        await Op(p,44,body);
        Check(Ack(p,44) && p.Area==new[]{54,18,33,49}[i-1] && Qty(p,items[i-1])==1 && Frames(p,23).Count>0,"move "+i);
        await Deny(p,44,body,tick);
    }
    Pass("waypoints");
    await Deny(Login(13),44,Use(10149044));
    for(int i=14;i<=items.Length;i++){
        int item=items[i-1];var p=Login(i);var body=Use(item);
        Check(!QuestCatalog.CanRequestStory(p.Selected,books[item]),"locked "+item);
        await Op(p,44,body);
        Check(Ack(p,44) && Qty(p,item)==1 && Frames(p,21).Count>0 && QuestCatalog.CanRequestStory(p.Selected,books[item]),"read "+item);
        await Deny(p,44,body);
    }
    Pass("53 books");
    foreach(int i in new[]{5,6}){
        var p=Login(i);int item=items[i-1];byte[] b=[..U(Slot(item)),0,..I(0),..I(242),..I(0),..I(0)];
        await Deny(p,44,Use(item));await Op(p,507,b);
        Check(Ack(p,507) && Qty(p,item)==1,"background");
        await Deny(p,507,b);
        var choice=new GameSession{Account=p.Account,Authed=true,Phase="CharacterList",Stream=new MemoryStream()};
        async Task Pick(int group,int id,int expected){
            choice.Stream.SetLength(0);choice.Stream.Position=0;
            await (Task)Invoke(game,"DispatchAsync",choice.Stream,choice,"test",(ushort)1724,(byte[])[(byte)group,..U(id)]);
            Check(Frames(choice,1767).Single()[1]==expected,"select image");
        }
        int own=i==5?5:8;await Pick(1,own,own);await Pick(1,7,own);await Pick(0,0,0);
    }
    Pass("background");
    for(int j=0;j<4;j++){
        var p=Login(items.Length+1+j);var egg=PetInventory.Read(p.Selected).Single();
        byte[] b=[..U(0),7,..I(119),..I((int)egg.Item),..I(0)];
        await Op(p,44,b);
        Check(Ack(p,44) && PetInventory.Read(p.Selected).Single()==(egg with{Item=new uint[]{2681359,63291,100330806,100990088}[j]}),"egg");
        await Deny(p,44,b);
    }
    Pass("pets");
    foreach(int j in new[]{5,6,7}){
        var p=Login(items.Length+j);
        await (Task)Invoke(game,"TowerPageAsync",p.Stream,p,false);
        byte[] b=[..new byte[j==6?13:0],4,..I(-1),..I(-1),..I(0),..I(10307439),..I(-1),..I(-1),..I(-1),..I(-1)];
        if(j==7)b=[0];
        await Op(p,1584,b);
        Check(Ack(p,1584) && Qty(p,10307439)==1 && Qty(p,10307466)==2 && Qty(p,10307465)==0,"tower "+j);
        await Deny(p,1584,b,tick);
        if(j!=7)await Deny(p,1584,b);
    }
    Pass("tower");
    var runner=Login(items.Length+8);var buyer=Login(items.Length+9);
    var comp=MiangCatalog.Current.CompassesByItemId.Values.First(c=>c.Party&&!c.Damaged&&c.Floor<=5);
    runner.SettlementStarted=true;runner.DungeonId=(uint)comp.DungeonId;
    int Balance()=>((int[])Invoke(db,"FragmentBalance",buyer.Selected))?[0]??0;
    for(int n=0;n<20 && Balance()<20;n++){
        runner.MiangRun=new MiangRunState(comp,new byte[160],runner.Selected.Id,runner.Account,1);
        runner.DungeonEnteredAt=DateTimeOffset.UtcNow.AddSeconds(n);
        int old=Balance();Invoke(game,"OnMiangDungeonCleared",runner);int paid=Balance();
        Invoke(game,"OnMiangDungeonCleared",runner);
        Check(paid>old && Balance()==paid,"one clear");
    }
    int wallet=Balance();
    byte[] buy=[..I(490017338),..I(1),..I(400000109),..I(400001145),0];
    await Op(buyer,21,buy);
    Check(Ack(buyer,21) && Qty(buyer,490017338)==1 && Balance()==wallet-20,"exchange");
    await Deny(buyer,21,buy);
    Pass("fragments");
    var gear=Login(7);
    await Deny(gear,44,Use(items[6]));
    await Op(gear,507,[..U(Slot(items[6])),0,..I(0),..I(136),..I(0),..I(Slot(100051011))]);
    Check(Ack(gear,507)&&Qty(gear,100051020)==1,"essence");
    foreach(int i in new[]{8,9}){
        var p=Login(i);int output=i==8?100100843:400300505;
        await Deny(p,44,Use(items[i-1]));
        await Op(p,1937,[0,..U(Slot(i==8?100322826:400300504)),..U(Slot(items[i-1])),..I(output)]);
        Check(Qty(p,output)==1 && Qty(p,items[i-1])==1,"perfect "+i);
    }
    Pass("gear");
    var career=Login(10);career.Town=38;career.Area=1;
    await Op(career,44,Use(490025098));Check(Qty(career,490025098)==2,"preview");
    await Op(career,494,[..U(Slot(490025098)),2]);
    Check(Ack(career,494)&&Qty(career,490025098)==1 && CharStore.GetGrowType(career.Selected)==50,"career");
    Pass("career");
    var talk=Login(11);talk.GamePort=port;talk.Town=47;talk.Area=2;
    await Op(talk,17,[77,0,0,..I(Slot(490019630)),..I(2),65,66]);
    Check(Qty(talk,490019630)==1 && Frames(live[1],118).Count==1,"horn");
    var block=Login(items.Length+10);
    db.SetAdventureGroup("maker","groupA");
    await Op(block,1530,[..I(6),..Encoding.ASCII.GetBytes("groupA"),..I(2),65,66]);
    Check(db.Contacts(block.Selected).Blocked.Single().Note=="AB","note");
    Pass("contacts");
    var box=Login(12);
    int[] parts=[401600036,401550243,401560170,401570134,401520158,401500211,401530145,401510179,401540180];
    await Op(box,160,[..U(Slot(490019639)),..I(1),0,0,..parts.SelectMany(I),0,0]);
    Check(Qty(box,490019639)==0 && Qty(box,490019648)==0 && CharStore.GetAvatarInventory(box.Selected).Count==9,"outfit");
    Pass("outfit");
    GameSession Player(int j,int town=38,int area=5){
        var p=Login(items.Length+j);p.Town=(uint)town;p.Area=(uint)area;
        p.Roster=db.ListCharacters(p.Account);p.BackpackInitSent=true;return p;
    }
    async Task Enter(GameSession p,int map){
        await Op(p,16,[..I(map),0]);
        Check(Ack(p,16) && p.DungeonId==map,"enter "+map+" got "+p.DungeonId);
        await Op(p,37,[]);
        Check(p.Phase=="Dungeon","load "+map);
    }
    async Task Kill(GameSession p,int actor)=>await Op(p,39,[..I(actor),..new byte[34]]);
    async Task KillRoom(GameSession p){
        var actors=((ushort,uint,byte,byte,byte,byte)[])Invoke(typeof(Packets),"TrialActors",p.MapId);
        foreach(var a in actors.Where(a=>a.Item2!=1))await Kill(p,a.Item1);
    }
    foreach(int j in new[]{17,18,19}){
        var p=Player(j);
        await Enter(p,j==17?5115:j==18?5164:5214);await KillRoom(p);
        Check(p.SettlementPublished && (j==17 || Qty(p,10160930)==1),"grief "+j);
        var after=p.Selected;
        await Kill(p,402);await Op(p,46,[]);Check(p.Selected==after,"no double");
    }
    Pass("grief 1 50 100");
    var arena=Player(20,63,0);
    await Enter(arena,9608);
    for(int i=1;i<=4;i++){
        await Op(arena,45,[(byte)i,0]);await Op(arena,37,[]);await KillRoom(arena);
    }
    Check(arena.SettlementPublished && Qty(arena,10309367)>=81,"arena");
    Pass("arena");
    for(int j=13;j<=16;j++){
        var p=Player(j,11,2);
        await Enter(p,new[]{120,121,123,124}[j-13]);
        await Kill(p,404);Check(!p.SettlementPublished,"bracket order");
        for(int i=401;i<=404;i++)await Kill(p,i);
        Check(p.SettlementPublished && Qty(p,j is 13 or 15?3329:3323)>0,"duel "+j);
        await Op(p,449,[]);Check(Ack(p,449),"cards");
        await Op(p,450,[0,0]);Check(Ack(p,450),"choice");
    }
    Pass("four brackets");
    for(int j=21;j<=22;j++){
        var p=Player(j);await Enter(p,j==21?11006:11007);
        for(int k=0;k<(j==21?15:7);k++){
            if(j==21 && k>0 && k%5==0){await Op(p,45,[(byte)(k/5),0]);await Op(p,37,[]);}
            if(j==22 && k is >=1 and <=5)await Op(p,317,[(byte)(1+k%2)]);
            await Op(p,258,[]);
            var run=Field<object>(p,"Altar");
            var active=Field<System.Collections.IDictionary>(run,"Active");
            var ids=active.Keys.Cast<ushort>().ToArray();
            Check(ids.Length>0,"wave "+j+" "+k);
            await Op(p,255,[(byte)ids.Length,..ids.SelectMany(i=>U(i))]);
        }
        Check(p.SettlementPublished,"altar");
    }
    Pass("altars");
    byte[][] pits=[[1,0,2,0,3,0,4,0,5,0,6,0,7,0,8,0,9,0,10,0],[1,0,2,0,3,0,4,0,5,0,6,0,7,0,8,0,9,0,10,0],[1,0,2,0,3,0,4,0,5,0,6,0,7,0,8,0,9,0,10,0],[0,0,1,0,2,0,10,1],[1,2,1,1]];
    for(int i=0;i<5;i++)
    {
        var pit=Player(24+i);
        await Enter(pit,100000157+i);await KillRoom(pit);
        for(int k=0;k<pits[i].Length;k+=2)
        {
            await Op(pit,45,pits[i][k..(k+2)]);
            Check(Ack(pit,45),"pit move "+i+" "+k);
            await Op(pit,37,[]);await KillRoom(pit);
        }
        Check(pit.SettlementPublished,"pit clear "+i);
        if(i>=2)Check(Qty(pit,10313060)==new[]{14,18,20}[i-2],"pit materials");
        if(i==2){
            pit=Player(26);await Deny(pit,16,[..I(100000159),0]);
            await Op(pit,44,Use(10316420));Check(Qty(pit,10316420)==0,"retry ticket");
            await Enter(pit,100000159);
        }
    }
    Pass("five pits");
    var normal=Player(23,118,0);
    await Enter(normal,400000032);
    Check(normal.Prey==null && normal.SpecialRunKind==0 && CharStore.GetFatigue(normal.Selected)==146,"normal prey");
    Pass("prey");
    var disguise=Player(30,47,2);disguise.GamePort=port;
    await Op(disguise,44,Use(490019631));
    Check(Qty(disguise,490019631)==2,"pending");
    await Op(disguise,211,[2,..I(99),..I(490019631)]);Check(Qty(disguise,490019631)==2,"bad costume");
    await Op(disguise,211,[2,..I(407001438),..I(490019631)]);
    Check(Qty(disguise,490019631)==1 && Frames(disguise,2).Count==1,"costume");
    await Op(disguise,212,[]);
    var jar=Player(31);
    await Deny(jar,1956,[..new byte[13],1,..U(Slot(490711015)),..I(490711015)]);
    var opened=(CharRow)Invoke(db,"OpenJarWindow",jar.Selected,(ushort)Slot(490711015),10,null);
    Check(opened!=null && CharStore.GetInventory(opened).Single(x=>x.ItemId==490711015).Count==1,"ten jars");
    var neo=Player(32,138,1);
    Check(Invoke(db,"Dimension",neo.Selected)!=null,"dimension");
    var relic=(CharRow)Invoke(db,"EditDimension",neo.Selected,(ushort)44,Use(490025141),(ushort)Slot(490025141),490025141L);
    Check(relic!=null && !CharStore.GetInventory(relic).Any(x=>x.ItemId==490025141),"relic");
    var upgrade=(CharRow)Invoke(db,"EditDimension",relic,(ushort)1942,(byte[])[..new byte[13],1,1,1,0,0,0],(ushort)0,0L);
    Check(upgrade!=null,"dimension build");
    Check(Invoke(db,"DimensionBuy",upgrade,true,400000217u,400001345u,490025084u,1u)!=null,"neo shop");
    Pass("disguise jar dimension");
    var subject=Player(34);
    Check(Invoke(db,"OpenPrivilege",subject.Selected)==null,"no free entitlement");
    var owner=Login(1);
    var current=Invoke(db,"OpenPrivilege",owner.Selected);
    Check(current!=null,"dated pass");
    CharRow Privilege(ushort cmd,byte[] b){
        var saved=(CharRow)Invoke(db,"PrivilegeAction",owner.Selected,current,cmd,b,null,null);
        if(saved!=null)owner.Selected=saved;
        return saved;
    }
    Check(Privilege(1632,new byte[21])!=null && Qty(owner,490709062)==1,"daily");
    Check(Privilege(1632,new byte[21])==null,"daily once");
    Check(Privilege(1633,[..new byte[13],..I(38),5,..U(200),..U(260)])!=null,"travel");
    Check(Privilege(1633,[..new byte[13],..I(38),5,..U(200),..U(260)])==null,"cooldown");
    var original=CharStore.GetInventory(owner.Selected);
    Check(Privilege(1769,new byte[17])!=null,"rental");
    Check(CharStore.GetCraftState(owner.Selected).Values.Count(p=>p.PrivilegeLease==9)==12,"12 pieces");
    Check(Privilege(1769,new byte[17])==null,"same rental");
    var recovered=(CharRow)Invoke(db,"ExpirePrivilege",owner.Selected,now+86400);
    Check(recovered!=null && CharStore.GetInventory(recovered).SequenceEqual(original),"only rental removed");
    owner.Selected=recovered;
    Pass("privilege");
    Check(Invoke(db,"ChallengeProgress",owner.Selected,0,null,true)!=null,"challenge sync");
    await Op(owner,1723,U(3001));
    Check(Ack(owner,1723) && Frames(owner,1763).Count==1 && Qty(owner,490017496)==1,"representative");
    await Deny(owner,1723,U(3003));
    await Op(owner,1723,U(3002));Check(Qty(owner,490017496)==1,"reward once");
    Set(owner,"ChallengeVisitor",true);await Deny(owner,1723,U(3001));
    Pass("challenges");
    foreach(int j in new[]{37,38}){
        var no=Player(j);
        var before=no.Selected;
        await Op(no,160,[..U(Slot(490019639)),..I(1),0,0,..parts.SelectMany(I),0,0]);
        Check(no.Selected==before,"missing material");
    }
    var low=Player(36,47,2);low.GamePort=port;
    await Deny(low,44,Use(490019568));
    var off=Player(39,47,2);await Deny(off,44,Use(490019565));
    var fieldUser=Player(35,47,2);fieldUser.GamePort=port;
    await Deny(fieldUser,44,Use(490019558));
    await (Task)Invoke(game,"RestoreFourthAsync",fieldUser.Stream,fieldUser);
    var field=Invoke(game,"FieldFor",fieldUser,2u);
    int spot=Enumerable.Range(0,128).First(i=>Invoke(field,"Pick",i)!=null);
    await Op(fieldUser,1858,I(spot));
    Check(Ack(fieldUser,1858),"supply entry");
    await Op(fieldUser,37,[]);
    await Op(fieldUser,44,Use(490019558));
    Check(Ack(fieldUser,44) && Qty(fieldUser,490019558)==1,"live supply");
    await Deny(fieldUser,44,Use(490019558),tick);
    fieldUser.PlayerDead=true;await Deny(fieldUser,44,Use(490019558));
    Pass("supply and material failures");
    var broken=Player(40);
    broken.SettlementStarted=true;broken.DungeonId=(uint)comp.DungeonId;broken.DungeonEnteredAt=DateTimeOffset.UtcNow;
    foreach(var bad in new[]{comp with{Damaged=true},comp with{Party=false}}){
        broken.MiangRun=new MiangRunState(bad,new byte[160],broken.Selected.Id,broken.Account,1);
        Invoke(game,"OnMiangDungeonCleared",broken);
        Check(Invoke(db,"FragmentBalance",broken.Selected)==null,"no fragment");
    }
    var shop=Player(32,138,1);
    Check(Invoke(db,"DimensionBuy",shop.Selected,true,400000217u,400001345u,490025084u,1u)==null,"weekly cap");
    var panel=Invoke(db,"Dimension",shop.Selected);
    var missions=(uint[])panel.GetType().GetProperty("Missions").GetValue(panel);
    int date=(int)panel.GetType().GetProperty("Day").GetValue(panel);
    var clear=(CharRow)Invoke(db,"DimensionWin",shop.Selected,missions[0],1,date);
    Check(clear!=null && Invoke(db,"DimensionWin",clear,missions[0],1,date)==null &&
        Invoke(db,"DimensionWin",clear,missions[1],1,date-1)==null,"mission day and replay");
    Pass("dimension and fragments");
    var again=Open();
    foreach(var row in initial)Check(JsonNode.Parse(again.FindCharacter(row.Id).StateJson)["preserve"].ToString()=="old","save");
}
if(Environment.GetEnvironmentVariable("FIFTH_SNAPSHOT") is {Length:>0} snapshot)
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
