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
var root=Directory.CreateTempSubdirectory("multiplayer-ten-").FullName;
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
    using var pg=database?new TestSupport.TestDatabase("ten"):null;
    var provider=pg?.Cfg??cfg;
    var home=pg?.Root??root;
    var logger=pg?.Log??log;

    CharRow Player(int id,int slot,string name,int job=0)
    {
        var row=Row(id,job) with {AccountId=id==3?"foreign":id>4?"extra"+id:"team",Slot=slot,Name=name};
        var node=JsonNode.Parse(row.StateJson).AsObject();
        node["gold"]=30000000;
        node["completed_quests"]=new JsonArray(12384,12312,4840,5936,12217);
        node["preserve"]=new JsonObject{["legacy"]="kept"};
        node["inventory"]=JsonSerializer.SerializeToNode(new int[][]{
            [9,400170163,1],[10,400220163,1],[11,400270167,1],[12,100050897,1],
            [13,100051047,1],[14,100100934,1],[15,100250886,1],[16,100100938,1],[17,400350506,1],
            [18,100170667,1],[19,400300504,1],[20,100051051,1],
            [65,490021205,6],[66,490021213,2],[67,10325816,2],[68,490023508,1],[69,490022754,1],
            [70,10313457,1],[71,10316034,1],[72,490021465,1],[73,490704669,2],[74,490704668,1],
            [75,490025670,1],[76,490021206,1],[77,490021207,1],[78,10325829,1],[79,490704716,1],
            [121,10158700,120],[122,10312876,12],[123,10313061,70],[124,10316031,55],
            [125,490021192,73],[363,3033,800],[374,10158124,3]});
        node["avatar_inventory"]=JsonSerializer.SerializeToNode(new int[][]{[2,39032,3,0,1,0],[3,39085,3,0,1,0]});
        node["equipment_craft"]=JsonSerializer.SerializeToNode(new Dictionary<int,CharStore.CraftState>{
            [19]=new(400300504,Upgrade:3),[20]=new(100051051,Upgrade:5)
        });
        if(id==5)node["sort_lock"]=new JsonObject{["65"]=1,["67"]=1,["10"]=1,["12"]=1,["13"]=1,["363"]=1,["121"]=1,["262146"]=1};
        if(id==1)node["npc_favor_cn"]=new JsonObject{["3"]=new JsonObject{["points"]=29999,["day"]=1,["sent"]=5}};
        return row with{StateJson=node.ToJsonString()};
    }
    var initial=new[]{Player(1,0,"星月"),Player(2,1,"风",1),Player(3,0,"other"),Player(4,2,"无名",2),Player(5,0,"拒绝"),Player(6,0,"背包")};
    int day=(int)Invoke(typeof(CharStore),"AdventureServiceDay");
    var ledger=JsonSerializer.Serialize(new{Level=10,Capsules=29,Month=int.Parse(DateTime.UnixEpoch.AddDays(day).ToString("yyyyMM")),
      Points=new[]{0,0,0,500},Gabriel=new{Day=day,Opens=1,Item=10316619,Sold=false}});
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
    var table=ChannelTable.Load(channel,logger);
    var game=new GameServer(provider,db,logger,table:table);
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

    var guard=Login(5);
    async Task Restore(GameSession who){
        Clear();
        await (Task)Invoke(game,"RestoreTransferPanelsAsync",who.Stream,who);
    }
    void Town(GameSession who,byte town,byte area){who.Town=town;who.Area=area;}
    async Task OK(GameSession who,ushort cmd,byte[] body){
        await Op(who,cmd,body);
        Check(Ack(who,cmd),"accept "+cmd);
    }
    await Restore(a);
    Check(Frames(a,2071).Single()[0]==255 && Frames(a,733).Single()[0]==1 && Frames(a,1762).Single()[0]==2 &&
        Frames(a,1884).Single().Length==24 && db.FindCharacter(1)==original,"login panels read-only");
    byte[] Pattern(int x,int y,int z)=>[..U(x),..U(y),..U(z),..I(0),..U(66)];
    await Deny(guard,1902,Pattern(65,65,65));
    await Deny(a,1902,Pattern(76,76,76));
    await OK(a,1902,Pattern(65,65,65));
    Check(Qty(a,490021213)==1 && Qty(a,490021205)+Qty(a,490021206)+Qty(a,490021207)==6,"pattern balance");
    await Deny(a,1902,Pattern(65,65,65),tick);
    Pass("pattern conversion, duplicate slot, insufficient and replay");
    byte[] Change(int pos,int item,int tool)=>[0,..U(pos),..I(item),..U(tool)];
    await Deny(guard,874,Change(9,400170163,67));
    await Deny(a,874,Change(19,400300504,67));
    await OK(a,874,Change(9,400170163,67));
    Check(Qty(a,10325816)==1 && CharStore.GetCraftState(a.Selected)[9].Myth=="0300000000","set change");
    await OK(a,874,Change(17,400350506,78));
    Check(Qty(a,10325829)==0 && new long[]{400300508,400350510,400160185,400210186,400260192}.Contains(CharStore.GetCraftState(a.Selected)[17].Item),"specified set");
    Town(a,80,0);
    byte[] Draft(int left,int right,int size){
        var bytes=new byte[132];
        U(left).CopyTo(bytes,2);U(right).CopyTo(bytes,4);
        int[] pool=[400170163,400220163,400270167,400300504,400350506,400150172,400200172,400250178,400300505,400350507,400180178,400230176,400280183,400300506,400350508,400190156,400240156,400290162,400300507,400350509,400160185,400210186,400260192,400300508];
        for(int i=0;i<size;i++)I(pool[i]).CopyTo(bytes,12+4*i);
        return bytes;
    }
    await Deny(a,1903,Draft(10,10,6));
    await Deny(a,1903,Draft(10,11,5));
    await OK(a,1903,Draft(10,11,6));
    var notice=Frames(a,2071).Single();int result=ToInt32(notice,2);
    Check(notice[1]==1&&notice.Length==630&&result!=0 && Qty(a,400220163)==0 && Qty(a,400270167)==0,"paid preview");
    var reopened=Open();
    Check(((byte[])Invoke(typeof(CharStore),"OzmaDraftNotice",reopened.FindCharacter(1))).SequenceEqual(notice),"draft survives reload");
    a=Login(1);Town(a,80,0);
    await Restore(a);Check(Frames(a,2071).Single().SequenceEqual(notice),"reconnect same draw");
    var claim=new byte[132];claim[1]=1;
    var beforeClaim=Qty(a,result);
    await OK(a,1903,claim);
    Check(Qty(a,result)==beforeClaim+1 && Frames(a,2071).Single()[0]==255,"claim once");
    await Deny(a,1903,claim);
    Pass("Ozma set, paid preview, reconnect and single claim");
    await Deny(a,1908,Change(12,100050897,69));
    await Deny(guard,1908,Change(12,100050897,68));
    await OK(a,1908,Change(12,100050897,68));
    Check(Qty(a,490023508)==0&&Qty(a,100050897)==0&&CharStore.GetCraftState(a.Selected)[12].Myth.Length==10,"myth reroll");
    await OK(b,1908,Change(12,100050897,75));
    Check(Qty(b,490025670)==0,"tree ticket");
    Pass("two supported myth tickets, Blade Song exclusion and lock");
    byte[] Quest(int slot,int item,int other,int group)=>[..I(slot),..I(item),..I(other),..I(group)];
    Town(a,40,3);
    await Deny(a,1561,Quest(18,100170667,100220667,3));
    foreach(var q in new[]{(70,100170667,100220667,3,10313061),(71,100100843,100110791,4,10316031),(72,400170163,400150172,5,490021192)}){
        var (box,input,output,group,pay)=q;
        if(group==5)Town(a,80,0);
        byte[] open=[..U(box),..I(1),0,0,..I(input),0,0];
        var plan=GiftCatalog.Build(a.Selected,open,160,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await Op(a,160,open);
        var mark=CharStore.GetCraftState(a.Selected).Single(kv=>kv.Value.QuestSource==plan.Source);
        Check(mark.Value.Item==input&&mark.Value.PurifiedSoul,"quest item provenance "+group);
        await Deny(a,1561,Quest(mark.Key,input,output,group==5?4:5));
        await OK(a,1561,Quest(mark.Key,input,output,group));
        var after=CharStore.GetCraftState(a.Selected)[mark.Key];
        Check(after.QuestSource==plan.Source && after.Item==output && Qty(a,pay)==0&&Qty(a,10158124)==5-group,"quest exchange "+group);
        await Deny(a,1561,Quest(mark.Key,input,output,group));
    }
    Pass("all three choice boxes, source-bound exchanges and legacy denial");
    byte[] Fallen(params int[] positions)=>positions.SelectMany(pos=>U(pos).Concat(I((int)CharStore.GetInventory(a.Selected).Single(i=>i.Slot==pos).ItemId))).ToArray();
    Town(a,85,1);
    await Deny(a,1857,Fallen(13,14,15));
    await Deny(a,1857,Fallen(13,13,15,16));
    await OK(a,1857,Fallen(13,14,15,16));
    Check(Frames(a,1857,1).Single().Length==7,"fallen result");
    await OK(a,1857,Fallen(20));
    Pass("fallen gauge, duplicate slot and remodel grade");

    void Market(GameSession who){Town(who,31,3);who.X=873;who.Y=200;}
    byte[] Buy(int item,int n,byte type)=>[..I(item),..I(n),..I(-1),..I(476),type];
    byte[] Sell(int count)=>[..I(476),..I(-1),1,0,..U(121),..I(count),..I((121+count)*2)];
    Market(a); Market(b);Market(guard);
    await Deny(a,21,Buy(10158700,1,1));
    await OK(a,707,I(476));
    await OK(guard,885,I(476));
    await Deny(guard,21,Buy(10158700,1,1));
    await OK(a,21,Buy(10158700,1,1));
    Check(CharStore.GetGold(a.Selected)==30000000-8332 && Qty(a,10158700)==121,"gold debit");
    await Deny(a,21,Buy(10158700,1,1),tick);
    await OK(a,21,Buy(10158700,2,2));
    await OK(a,21,Buy(10158964,1,0));
    Check(Qty(a,10158700)==113 && Qty(a,10158964)==1 && Qty(a,10312876)==10,"ore and refine");
    await OK(a,22,Sell(79));
    await Deny(a,22,Sell(79),tick);
    Check(CharStore.GetGold(a.Selected)==30000000-8332+6666*79 && Qty(a,10158700)==34,"sale debit");
    await OK(b,885,I(476));
    await Deny(b,21,Buy(10158700,2798,1));
    await Deny(b,22,Sell(2));
    var sales=new[]{a,b}.Select(w=>Task.Run(()=>Invoke(db,"SellTerranium",w.Selected,new List<(byte,ushort,uint)>{(0,121,1)}))).ToArray();
    await Task.WhenAll(sales);
    Check(sales.Count(j=>j.Result!=null)==1,"concurrent sale limit");
    a=Login(1);b=Login(2);Market(a);Market(b);
    await OK(b,707,I(476));
    Check(ToInt32(Frames(b,707,1).Single(),29)==80,"persisted 80 stone account cap");
    await Deny(b,22,Sell(1));
    await Op(b,707,I(2));Check(Frames(b,707,1).Count>0,"existing shop count");
    await Deny(b,21,Buy(10158700,1,1));
    Pass("terranium prices, refine, NPC gate, daily caps and concurrent last sale");
    byte[] Dye(int source,int target)=>[..U(source),..U(target)];
    await Deny(guard,490,Dye(73,2));
    await Deny(a,490,Dye(74,2));
    await OK(a,490,Dye(73,2));
    Check(Qty(a,490704669)==1 && Frames(a,490,1).Single()[7]==24,"avatar dye color");
    await Deny(a,490,Dye(73,2));
    var dyes=Invoke(typeof(CharStore),"AvatarTints",a.Selected);
    var rowType=typeof(CharStore).Assembly.GetType("FreshRoot.AvatarTintRows");
    var plain=Packets.AvatarRow168(2,39032,3,0,0,0,new byte[20]);
    var colored=(byte[])Invoke(rowType,"Bag",plain,dyes);
    Check(colored.Length==plain.Length+4 && ToUInt16(colored,colored.Length-8)==24,"socket offsets");
    var unchanged=Packets.AvatarRow168(3,39085,3,0,0,0);
    Check(unchanged.SequenceEqual((byte[])Invoke(rowType,"Bag",unchanged,dyes)),"uncolored avatar layout");
    var swapped=CharStore.GetAvatarInventory(a.Selected).Select(it=>it with {Slot=it.Slot==2?3:2}).ToList();
    a.Selected=(CharRow)Invoke(db,"MoveAvatarWithTint",a.Selected,null,swapped,null,2,3);
    Check(a.Selected!=null && a.Selected.StateJson.Contains("\"avatar_dyes\":{\"3\""),"tint follows swap");
    a.Selected=db.SortAvatarInventory(a.Selected,0);
    Check(a.Selected!=null && a.Selected.StateJson.Contains("\"avatar_dyes\":{\"1\""),"tint follows sort");
    var move=Invoke(game,"MoveAvatarItemspace",a,(byte)1,(ushort)1,(byte)3,ushort.MaxValue,1u);
    Check((bool)Prop(move,"Ok"),"wear tinted "+move);
    a.Selected=db.FindCharacter(1);
    int worn=CharStore.GetWornAvatars(a.Selected).Single(v=>v.ItemId==39032).Slot;
    var painted=a.Selected;
    byte[] Scene()=> (byte[])Invoke(game,"UserInfo637For",a,(byte)2,true);
    byte[] Actor()=> (byte[])Invoke(game,"TownUserInfo549For",a);
    var town=Scene();var actor=Actor();
    var without=JsonNode.Parse(painted.StateJson).AsObject();without.Remove("avatar_dyes");
    a.Selected=painted with{StateJson=without.ToJsonString()};
    Check(town.Length==Scene().Length+4,"tinted peer scene");
    Check(actor.Length==Actor().Length+4,"tinted actor");
    a.Selected=painted;
    var off=Invoke(game,"MoveAvatarItemspace",a,(byte)3,(ushort)worn,(byte)1,(ushort)1,1u);
    Check((bool)Prop(off,"Ok"),"remove tinted "+off);
    a.Selected=db.FindCharacter(1);
    await OK(a,490,Dye(74,1));
    Check(Qty(a,490704668)==0&&!a.Selected.StateJson.Contains("avatar_dyes"),"wash");
    Pass("avatar tint, same color denial, sockets, swap, sorting and wash");
    var starts=new[]{a,b}.Select(p=>Task.Run(()=>Invoke(db,"AdventureAction",p.Selected,(ushort)1803,I(10316619),0L,false))).ToArray();
    await Task.WhenAll(starts);
    Check(starts.Count(x=>x.Result.GetType().GetField("Item1").GetValue(x.Result)!=null)==1 &&
        Qty(a,10316619)+Qty(b,10316619)==1,"one Gabriel winner");
    a=Login(1);b=Login(2);
    await Op(a,1800,[0]);Check(Frames(a,1884).Single()[16]==1,"sold flag visible");
    await Deny(a,1803,I(10316620));
    await Deny(a,1803,I(10316619));

    await Deny(b,1803,I(10316619));
    await OK(b,1804,[]);
    Check(Frames(a,1884).Count==1 && Frames(c,1884).Count==0,"shop close sync");
    await Deny(a,1803,I(10316619));
    await Deny(b,1804,[]);

    object Ledger()=>Invoke(db,"AdventureSnapshot","team");
    object Prop(object obj,string key)=>obj.GetType().GetProperty(key,flags).GetValue(obj);
    Check(((int[])Prop(Ledger(),"Points"))[3]==430,"70 token debit once");
    var gabriel=typeof(CharStore).Assembly.GetType("FreshRoot.AradGabriel");
    var offer=Prop(Ledger(),"Gabriel");
    offer.GetType().GetProperty("Opens").SetValue(offer,5);
    Check(!(bool)Invoke(gabriel,"Encounter",offer,day),"daily offer cap");
    offer.GetType().GetProperty("Item").SetValue(offer,10316619u);
    Invoke(gabriel,"RollOver",offer,day+7);
    Check((uint)Prop(offer,"Item")==0 && (int)Prop(offer,"Opens")==0,"shop weekly expiry");
    Pass("Gabriel shared shelf, token debit, sold state and close");
    byte[] Elite(int group,params int[] ids){
        var data=new byte[531]; U(group).CopyTo(data,13);Array.Fill(data,(byte)255,35,16);
        for(int n=0;n<ids.Length;n++)I(ids[n]).CopyTo(data,39+n*4);
        return data;
    }
    await Op(a,1718,Elite(1,2,4));
    Check(ToInt32(Frames(a,1762).Single(),40)==2&&Frames(b,1762).Count==1&&Frames(c,1762).Count==0,"elite save and same account");
    foreach(var invalid in new[]{Elite(1,3),Elite(1,2,2),Elite(1,1)}){
        await Op(a,1718,invalid);Check(ToInt32(Frames(a,1762).Single(),40)==2 && Frames(b,1762).Count==0,"elite reject");
    }
    await Op(a,1718,Elite(2,2));
    Check(ToInt32(Frames(a,1762).Single(),571)==-1,"no shared elite");
    await Deny(a,1810,U(1));
    a.GamePort=table.Endpoints.First(e=>e.Def.Type==74||e.Def.Type==71).Port;
    await OK(a,1810,U(1));
    Check(Frames(a,1382).Single()[3]==2 && Frames(a,1887).Single().SequenceEqual(U(1)),"elite actor detail");
    a.DungeonId=9650; Invoke(game,"RecordEliteEntry",a);
    a.DungeonId=0;a.GamePort=0;
    await Op(a,1718,Elite(1));await Op(a,1718,Elite(2,2));
    Check(ToInt32(Frames(a,1762).Single(),571)==-1,"deployed members bound for day");
    Pass("elite parties, account and duplicate checks, APC actor data, daily assignment");
    byte[] Gift(int npc)=>[0,..I(npc),36,..U(363)];
    byte[] Color(int npc)=>[1,..I(npc),1,2,17];
    Town(a,39,0);Town(b,39,0);Town(guard,39,0);
    await Deny(a,806,Gift(1));await Deny(guard,806,Gift(3));await Deny(b,806,Color(3));
    await OK(a,806,Gift(3));
    await Deny(a,806,Gift(3),tick);
    await OK(a,806,Color(3));
    for(int n=0;n<4;n++)await OK(a,806,Gift(3));
    await Deny(a,806,Gift(3));await OK(b,806,Gift(3));
    Check(Qty(a,3033)==300 && Qty(b,3033)==700,"separate gifts");
    var favTasks=(HashSet<int>)Prop(Ledger(),"FavorTasks");
    Check(favTasks.Contains(77),"account close milestone");
    await Restore(a);
    var fav=Frames(a,733).Single();
    Check(fav[9]==5 && fav[10]==1 && fav[11]==2 && fav[12]==17,"reloaded favor and dye");
    Check(db.FindCharacter(3)==outsider && db.FindCharacter(1).StateJson.Contains("legacy"),"other account and unknown fields");
    Pass("NPC daily limits, dyes, account milestones and unrelated rows");

    var npcId=3;var oldA=a.Selected;
    var argsA=new object[]{oldA,(uint)39,(uint)0,npcId,(byte)36,(ushort)363,"",(byte)0};
    Check(Invoke(db,"GiveNpcGift",argsA)==null && db.FindCharacter(1)==oldA,"sixth present");
    var outsiderBefore=db.FindCharacter(3);
    a.Phase="Dungeon";
    foreach(ushort op in new ushort[]{1902,874,1903,1908,1561,1857,490,1803,1804,1718,1810,806})
        await Deny(a,op,[]);
    a.Phase="Town";
    Check(db.FindCharacter(3)==outsiderBefore,"foreign account unchanged");
    var spare=Login(6);Town(spare,80,0);
    await OK(spare,1903,Draft(10,11,6));
    var draftNotice=Frames(spare,2071).Single();
    var state=JsonNode.Parse(spare.Selected.StateJson);
    var bagFull=CharStore.GetInventory(spare.Selected);
    foreach(int slot in Enumerable.Range(9,56))
        if(!bagFull.Any(g=>g.Slot==slot))bagFull.Add((slot,400350510,1));
    state["inventory"]=JsonSerializer.SerializeToNode(bagFull.Select(k=>new long[]{k.Slot,k.ItemId,k.Count}));
    CharRow Commit(CharRow row,JsonNode state)=>(CharRow)Invoke(db,"CommitCharacterState",row,state.ToJsonString(),0,null,0,0);
    spare.Selected=Commit(spare.Selected,state);
    await Deny(spare,1903,claim);
    Check(Frames(spare,2071).Single().SequenceEqual(draftNotice),"full bag keeps draft");
    var stateA=JsonNode.Parse(a.Selected.StateJson);
    var oldB=b.Selected;
    var stateB=JsonNode.Parse(oldB.StateJson);
    stateB["preserve"]["legacy"]="updated";
    b.Selected=Commit(oldB,stateB);
    Check(Invoke(db,"ConvertOzmaPatterns",oldB,Pattern(65,65,65),(ushort)0,0u)==null &&
        db.FindCharacter(2)==b.Selected,"stale client cannot consume pattern");
    Pass("full bag preserves draft, stale writes, dungeon denial and concurrency");
}
if(Environment.GetEnvironmentVariable("TEN_SNAPSHOT") is {Length:>0} snapshot)
{
    string folder=Path.Combine(root,"old");
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    string file=Path.Combine(folder,"state/store.json");
    var bytes=File.ReadAllBytes(snapshot);File.WriteAllBytes(file,bytes);
    var old=new CharStore(cfg,log,folder);
    var roster=JsonNode.Parse(bytes)["Characters"].Deserialize<CharRow[]>();
    foreach(var item in roster){
        Check(old.FindCharacter(item.Id)==item,"old character");
        Check(Invoke(typeof(CharStore),"AvatarTints",item)!=null && Invoke(typeof(CharStore),"NpcRelationships",item)!=null,"read old colors and relationships");
        Check(((byte[])Invoke(typeof(CharStore),"OzmaDraftNotice",item)).Length==630 &&
            Invoke(old,"TerraniumUsage",item)!=null && Invoke(old,"EliteParties",item.AccountId)!=null,"read old panels");
        Check(old.FindCharacter(item.Id)==item,"unchanged on read");
    }
    Check(File.ReadAllBytes(file).SequenceEqual(bytes),"file unchanged");
    Pass("read-only existing snapshots characters="+roster.Length);
}
Console.WriteLine("PASS total "+count);
