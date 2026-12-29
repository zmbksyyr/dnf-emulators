using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var cfg=new AppConfig{CareerPvfOnly=!args.Contains("--full")};
cfg.Database.Host="127.0.0.1"; cfg.Database.Port=1;
var channels=Path.GetFullPath("channel_info_s100.etc");
var root=Directory.CreateTempSubdirectory("InventoryChecks-").FullName;
Directory.SetCurrentDirectory(root);
Directory.CreateDirectory("state");
Console.WriteLine("AUDIT "+root);
var log=new FileLog(root);
bool offline=args.Contains("--offline");
if(!PvfResources.Initialize(cfg,null,root) && !offline)throw new Exception("Set PVF_PATH to the deployed dual-career archive");
void Check(bool x,string msg){if(!x)throw new Exception("FAIL "+msg);}
CharRow Row(int id,int job,params long[][] bag){
    var node=JsonNode.Parse(CharStore.NewState(job,100,53)).AsObject();
    node["tutorial_finished"]=true;
    node["inventory"]=JsonSerializer.SerializeToNode(bag);
    node["preserved"]="yes";
    return new(id,"inv"+id,0,"测试"+id,100,job,node.ToJsonString());
}
var full=Enumerable.Range(121,24).Select(x=>new long[]{x,3166,3}).ToArray();
var rows=new[]{
    Row(1,5,[3,490710281,8],[66,490706388,4],[67,490706389,15],[68,490986000,2],[69,400400805,1],
        [70,10421979,1],[121,490710315,1],[122,10313057,10],[123,490710281,1]),
    Row(2,14,[..full,[65,490710281,3],[66,490709283,1]]),
    Row(3,5,[65,490710689,3],[66,490706389,1]),
    Row(4,14,[65,490709283,1]),Row(5,3),Row(6,5,[65,490986201,1]),Row(7,14,[65,490986202,1])
};
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=rows,NextCharId=8}));
var store=new CharStore(cfg,log,root);
var service=new GameServer(cfg,store,log,table:ChannelTable.Load(channels,log));
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
var peers=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(service);
GameSession Session(int n){
    var row=store.FindCharacter(n);
    var p=new GameSession{Account=row.AccountId,Selected=row,Stream=new MemoryStream(),Town=38,Area=1,Phase="Town",
        Authed=true,GamePort=20012,Roster=store.ListCharacters(row.AccountId),BackpackInitSent=true};
    p.AcceptedQuests.AddRange(CharStore.GetAcceptedQuests(row));peers[n]=p;return p;
}
var dispatch=typeof(GameServer).GetMethod("DispatchAsync",flags);
async Task<byte[]> Op(GameSession s,ushort op,params byte[] body){
    var wire=(MemoryStream)s.Stream;wire.SetLength(0);
    await (Task)dispatch.Invoke(service,[wire,s,"test",op,body]);
    return wire.ToArray();
}
byte[][] Notices(byte[] wire,int op){
    var bodies=new List<byte[]>();
    for(int off=0;off<wire.Length;){
        int size=ToInt32(wire,off+3);
        Check(size>=16&&off+size<=wire.Length,"packet size");
        if(wire[off]==0&&ToUInt16(wire,off+1)==op)bodies.Add(wire[(off+16)..(off+size)]);
        off+=size;
    }
    return bodies.ToArray();
}
var saved=store.NormalizeMaterialSlots(store.FindCharacter(1));
var bag=CharStore.GetInventory(saved);
Check(bag.Where(x=>x.ItemId is 490710281 or 490706388 or 490706389).All(x=>x.Slot is >=121 and <=176)
    &&bag.Where(x=>x.ItemId==490710281).Sum(x=>x.Count)==9 && bag.Single(x=>x.ItemId==490706389).Count==15
    &&bag.Single(x=>x.ItemId==490706388).Count==4 && bag.Single(x=>x.ItemId==490710315).Slot is >=65 and <=120
    &&bag.Single(x=>x.ItemId==10421979).Slot is >=289 and <=360 && bag.Single(x=>x.ItemId==10313057).Slot==122
    &&bag.Select(x=>x.Slot).Distinct().Count()==bag.Count && saved.StateJson.Contains("preserved"),"old bag");
var stones=CharStore.GetTalismanItems(saved);
Check(stones.Count(x=>x.Item==490986000 && x.Slot>=80)==2 && stones.Single(x=>x.Item==400400805).Slot<80
    && !bag.Any(x=>x.ItemId is 490986000 or 400400805) && store.NormalizeMaterialSlots(saved)==saved,"dedicated migration");
var blocked=store.FindCharacter(2);
Check(store.NormalizeMaterialSlots(blocked)==blocked,"leave full tab unchanged");
bool refused=false;
try{GiftCatalog.Build(blocked,[66,0,1,0,0,0],160,1800000000);}catch(InvalidDataException){refused=true;}
Check(refused && store.FindCharacter(2)==blocked,"full tab cannot consume box or stack onto misplaced item");
Console.WriteLine("PASS migration, quantities, full tab, no duplicate");
foreach(var (id,item,qty) in new[]{(3,490706389,2),(4,490709286,1)}){
    var s=Session(id);
    var result=await Op(s,160,65,0,(byte)qty,0,0,0);
    var now=CharStore.GetInventory(s.Selected);
    Check(now.Any(x=>x.ItemId==item && x.Slot>=121 && x.Slot<=176 && x.Count==(id==3?2:3))
        &&Notices(result,14).Any(p=>p.Length==156&&ToUInt16(p,3)>=121&&ToUInt16(p,3)<=176&&ToUInt32(p,5)==item),
        "box "+id+" "+string.Join(",",now));
}
Console.WriteLine("PASS single and batch C160, inventory delta N14");
Check(!CharStore.IsRune(10600641)&&CharStore.IsRune(490022310)&&!CharStore.IsTalisman(400400999),"invalid category");
var mail=typeof(CharStore).GetMethod("PlanMailItem",BindingFlags.NonPublic|BindingFlags.Static);
var blank=Row(90,5);
foreach(int id in Enumerable.Range(490986000,200).Concat(Enumerable.Range(400400800,40))
    .Concat(Enumerable.Range(10407330,14)).Concat(Enumerable.Range(10407347,3)).Concat(Enumerable.Range(10421963,17))){
    bool rune=id>=490986000,stone=id is >=400400800 and <=400400839;
    Check(CharStore.IsRune(id)==rune && CharStore.IsTalisman(id)==stone,"dedicated type "+id);
    if(!offline && stone){
        var m=CharStore.FindTalisman((uint)id); int ix=id-400400800;
        Check(m.HasValue && m.Value.Jobs.Contains(ix%10<5?"at gunner":"at priest") &&
            m.Value.Grows.Contains(5) && m.Value.Level==(ix<20?95:100) && m.Value.Rarity==(ix<10||ix>=30?3:2),"stone pool "+id);
    }
    var received=(CharRow)mail.Invoke(null,[blank,(long)id,1L,null,false]);
    Check(received!=null,"delivery "+id);
    if(rune||stone){
        var entry=CharStore.GetTalismanItems(received).Single();
        Check(entry.Item==id && entry.Slot==(rune?80:0)&&entry.Sockets.Length==3 && !CharStore.GetInventory(received).Any(),"special "+id);
    }else Check(CharStore.GetInventory(received).Single().Slot==289 && (offline||CharStore.IsEmblemItem(id)),"emblem "+id);
}
if(!offline)foreach(int id in new[]{6,7}){
    var p=Session(id);
    long box=id==6?490986201:490986202;
    Check(CharStore.CategoryRange(box)==(65,120),"unopened box");
    bool wrong=false;
    try{GiftCatalog.Build(Row(91,id==6?14:5,[65,box,1]),[65,0,1,0,0,0],160,1800000000);}catch(InvalidDataException){wrong=true;}
    Check(wrong,"wrong job");
    var packet=await Op(p,160,65,0,1,0,0,0);
    var awarded=CharStore.GetTalismanItems(p.Selected).Single();
    uint low=id==6?400400800u:400400805u;
    Check(awarded.Item>=low&&awarded.Item<low+5&&awarded.Slot<80&&!CharStore.GetInventory(p.Selected).Any()&&
        Notices(packet,13).Any(x=>x[0]==46),"career award "+id);
}
Console.WriteLine("PASS 200 runes, 40 talismans, 34 emblems"+(offline?"":" and both job boxes"));
if(!offline){
    using var arc=Serve100.GameWorld.NativePvf100.PvfArchive.Open(PvfResources.SourcePath);
    var script=arc.ReadText(arc.Find("live/event/univ/2022/0308_7thanniversarytown/quest/event_quest_1.qst"));
    Check(PvfParse.Ints(PvfParse.Section(script,"go guide")).SequenceEqual(new[]{38,1,500000172,-1})&&
        PvfParse.Int(script,"complete npc index")==500000173&&PvfParse.Int(script,"int data")==500000173,
        "guide at portal and completion in village");
}
var hero=Session(5);
Task<byte[]> Quest(ushort op,ushort q)=>Op(hero,op,[..GetBytes(op),..GetBytes(q),0,0]);
bool Active(byte[] b,ushort q)=>Notices(b,561).Any(x=>Enumerable.Range(0,ToInt32(x)).Any(i=>ToUInt16(x,4+6*i)==q));
Task<byte[]> Move(uint town,byte area,ushort x,ushort y)=>Op(hero,36,[..GetBytes(town),area,..GetBytes(x),..GetBytes(y),5]);
var accept=await Quest(31,9758);
Check(hero.AcceptedQuests.Contains(9758u)&&Active(accept,9758),"outside directions");
await Quest(33,9758);
Check(NpcQuests.Remaining(hero.Selected,9758)==1,"outside cannot finish");
await Move(156,0,697,378);
Check(hero.Town==156 && hero.Area==0,"village");
await Move(38,1,450,234);
Check(CharStore.GetAcceptedQuests(hero.Selected).Contains(9758u),"leave keeps progress");
await Move(156,0,697,378);
Check(hero.AcceptedQuests.Contains(9758u),"reenter");
await Quest(33,9758);await Quest(34,9758);
hero.X=594;hero.Y=237;
Check(Active(await Quest(31,9759),9759),"second step");
await Quest(33,9759);await Quest(34,9759);await Quest(34,9759);
Check(new uint[]{9758,9759}.All(CharStore.GetCompletedQuests(hero.Selected).Contains)
    &&CharStore.GetInventory(hero.Selected).Single(x=>x.ItemId==490025698).Count==14,"both quest rewards, no replay");
Console.WriteLine("PASS world tree directions, leave and reenter, two conversations, reward x14");
