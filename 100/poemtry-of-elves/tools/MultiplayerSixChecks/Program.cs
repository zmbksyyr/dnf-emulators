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
var root=Directory.CreateTempSubdirectory("multiplayer-six-").FullName;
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
const int weapon=104010639;
int[] avatars=[39032,39085,401500166];
int[] tools=[2660834,2660452,490706391];
foreach(bool database in new[]{false,true})
{
    Console.WriteLine(database?"PostgreSQL":"file");
    using var pg=database?new TestSupport.TestDatabase("six"):null;
    var provider=pg?.Cfg??cfg;
    var home=pg?.Root??root;
    var logger=pg?.Log??log;
    CharRow Player(int id,int slot,string name)
    {
        var row=Row(id) with{AccountId=id==3?"foreign":"team",Slot=slot,Name=name};
        var node=JsonNode.Parse(row.StateJson).AsObject();
        node["level"]=100;
        node["completed_quests"]=new JsonArray(3616);
        node["preserve"]=new JsonObject{["legacy"]="kept"};
        node["inventory"]=JsonSerializer.SerializeToNode(new int[][]{
            [9,weapon,1],[65,25,2],[66,490022742,3],[67,tools[0],2],[68,tools[1],2],[69,tools[2],2],
            [70,490710450,1],[71,10007322,1],[72,490709189,1],[73,490708048,1],[121,3326,500],[233,490000282,1]});
        node["avatar_inventory"]=JsonSerializer.SerializeToNode(avatars.Select((item,n)=>new[]{n,item,3,0,1,n==2?1:0}));
        node["pet_inventory"]=JsonSerializer.SerializeToNode(new PetItem[]{new(1000,100060745,12345,"old",20,123,77),new(216,25,2),new(1001,100060746,11111,"skin")});
        if(id==5){
            row=row with{AccountId="guard"};
            node["sort_lock"]=new JsonObject{["65"]=1,["66"]=1,["70"]=1,["262144"]=1};
            node["avatar_inventory"][1][2]=1;
            node["avatar_inventory"][1][3]=1;
            node["avatar_inventory"][2][4]=2;
        }
        if(id==6){
            row=row with{AccountId="stack"};
            node["inventory"]=JsonSerializer.SerializeToNode(new int[][]{[65,490710450,1],[66,490710450,1000],[67,490709189,1],[68,490709189,1]});
        }
        if(id==4){
            node["inventory"]=JsonSerializer.SerializeToNode(Enumerable.Range(65,56).Select(i=>new[]{i,15,1}));
        }
        return row with{StateJson=node.ToJsonString()};
    }
    var initial=new[]{Player(1,0,"星月"),Player(2,1,"风"),Player(3,0,"other"),Player(4,2,"无名"),Player(5,0,"拒绝"),Player(6,0,"背包")};
    var ledger=JsonSerializer.Serialize(new{Level=10,Capsules=29,Hires=new[]{new{Id=1,Grade=1,Job=0,Grow=1}}});
    if(database)
    {
        pg.Seed(initial);
        using var sql=new Npgsql.NpgsqlConnection(pg.Cfg.ConnectionString);
        sql.Open();
        using var cmd=new Npgsql.NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES('team',-18830,@b)",sql);
        cmd.Parameters.AddWithValue("b",Encoding.UTF8.GetBytes(ledger));
        Check(cmd.ExecuteNonQuery()==1,"PG ledger");
    }
    else File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=initial,NextCharId=7,AdventureLedgers=new{team=ledger}}));
    CharStore Open()=>new CharStore(provider,logger,home);
    var db=Open();
    Check(db.PostgresUp==database,"storage mode");
    db.SetAdventureGroup("team","group");
    var game=new GameServer(provider,db,logger,table:ChannelTable.Load(channel,logger));
    var live=Field<ConcurrentDictionary<int,GameSession>>(game,"_online");
    GameSession Login(int id){
        var row=db.FindCharacter(id);
        return live[id]=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Town=6,Area=1,Stream=new MemoryStream()};
    }
    var a=Login(1);var b=Login(2);var c=Login(3);var d=Login(4);d.Area=2;
    var original=db.FindCharacter(1);
    var outsider=db.FindCharacter(3);
    ushort tick=0;
    List<byte[]> Frames(GameSession who,int op,byte cls=0){
        var data=((MemoryStream)who.Stream).ToArray();var list=new List<byte[]>();
        for(int i=0;i<data.Length;){
            int end=i+ToInt32(data,i+3);
            if(end<=i+15||end>data.Length)throw new Exception("wire size");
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
        Check(who.Selected==db.FindCharacter(who.Selected.Id),"session consistent "+cmd);
    }
    bool Ack(GameSession who,ushort op,bool ok=true)=>Frames(who,op,1) is [var reply] && reply.Length>0 && reply[0]==(ok?1:0);
    long Qty(GameSession who,int item)=>CharStore.GetInventory(db.FindCharacter(who.Selected.Id)).Where(x=>x.ItemId==item).Sum(x=>x.Count);
    async Task Deny(GameSession who,ushort op,byte[] body,ushort? seq=null){
        var old=db.FindCharacter(who.Selected.Id);
        await Op(who,op,body,seq);
        Check(Ack(who,op,false) && old==db.FindCharacter(old.Id),"deny without mutation "+op);
    }
    async Task Restore(GameSession who){
        Clear();
        await (Task)Invoke(game,"RestoreSixAsync",who.Stream,who);
    }
    await Restore(a);
    Check(Frames(a,708).Single().SequenceEqual(new byte[]{27,26,19,22,24}) && Frames(a,1018).Count==12 &&
        Frames(a,1018).All(x=>x.Length==8 && x[6]==1 && x[7]==0),"empty panels, no grant");
    await Op(a,781,[1]);var names=Frames(a,705).Single();
    Check(names[0]==1 && names[1]==3 && !encoding.GetString(names).Contains("other"),"local roster ownership");
    byte[] Query(params string[] names)=>[1,28,(byte)names.Length,..names.SelectMany(n=>{var raw=encoding.GetBytes(n);return I(raw.Length).Concat(raw);})];
    await Op(a,782,Query("星月","风"));
    var weekly=Frames(a,706).Single();
    Check(Ack(a,782) && weekly.Length==2+8+252+6+252 && weekly[2+8+224+27]==1 && weekly[2+8+224+10]==0,"real counts and unsupported columns");
    await Deny(a,781,[7]);await Deny(a,782,Query("other"));await Deny(a,782,Query("风","风"));await Deny(a,782,[0,28,1,99]);
    Check(original==db.FindCharacter(1),"viewing does not change legacy state");
    await Deny(a,783,[0,0,1,3,9]);
    await Op(a,783,[1,7,15,27,255]);
    Check(Frames(a,708).Single().SequenceEqual(new byte[]{1,7,15,27,255}) && Frames(b,708).Count==1 && Frames(c,708).Count==0,"weekly selection sync");
    await Restore(b);Check(Frames(b,708).Single()[2]==15,"weekly selection persisted");
    Pass("weekly roster, filters and same-account only notifications");
    await Op(a,1795,[..I(1),..I(7)]);
    Check(Ack(a,1795) && ToInt32(Frames(a,1878).Single())==3 && ToUInt16(Frames(b,1878).Single(),6)==7 && !Frames(c,1878).Any(),"skills budget and sync");
    await Deny(a,1795,[..I(0),..I(4)]);await Deny(a,1795,[..I(5),..I(1)]);
    await Op(a,1795,[..I(4),0,0]); Check(ToInt32(Frames(a,1878).Single())==10,"reset adventure skills");
    await Op(a,1795,[..I(0),..I(3)]);
    byte[] Team(int index,int hero,int hire){
        byte[] group=new byte[73];I(index).CopyTo(group,0);I(1).CopyTo(group,29);I(hero).CopyTo(group,33);I(hire).CopyTo(group,37);return group;
    }
    await Deny(a,1798,Team(1,3,1));await Deny(a,1798,Team(1,1,99));
    var repeated=Team(1,1,1);I(1).CopyTo(repeated,49);await Deny(a,1798,repeated);
    await Op(a,1798,Team(1,1,1));
    Check(Ack(a,1798) && Frames(b,1879).Single().Length==807 && Frames(c,1879).Count==0,"hero and hire with same numeric ID");
    await Deny(a,1799,[..I(0),..I(1),65]);await Deny(a,1799,[..I(1),..I(2),65]);
    var label=encoding.GetBytes("主力");await Op(a,1799,[..I(1),..I(label.Length),..label]);
    await Op(b,1800,[0]);
    var lineup=Frames(b,1879).Single();
    Check(ToInt32(lineup,77+33)==1 && ToInt32(lineup,77+37)==1 && lineup.AsSpan(81,label.Length).SequenceEqual(label) &&
        ToInt32(Frames(b,1878).Single())==7 && ToInt32(Frames(b,1883).Single())==29,"presets reload without changing capsules");
    Pass("adventure points, preset IDs, GB18030 name, duplicate/cross-account denial");

    byte[] Put(byte group,int slot,int item)=>[group,0,..U(slot),..I(item)];
    byte[] Take(byte group,int item)=>[group,..I(item)];
    await Deny(a,1015,[0]);await Deny(a,1015,[13]);await Deny(a,1016,Put(1,71,10007322));
    await Op(a,1015,[1]);Check(Ack(a,1015),"switch group");
    await Op(a,1016,Put(1,71,10007322));
    Check(Ack(a,1016) && Qty(a,10007322)==0 && !Frames(b,1018).Any() && Frames(a,1018).Single()[7]==1,"personal deposit");
    await Deny(a,1016,Put(1,71,10007322));await Deny(a,1018,Put(1,65,25));
    await Op(b,1015,[1]);await Deny(b,1017,Take(1,10007322));
    await Restore(a);Check(Frames(a,1018).Last()[0]==1 && Frames(a,1018).Last()[7]==1,"saved personal grid");
    await Op(a,1017,Take(1,10007322));Check(Ack(a,1017)&&Qty(a,10007322)==1,"withdrawal");
    await Op(a,1015,[3]);await Op(a,1016,Put(3,233,490000282));
    Check(Ack(a,1016) && Qty(a,490000282)==0,"card spent");
    await Op(a,1017,Take(3,490000282));
    Check(Ack(a,1017) && CharStore.GetInventory(a.Selected).Single(i=>i.ItemId==490000282).Slot is >=233 and <=288,"card in profession tab");
    await Op(a,1015,[12]);
    await Op(a,1016,Put(12,70,490710450));
    Check(Ack(a,1016)&&Qty(a,490710450)==0 && ToInt32(Frames(b,1018).Single(),8)==490710450
        && Frames(b,1018).Single()[1]==0 && Frames(c,1018).Count==0,"shared deposit and selected page isolation");
    await Op(d,1015,[12]);await Deny(d,1017,Take(12,490710450));
    await Op(b,1015,[12]);await Deny(b,1016,Put(12,70,490710450));
    await Op(c,1015,[12]);await Deny(c,1017,Take(12,490710450));
    await Op(b,1017,Take(12,490710450));
    Check(Ack(b,1017) && Qty(b,490710450)==2 && Frames(a,1018).Single()[7]==0,"account withdrawal exactly once");
    await Deny(a,1017,Take(12,490710450));
    await Op(b,1016,Put(12,70,490710450));
    Check(Ack(b,1016),"deposit before simultaneous withdrawal");
    var tasks=new[]{a,b}.Select(w=>Task.Run(()=>Invoke(db,"ChangeCollectBox",w.Selected,(ushort)1017,(byte)12,-1,490710450,""))).ToArray();
    await Task.WhenAll(tasks);
    Check(tasks.Count(task=>task.Result!=null)==1 && Qty(a,490710450)+Qty(b,490710450)==2,"one concurrent winner");
    a=Login(1);b=Login(2);
    await Restore(a);Check(Frames(a,1018).Last()[7]==0,"no residual item");
    Pass("personal/shared collection, denial on full bag, duplicate, cross-account and simultaneous withdrawal");

    byte[] Use(int slot,int item,byte list=0)=>[..U(slot),list,..I(0),..I(item),..I(0)];
    byte[] Name(int slot,byte list,string name){
        byte[] raw=encoding.GetBytes(name);return [..U(slot),list,..I(raw.Length),..raw];
    }
    await Op(a,44,Use(65,25));Check(Ack(a,44)&&Qty(a,25)==2,"open pet dialog stays free");
    await Deny(a,100,Name(65,0,"\t"));await Deny(a,100,Name(65,0,"old"));
    await Op(a,100,Name(65,0,"新月"));
    Check(Ack(a,100) && Qty(a,25)==1 && Frames(a,101).Count==1 && Frames(b,101).Count==1 &&
        Frames(c,101).Count==1 && Frames(d,101).Count==0,"rename sent to visible town only");
    var pet=PetInventory.Read(a.Selected);
    Check(pet.Single(p=>p.Slot==1000) is {Name:"新月",Serial:12345,Satiety:77,Exp:123} &&
        pet.Single(p=>p.Slot==1001).Name=="skin","identity, growth, skin");
    await Deny(a,100,Name(65,0,"新月"),tick);
    await Op(b,44,Use(216,25,7));Check(Ack(b,44),"pet supply dialog");
    await Op(b,100,Name(216,7,"风铃"));
    Check(Ack(b,100)&&PetInventory.Read(b.Selected).Single(p=>p.Slot==216).Serial==1 && Qty(b,25)==2,"pet bag card spent once");
    Pass("pet name and both card containers, no charge on open, same-area replication");

    byte[] Forge(int slot,int source,byte mode=1)=>[0,..U(slot),..I(weapon),..U(source),..I(0),mode];
    await Op(a,44,Use(66,490022742));
    Check(Ack(a,44) && Qty(a,490022742)==3,"forge dialog");
    await Deny(a,430,Forge(9,121,0));await Deny(a,430,Forge(9,65));
    await Op(a,430,Forge(9,66));ushort forgeSeq=tick;
    Check(Ack(a,430) && Qty(a,490022742)==2 && Frames(a,430,1).Single().Length==13,"portable C430");
    await Deny(a,430,Forge(9,66),forgeSeq);
    await Deny(a,80,[2,0,..U(9),..I(weapon),..U(66),255,255,..I(0),..I(0)],forgeSeq);
    a.Town=11;a.Area=1;a.X=1233;a.Y=198;
    await Op(a,430,Forge(9,121,0));
    Check(Ack(a,430) && Qty(a,3326)<500 && Qty(a,490022742)==2,"NPC forge energy only");
    Pass("forge C430 native / portable, invalid NPC, C80 duplicate");
    a.Town=6;a.Area=1;
    byte[] Option(int i,int target,byte option)=>[..U(67+i),..I(tools[i]),..U(target),..I(avatars[target]),option];
    await Deny(a,451,Option(0,1,1));await Deny(a,451,Option(0,0,255));
    for(int i=0;i<3;i++){
        byte choice=(byte)(i==2?2:1);
        await Op(a,44,Use(67+i,tools[i]));Check(Ack(a,44)&&Qty(a,tools[i])==2,"open free "+i);
        await Op(a,451,Option(i,i,choice));
        Check(Ack(a,451)&&Qty(a,tools[i])==1&&CharStore.GetAvatarInventory(a.Selected).Single(z=>z.Slot==i).Ability==choice &&
            Frames(a,14).Count>=2,"valid avatar grade "+i+" part="+GiftCatalog.AvatarSlot(avatars[i]));
        await Deny(a,451,Option(i,i,choice));
    }
    Pass("advanced, rare and artifact options, invalid grade and choice, no duplicate spend");
    var reopened=Open();
    Check(reopened.FindCharacter(1)==a.Selected&&reopened.FindCharacter(2)==b.Selected,"reload unchanged state");
    Check(JsonNode.Parse(a.Selected.StateJson)["preserve"]["legacy"].GetValue<string>()=="kept","unknown fields preserved");
    Check(reopened.FindCharacter(3).StateJson==outsider.StateJson,"outsider unchanged");
    Check(((byte[])Invoke(reopened,"WeeklyDungeons",a.Selected,null))[2]==15,"settings survive restart");
    Pass("reload, preserved unknown fields and uninvolved account");
    var guard=Login(5);
    var locked=guard.Selected;
    await Deny(guard,44,Use(9,25));await Deny(guard,44,Use(65,25));await Deny(guard,100,Name(65,0,"改名"));
    await Deny(guard,1016,Put(12,70,490710450));await Deny(guard,430,Forge(9,66));
    await Deny(guard,451,Option(0,0,1));await Deny(guard,451,Option(1,1,1));await Deny(guard,451,Option(2,2,2));
    guard.Phase="Dungeon";
    await Deny(guard,1015,[8]);await Deny(guard,451,Option(0,0,1));await Deny(guard,100,Name(216,7,"换名"));
    Check(guard.Selected==locked,"all denied without writes");
    var stack=Login(6);
    await Op(stack,1016,Put(12,65,490710450));Check(Ack(stack,1016),"stacking deposit");
    await Op(stack,1017,Take(12,490710450));
    Check(Ack(stack,1017) && Qty(stack,490710450)==1001 &&
        CharStore.GetInventory(stack.Selected).Count(v=>v.ItemId==490710450)==2,"preserve cap of 1000");
    await Op(stack,1015,[11]);await Op(stack,1016,Put(11,67,490709189));await Op(stack,1017,Take(11,490709189));
    Check(Ack(stack,1017)&&CharStore.GetInventory(stack.Selected).Count(v=>v.ItemId==490709189)==2,"separate non-stackable orbs");
    var afterRestore=Open();
    var savedView=Invoke(afterRestore,"AdventureSnapshot","team");
    var presetPacket=(byte[])Invoke(savedView,"PartiesPacket",new object[]{new[]{b.Selected}});
    Check(ToInt32(presetPacket,77+33)==0 && ToInt32(presetPacket,77+37)==1,"removed hero filtered, hire preserved");
    var stale=(CharRow)Invoke(afterRestore,"RenamePet",initial[0],(byte)0,65,"stale",(uint?)12345);
    Check(stale==null && afterRestore.FindCharacter(1)==a.Selected,"stale pet rollback");
    Pass("locking, expired and stacked outfits, dungeon rejection, full stacks and stale writes");
}
if(Environment.GetEnvironmentVariable("SIX_SNAPSHOT") is {Length:>0} snapshot)
{
    string other=Path.Combine(root,"snapshot");
    Directory.CreateDirectory(Path.Combine(other,"state"));
    string target=Path.Combine(other,"state/store.json");
    byte[] raw=File.ReadAllBytes(snapshot);
    File.WriteAllBytes(target,raw);
    var mirror=new CharStore(cfg,log,other);
    var older=JsonNode.Parse(raw)["Characters"].Deserialize<CharRow[]>();
    foreach(var prior in older)
    {
        var row=mirror.FindCharacter(prior.Id);
        Check(row==prior && Invoke(mirror,"CollectBoxes",row)!=null,"old collection safe");
        Check(Invoke(mirror,"WeeklyDungeons",row,null) is byte[] {Length:5} && Invoke(mirror,"WeeklyCharacters",row,(byte)1)!=null,"old weekly safe");
        var ledger=Invoke(mirror,"AdventureSnapshot",row.AccountId);
        Check(((byte[])Invoke(ledger,"PartiesPacket",mirror.ListCharacters(row.AccountId))).Length==807 && mirror.FindCharacter(prior.Id)==prior,"old account read only");
    }
    Check(File.ReadAllBytes(target).SequenceEqual(raw),"no implicit save migration");
    Pass("snapshot unchanged characters="+older.Length);
}
Console.WriteLine("PASS total "+count);