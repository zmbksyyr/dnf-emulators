using FreshRoot;
using Npgsql;
using System.Text.Json;
using System.Reflection;
using System.Collections.Concurrent;
using TestSupport;

// The routing checks below need an actual V34 client PVF, including on a
// machine whose default working directory has no adjacent client.
if(args.Length>0)Environment.SetEnvironmentVariable("PVF_PATH",Path.GetFullPath(args[0]));
else if(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PVF_PATH")) &&
        File.Exists("../DNF_SEASON4_OB_V34.1.6.0/Script.pvf"))
    Environment.SetEnvironmentVariable("PVF_PATH",Path.GetFullPath("../DNF_SEASON4_OB_V34.1.6.0/Script.pvf"));
if(!PvfResources.Initialize(new AppConfig(),null,Directory.GetCurrentDirectory()))
    throw new FileNotFoundException("WorkshopChecks needs Script.pvf as argument or PVF_PATH");
using var db=new TestDatabase("workshop");
var root=db.Root;
CharRow Hero(int id,int job,int[][] inventory,int gold=500000)=>new(id,"local"+id,0,"hero"+id,100,0,
    JsonSerializer.Serialize(new{level=100,job=0,gold,inventory,equipment=new[]{new[]{13,100060745}},expert_job_type=job,expert_job_level=job==1?4:1,expert_job_exp=job==1?246:0,expert_job_durability=295}));
var a=Hero(1,2,[[9,100060745,1],[66,2600463,1],[65,2600137,2],[233,2610024,2],[121,3166,20]]);
var b=Hero(2,1,[[65,2600414,2],[67,2683177,2],[9,100060745,1],[10,100260712,1],[66,10015130,1],[233,3714,2],[234,2610040,3],[121,3227,200],[122,3166,200],[123,3167,200]]);
var c=Hero(3,3,[[9,100060745,1]],1000);
var d=Hero(4,4,[[65,2600146,1]]);
var cfg=db.Cfg;
db.Seed(a,b,c,d);
CharStore Open()=>db.Open();
var store=Open();
void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
void Deny(Action action,string name){try{action();}catch(InvalidOperationException){Check(true,name);return;}throw new Exception(name);}
Check(QuestCatalog.Available(Hero(75,0,[],0)).Contains(8895u),"growth booster support quest 8895 offered");
Check(store.ProfessionAction(a,"learn",2600146)==null,"wrong job");
Check(store.ProfessionAction(a,"learn",2600137,sourceSlot:66)==null,"wrong recipe slot");
Check(Professions.Catalog.Value.Beads.Keys.All(GuildDungeon.Catalog.Value.BeadItems.Contains),"bead use coverage");
var learned=store.ProfessionAction(a,"learn",2600137,sourceSlot:65)!;
Check(learned!=null&&store.ProfessionAction(learned,"learn",2600137)==null,"learn once");
Check(store.ProfessionAction(learned,"craft",2600137,3)==null&&store.FindCharacter(1)==learned,"insufficient atomic");
a=store.ProfessionAction(learned,"craft",2600137,2)!;
Check(CharStore.GetInventory(a).Single(i=>i.ItemId==2610030).Count==2&&store.ProfessionAction(learned,"craft",2600137)==null,"craft two and stale");
Check(store.EnchantEquipment(b,65,0,10,0)==null&&store.EnchantEquipment(b,65,0,9,1)==null,"bad target/context");
Check(store.ExtractExpert(a,66,9,123)==null,"extraction stale slot");
a=store.ExtractExpert(a,66,9,100060745)!;
Check(a!=null&&CharStore.GetInventory(a).Any(i=>i.ItemId==2610024),"extraction");
var before=b;
b=store.EnchantEquipment(b,67,0,9,0)!;
Check(b!=null&&CharStore.GetCraftState(b)[9].EnchantCard==2683224&&store.EnchantEquipment(before,67,0,9,0)==null,"bead and stale");
Check(store.EnchantEquipment(b,67,0,9,0)==null,"duplicate bead");
Check(store.ProfessionAction(b,"learn",10015130)==null,"auto learned scroll");
b=store.MakeBead(b,10015130,233)!;
Check(CharStore.GetInventory(b).Any(i=>i.ItemId==2600414&&i.Count==3),"card to bead");
b=store.EnchantEquipment(b,233,3,14,0,10015130)!;
Check(b!=null&&CharStore.GetCraftState(b)[65549].EnchantCard==3714,"scroll card worn");
var project=typeof(GameServer).GetMethod("ProjectCraftPacket",BindingFlags.NonPublic|BindingFlags.Static)!;
byte[] Project(byte[] packet)=>(byte[])project.Invoke(null,[new GameSession{Selected=b},(byte)0,(ushort)14,packet])!;
Check(BitConverter.ToUInt32(Project(Packets.WornUpdate14(14,13,100060745)),17)==3714&&
    BitConverter.ToUInt32(Project(Packets.UpdateItem14(9,100060745,1)),17)==2683224,"packet bag and worn");
c=store.CommitDisassembly(c,[9],[(3037u,1u)]).Row;
foreach(var template in new[]{S100LogBytes.TownUserInfo637,S100LogBytes.DungeonOp2_637}){
    var summary=template.ToArray();
    ExpertJobs.FillSummary(summary,c);
    int pos=161+14*25+34;
    using var reader=new BinaryReader(new MemoryStream(summary));
    reader.BaseStream.Position=pos;
    reader.ReadUInt32();
    reader.ReadBytes(reader.ReadInt32());
    reader.ReadBytes(3);
    reader.ReadUInt32();
    reader.ReadBytes(reader.ReadInt32());
    reader.ReadUInt32();reader.ReadUInt16();reader.ReadUInt32();reader.ReadBytes(3);
    Check(reader.BaseStream.Position==577 && reader.ReadByte()==3 && reader.ReadUInt32()==1 && summary[..577].SequenceEqual(template[..577]) && summary[582..].SequenceEqual(template[582..]),"summary job and disjoint experience");
}
Check(ExpertJobs.Info(c).SequenceEqual(new byte[]{0,3,1,0,0,0,39,1,0,0}),"machine level and durability");
Check(ExpertJobs.Info(a)[1]==2&&ExpertJobs.Info(a).Length==3+4*ExpertJobs.Info(a)[2],"alchemy recipe packet");
c=store.ProfessionAction(c,"repair",0)!;
Check(CharStore.GetGold(c)==833,"repair");
d=store.ProfessionAction(d,"learn",2600146)!;
Check(d!=null&&ExpertJobs.Info(store.ProfessionAction(d,"abandon",4)!).SequenceEqual(new byte[]{1,0}),"doll recipe and reset");
d=store.FindCharacter(4)!;
Deny(()=>store.GuildAction(c,"create",text:"公会"),"insufficient guild gold");
store.GuildAction(a,"create",text:"测试公会");
a=store.FindCharacter(1)!;
Check(CharStore.GetGold(a)==200000,"create debit");
Deny(()=>store.GuildAction(b,"create",text:"测试公会"),"unique guild");
store.GuildAction(b,"apply",1);
Deny(()=>store.GuildAction(b,"approve",1,2),"no self approval");
store.GuildAction(a,"approve",1,2);
store.GuildAction(a,"promote",1,2);
store.GuildAction(b,"invite",1,3);
store.GuildAction(c,"accept",1);
Deny(()=>store.GuildAction(b,"kick",1,1),"protect master");
store.GuildAction(c,"attend");
Deny(()=>store.GuildAction(c,"attend"),"daily attendance");
store.GuildAction(b,"donate",amount:10000);
Deny(()=>store.GuildAction(b,"donate",amount:10000),"stale donation");
b=store.FindCharacter(2)!;
Deny(()=>store.GuildAction(b,"deposit",target:3714,amount:1),"reject card cargo");
store.GuildAction(b,"deposit",target:2600414,amount:1);
Deny(()=>store.GuildAction(c,"withdraw",target:2600414,amount:1),"member withdrawal denied");
store.GuildAction(a,"withdraw",target:2600414,amount:1);
a=store.FindCharacter(1)!;
Check(CharStore.GetInventory(a).Any(i=>i.ItemId==2600414)&&((Guild)store.GuildAction(a,"info")).Cargo.Count==0,"guild warehouse");
Deny(()=>store.GuildAction(a,"withdraw",target:2600414,amount:1),"no double withdrawal");
store.GuildAction(a,"transfer",target:2);
store.GuildAction(a,"leave");
store=Open();b=store.FindCharacter(2)!;
var g=(Guild)store.GuildAction(b,"info");
Check(g.Master==2&&g.Members.Count==2&&g.Funds==10000&&g.Members[2].Contribution==10&&CharStore.GetGold(b)==490000,"guild restart and funds");
Check(CharStore.GetCraftState(b)[9].EnchantCard==2683224,"enchants persisted");
store.GuildAction(d,"create",text:"第二公会");
d=store.FindCharacter(4)!;
store.GuildAction(d,"disband",text:"第二公会");
Deny(()=>store.GuildAction(d,"info"),"disband");
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var log=new FileLog(root);
var game=new GameServer(cfg,store,log);
var host=new AuthHttpHost(store,log,new AuthPending(),game);
store.CreateAccount("local2","fixture-2");
async Task<string> Http(string verb,string json="")
{
    using var listener=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
    listener.Start();
    var ep=(System.Net.IPEndPoint)listener.LocalEndpoint;
    using var client=new HttpClient(new HttpClientHandler{UseProxy=false});
    string url=$"http://127.0.0.1:{ep.Port}/workshop";
    var request=verb=="GET"?client.GetAsync(url):client.PostAsync(url,new StringContent(json,System.Text.Encoding.UTF8,"application/json"));
    var socket=await listener.AcceptTcpClientAsync();
    await (Task)typeof(AuthHttpHost).GetMethod("HandleAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(host,[socket,CancellationToken.None])!;
    return await (await request).Content.ReadAsStringAsync();
}
Check((await Http("GET")).Contains("阿拉德工坊"),"page load");
async Task<bool> Api(int cid,string module,string action,string pw="fixture-2")
{
    var r=await Http("POST",JsonSerializer.Serialize(new{characterId=cid,module,action,account="local2",password=pw}));
    using var doc=JsonDocument.Parse(r);
    return doc.RootElement.GetProperty("ok").GetBoolean();
}
Check(await Api(2,"characters","list")&&await Api(2,"workshop","info")&&await Api(2,"guild","info"),"owner access");
Check(!await Api(1,"workshop","info")&&!await Api(2,"workshop","info","wrong")&&!await Api(2,"gold","info"),"account isolation and module restriction");
Check(!store.DeleteCharacter(b.AccountId,b.Id),"guild owner protected");
var info=JsonDocument.Parse(await Http("POST",JsonSerializer.Serialize(new{characterId=2,module="workshop",action="info",account="local2",password="fixture-2"})));
var rev=info.RootElement.GetProperty("result").GetProperty("revision").GetString();
string request=JsonSerializer.Serialize(new{characterId=2,module="guild",action="donate",account="local2",password="fixture-2",revision=rev,amount=1000});
Check(JsonDocument.Parse(await Http("POST",request)).RootElement.GetProperty("ok").GetBoolean(),"page write");
Check(!JsonDocument.Parse(await Http("POST",request)).RootElement.GetProperty("ok").GetBoolean()&&CharStore.GetGold(store.FindCharacter(2))==489000,"page stale revision");
var machine=Hero(5,3,[[9,100060745,1]]);
var lesson=System.Text.Json.Nodes.JsonNode.Parse(machine.StateJson)!.AsObject();
lesson["accepted_quests"]=new System.Text.Json.Nodes.JsonArray(10021);
lesson["completed_quests"]=new System.Text.Json.Nodes.JsonArray(2710,10020);
machine=machine with{StateJson=lesson.ToJsonString()};
using var machineDb=new TestDatabase("workshop_machine");
machineDb.Seed(machine);
var machineStore=machineDb.Open();
var used=machineStore.CommitDisassembly(machine,[9],[(3037u,1u)],true).Row;
Check(BitConverter.ToUInt32(ExpertJobs.Info(used),6)==294,"machine durability");
Check(!CharStore.WisdomReady(machine,10021)&&CharStore.WisdomReady(used,10021)&&BitConverter.ToUInt32(Packets.ActiveQuestList([10021],used),6)==0,"disassembly lesson progress");
Check(machineStore.FinishWisdom(used,10021)!=null&&machineStore.FinishWisdom(used,10021)==null,"disassembly lesson once");
Check(Professions.Catalog.Value.Recipes.Count==341&&Professions.Catalog.Value.Tools.Count==18&&Professions.Catalog.Value.BeadOutput.Count==574,"PVF tables");
var guildMaps=GuildDungeon.Catalog.Value;
Check(guildMaps.Layouts.Length==6&&guildMaps.Rooms.Count==41&&guildMaps.Rooms.Values.Sum(r=>r.Length)==277,"guild PVF");
foreach(var l in guildMaps.Layouts)
{
    Check(Packets.DungeonFirstRoom(l.Id)==l.First&&Packets.DungeonRooms(l.Id).Length==l.Rooms.Length,"guild layout "+l.Id);
    foreach(var r in l.Rooms)
    {
        var room=Packets.RoomAt(l.Id,r.X,r.Y);
        if(room.MapId!=r.Id)throw new Exception("bad route "+l.Id+" map "+r.Id);
        var actors=GuildDungeon.Placements(r.Id,68);
        var wire=Packets.StartMap(r.Id,1,null,0,actors);
        if(wire[18]!=actors.Length||wire.Length!=23+22*actors.Length||actors.Any(v=>v.Item3!=68))throw new Exception("guild room "+r.Id);
    }
    var boss=guildMaps.Rooms[l.Boss].Single(m=>m[3]==3);
    var sess=new GameSession{DungeonId=l.Id,MapId=l.Boss};
    Check(!GuildDungeon.BossDefeated(sess),"no false Boss "+l.Id);
    sess.KilledByMap[l.Boss]=[(uint)boss[0]];
    Check(GuildDungeon.BossDefeated(sess),"guild Boss "+l.Id);
}
b=store.FindCharacter(2)!;
store.GuildAction(b,"dungeon-clear",amount:8500,clearTime:12345);
Deny(()=>store.GuildAction(b,"dungeon-clear",amount:8500,clearTime:12345),"guild replay");
Check(((Guild)store.GuildAction(b,"info")).Mileage==10,"guild mileage");
using var stallsDb=new TestDatabase("workshop_stalls");
var seller=Hero(10,1,[]);
var customer=Hero(11,2,[[9,100060745,1],[10,100260712,1],[233,3714,1],[122,3227,10],[124,3167,10],[65,2600029,2]]);
var mechanic=Hero(12,3,[]);
stallsDb.Seed(seller,customer,mechanic);
var shops=stallsDb.Open();
Check(shops.SetStall(customer,true,100)==null&&shops.SetStall(seller,true,10001)==null,"stall restrictions");
seller=shops.SetStall(seller,true,1000)!;
string offer=CharStore.ReadStall(seller).Token;
Check(shops.UseStall(customer,seller,offer,233,0,10,100260712)==null&&shops.FindCharacter(11)==customer,"wrong gear rollback");
var paid=shops.UseStall(customer,seller,offer,233,0,9,100060745)!;
Check(paid!=null&&CharStore.GetCraftState(paid)[9].EnchantCard==3714&&CharStore.GetGold(paid)==499000&&CharStore.GetGold(shops.FindCharacter(10))==501000,"atomic player enchant");
Check(shops.UseStall(customer,seller,offer,233,0,9,100060745)==null,"stall replay");
mechanic=shops.SetStall(mechanic,true,2000)!;
var offer2=CharStore.ReadStall(mechanic).Token;
var disassembled=shops.UseStall(paid,mechanic,offer2,0,0,10,100260712)!;
Check(disassembled!=null&&CharStore.GetGold(disassembled)==497000&&!CharStore.GetInventory(disassembled).Any(x=>x.Slot==10)&&CharStore.ReadStall(shops.FindCharacter(12)).Durability==294,"paid disassembly");
var doll=shops.UseDoll(disassembled,65,2600029,10000000)!;
Check(doll!=null&&shops.UseDoll(doll,65,2600029,10000001)==null&&guildMaps.Dolls[2600029].Apc==5405,"APC consume and cooldown");
Check(EquipmentEnchants.Equipped(b).Length==1&&guildMaps.Cards[3714][0]["attack speed"].Single()=="5","PVF enchant effects");

{
    using var personalDb=new TestDatabase("workshop_personal");
    int[] ids=[100110153,18400,10180,114010009,114030010,101040198,101040198,16915,10548];
    var client=Hero(1,3,ids.Select((item,i)=>new[]{i+9,item,1}).ToArray());
    personalDb.Seed(client);
    var testLog=personalDb.Log;
    var isolated=personalDb.Open();
    var server=new GameServer(personalDb.Cfg,isolated,testLog);
    using var wire=new MemoryStream();
    var local=new GameSession{Authed=true,Account=client.AccountId,Selected=client,Phase="Town",Stream=wire};
    var priv=BindingFlags.Instance|BindingFlags.NonPublic;
    var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",priv)!.GetValue(server)!;
    online[client.Id]=local;
    async Task RunMachine(string hex){
        wire.SetLength(0);
        await (Task)typeof(GameServer).GetMethod("HandleDisassembleAsync",priv)!.Invoke(server,[wire,local,Convert.FromHexString(hex),(ushort)235])!;
    }
    const string machineRequest="0100000909000B000E000F0011000A000C000D001000";
    foreach(string malformed in new[]{"020000010900","0100000209000900","01000001090000","010001010900","010000010800","0100000209001200"}){
        await RunMachine(malformed);
        Check(isolated.FindCharacter(1)==client,"C235 rejected without debit "+malformed);
    }
    await RunMachine(machineRequest);
    var saved235=isolated.FindCharacter(1)!;
    Check(!CharStore.GetInventory(saved235).Any(x=>x.Slot>=9&&x.Slot<=17)&&CharStore.GetInventory(saved235).Any(x=>x.ItemId==3037&&x.Count>=45)&&CharStore.GetGold(saved235)==500000,"C235 nine items and materials");
    Check(BitConverter.ToUInt32(ExpertJobs.Info(saved235),6)==286&&JsonDocument.Parse(saved235.StateJson).RootElement.GetProperty("expert_job_exp").GetInt32()==9,"C235 experience and wear");
    await RunMachine(machineRequest);
    Check(isolated.FindCharacter(1)==saved235,"C235 stale slots");

    // The client can send all selected equipment slots (9..64) in one request.
    foreach(int count in new[]{20,56}){
        var bag=Enumerable.Range(9,count).Select(slot=>new[]{slot,100060745,1}).ToArray();
        var batch=Hero(1,3,bag);
        personalDb.Seed(batch);
        isolated=personalDb.Open();
        server=new GameServer(personalDb.Cfg,isolated,testLog);
        local.Selected=batch;
        ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",priv)!.GetValue(server)!)[1]=local;
        var batchRequest=new List<byte>{1,0,0,(byte)count};
        foreach(var i in bag.Reverse())batchRequest.AddRange(BitConverter.GetBytes((ushort)i[0]));
        await RunMachine(Convert.ToHexString(batchRequest.ToArray()));
        var result=isolated.FindCharacter(1)!;
        Check(!CharStore.GetInventory(result).Any(i=>i.Slot is >=9 and <=64)
            && BitConverter.ToUInt32(ExpertJobs.Info(result),6)==295-count
            && CharStore.GetInventory(result).Any(i=>i.ItemId==3037&&i.Count>0),"C235 batch "+count);
    }
}

{
    using var shopDb=new TestDatabase("workshop_shop");
    var vendor=Hero(1,3,[],1000) with{StateJson="""{"level":100,"job":11,"expert_job_type":3,"expert_job_level":2,"expert_job_exp":115,"expert_job_durability":209,"gold":1000}"""};
    var buyer=Hero(2,0,[[9,100060745,1],[10,100060745,1]],500);
    // Reproduce the NPC's empty C236 and the live level-three 173/300 machine.
    var damaged=Hero(3,3,[],10000) with { StateJson="""{"level":100,"job":0,"gold":10000,"expert_job_type":3,"expert_job_level":3,"expert_job_exp":160,"expert_job_durability":173}""" };
    var depleted=Hero(4,3,[],10000) with { StateJson="""{"level":100,"job":0,"gold":10000,"expert_job_type":3,"expert_job_level":3,"expert_machine_level":1,"expert_job_durability":0}""" };
    var higher=Hero(5,3,[],60000) with { StateJson="""{"level":100,"job":0,"gold":60000,"expert_job_type":3,"expert_job_level":11,"expert_machine_level":8,"expert_job_durability":399}""" };
    shopDb.Seed(vendor,buyer,damaged,depleted,higher);
    var shoplog=shopDb.Log;var shopStore=shopDb.Open();var shopgame=new GameServer(shopDb.Cfg,shopStore,shoplog);
    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    var players=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(shopgame)!;
    GameSession Session(CharRow row)=>players[row.Id]=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    var shophost=Session(vendor);var shopcustomer=Session(buyer);
    async Task Send(GameSession s,ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(shopgame,[s.Stream,s,"local",op,body])!;
    Check(ExpertJobs.Info(vendor).SequenceEqual(new byte[]{0,3,2,0,0,0,209,0,0,0}),"Lv2 115/133 machine durability 209");
    await Send(shophost,590,[0,1,0,0,0,2,100,0,0,0,35,0,252,0,0,0]);
    Check(shophost.DisassemblyShop?.Fee==100 && shopcustomer.Stream.Length>0,"590 opens 525 nearby");
    await Send(shopcustomer,591,[1,0]);
    Check(shopcustomer.VisitingMachine==shophost.DisassemblyShop && shopcustomer.VisitingMachine.Entered(vendor,false)[2]==2,"591 enter Lv2");
    await Send(shopcustomer,235,[1,0,0,1,9,0]);
    Check(CharStore.GetGold(shopStore.FindCharacter(2))==400 && CharStore.GetGold(shopStore.FindCharacter(1))==1100 &&
          NativeDisassemblyShop.Durability(shophost.Selected)==208,"paid disassembly transfer");
    await Send(shophost,592,[]);
    await Send(shopcustomer,235,[1,0,0,1,10,0]);
    Check(shophost.DisassemblyShop==null && CharStore.GetGold(shopStore.FindCharacter(2))==400 && CharStore.GetInventory(shopStore.FindCharacter(2)).Any(x=>x.Slot==10),"592 close and deny stale guest");
    await Send(shophost,590,[0,1,0,0,0,2,255,255,255,255,35,0,252,0,0,0]);
    Check(shophost.DisassemblyShop==null,"reject invalid fee");
    var repairSession=Session(damaged);
    async Task RejectRepair(GameSession who,byte[] payload,string label){
        var before=shopStore.FindCharacter(who.Selected.Id);
        var sent=who.Seq;
        await Send(who,236,payload);
        Check(shopStore.FindCharacter(who.Selected.Id)==before&&who.Seq>sent,label);
    }
    await RejectRepair(shophost,[],"C236 insufficient funds");
    await RejectRepair(shopcustomer,[],"C236 non disassembler");
    await RejectRepair(repairSession,[1],"C236 malformed payload");
    repairSession.Phase="Dungeon";
    await RejectRepair(repairSession,[],"C236 dungeon rejected");
    repairSession.Phase="Town";
    await Send(repairSession,236,[]);
    Check(NativeDisassemblyShop.Durability(repairSession.Selected)==300&&CharStore.GetGold(repairSession.Selected)==1533&&repairSession.Seq==5,"C236 173/300 cost 8467 with ack, profession and wallet");
    Check(shopStore.FindCharacter(3)==repairSession.Selected,"C236 persisted");
    repairSession.Selected=damaged;
    await RejectRepair(repairSession,[],"C236 stale replay never charges twice");
    var zero=Session(depleted);
    await Send(zero,236,[]);
    Check(NativeDisassemblyShop.Durability(zero.Selected)==300&&CharStore.GetGold(zero.Selected)==0,"C236 zero durability exact fee");
    var high=Session(higher);
    await Send(high,236,[]);
    Check(NativeDisassemblyShop.Durability(high.Selected)==400&&CharStore.GetGold(high.Selected)==59875,"C236 actual repairSession rank 8 cap 400");
    Check(shopDb.Open().FindCharacter(3)==shopStore.FindCharacter(3),"C236 reload after repair");
}

// 统一附魔目录：PVF 礼包装备宝珠、随机称号宝珠、目标类型/品级/白名单校验。
using (var enchDb=new TestDatabase("enchant_catalog"))
{
    var hero=Hero(1,0,[
        [9,100344509,1],   // 辅助装备 稀有度 4
        [10,100344514,1],  // 辅助装备 稀有度 2
        [11,100150581,1],  // 护肩 稀有度 2
        [12,100150577,1],  // 护肩 稀有度 4
        [13,400330167,1],  // 称号（随机称号宝珠限定目标）
        [14,100331161,1],  // 称号（不在随机称号宝珠限定目标内）
        [65,490710447,2],  // 2022 新春礼包装备宝珠（辅助装备，卡片 490708173，稀有度 4+）
        [66,490710442,1],  // 装备宝珠（护肩，卡片 490708171，稀有度 4+）
        [67,490710445,1],  // 称号卡片宝珠（卡片 490708042）
        [69,490703763,1],  // 随机称号宝珠（表 10001，限定 400330167~170）
        [70,490703763,1],  // 同上，用于限定目标拒绝测试
        [63,2683177,1],    // 穿戴目标附魔用宝珠（护肩/上衣/下装，卡片 2683224）
        [71,490710814,1],  // 精灵的旋律称号宝珠[男法师]（表 10009，[usable job][all]，限定 400330435/436）
        [15,400330435,1],  // 对应限定称号
    ],100000);
    enchDb.Seed(hero);
    var chars=enchDb.Open();
    Check(EnchantCatalog.Data.Value.Beads.Count>3000,"enchant catalog size "+EnchantCatalog.Data.Value.Beads.Count);
    Check(EnchantCatalog.TryGet(490710447,out var gift)&&gift.Card==490708173&&gift.Types.Contains("support")&&gift.Rarities!=null&&!gift.Rarities.Contains(2),"gift support bead definition");
    Check(EnchantCatalog.TryGet(490703763,out var randomBead)&&randomBead.RandomTitle==10001&&randomBead.Limited.Contains(400330167L),"random title bead definition");
    var rejected=chars.EnchantWithBead(hero,65,0,10,0,out var whyRarity);
    Check(rejected==null&&whyRarity.Contains("rarity"),"gift bead rarity restriction: "+whyRarity);
    var afterGift=chars.EnchantWithBead(hero,65,0,9,0,out var whyGift);
    Check(afterGift!=null&&CharStore.GetCraftState(afterGift)[9].EnchantCard==490708173&&CharStore.GetInventory(afterGift).Single(i=>i.Slot==65).Count==1,"gift equipment enchant: "+whyGift);
    var wrongType=chars.EnchantWithBead(afterGift,66,0,9,0,out var whyType);
    Check(wrongType==null&&whyType.Contains("not in bead types"),"equipment type restriction: "+whyType);
    var lowShoulder=chars.EnchantWithBead(afterGift,66,0,11,0,out var whyShoulder);
    Check(lowShoulder==null&&whyShoulder.Contains("rarity"),"shoulder rarity restriction: "+whyShoulder);
    var goodShoulder=chars.EnchantWithBead(afterGift,66,0,12,0,out var whyShoulder2);
    Check(goodShoulder!=null&&CharStore.GetCraftState(goodShoulder)[12].EnchantCard==490708171,"shoulder enchant: "+whyShoulder2);
    var titleCard=chars.EnchantWithBead(goodShoulder,67,0,14,0,out var whyTitleCard);
    Check(titleCard!=null&&CharStore.GetCraftState(titleCard)[14].EnchantCard==490708042&&CharStore.GetCraftState(titleCard)[14].TitleTable==0,"title card enchant: "+whyTitleCard);
    var randomTitle=chars.EnchantWithBead(titleCard,69,0,13,0,out var whyRandom);
    Check(randomTitle!=null&&CharStore.GetCraftState(randomTitle)[13].TitleTable==10001&&CharStore.GetCraftState(randomTitle)[13].TitleOption>0&&CharStore.GetCraftState(randomTitle)[13].EnchantCard==0,"random title enchant: "+whyRandom);
    var badRandom=chars.EnchantWithBead(randomTitle,70,0,14,0,out var whyBadRandom);
    Check(badRandom==null&&whyBadRandom.Contains("limited list"),"random title target allowlist: "+whyBadRandom);
    // 随机称号表选项的 [job] token 不限制角色职业；[usable job][all]+限定称号即可附魔（110 LocalEquipmentCraft 无此校验）。
    var maleMageTitle=chars.EnchantWithBead(randomTitle,71,0,15,0,out var whyMaleMageTitle);
    Check(maleMageTitle!=null&&CharStore.GetCraftState(maleMageTitle)[15].TitleTable==10009&&CharStore.GetCraftState(maleMageTitle)[15].TitleOption>0,"random title table job token is not a restriction: "+whyMaleMageTitle);
    var worn=chars.EnchantWithBead(maleMageTitle,63,3,14,0,out var whyWorn);
    Check(worn!=null&&CharStore.GetCraftState(worn)[65549].Item==100060745&&CharStore.GetCraftState(worn)[65549].EnchantCard==2683224,"worn equipment enchant: "+whyWorn);
    var mode1Craft=CharStore.GetCraftState(worn);
    var mode1Seals=CharStore.GetUnsealed(worn);
    var mode1=Packets.Mode1WithEquipment(CharStore.GetEquipment(worn),S100LogBytes.TownUserInfo549,CharStore.GetWornAvatars(worn),mode1Seals,mode1Craft,CharStore.GetDurability(worn),CharStore.GetChangeAbility(worn));
    int mode1At=134;bool mode1Found=false;
    foreach(var eq in CharStore.GetEquipment(worn).OrderBy(x=>x.EquipSlot)){
        int mode1Len=Packets.Mode1RowLength(eq.EquipSlot,mode1Seals)+(mode1Craft.GetValueOrDefault(65536+eq.EquipSlot)?.Emblems?.Length??0)*4;
        if(eq.EquipSlot==13&&mode1At+mode1Len<=mode1.Length){
            var mode1Row=mode1.AsSpan(mode1At,mode1Len);
            Check(BitConverter.ToUInt32(mode1Row.Slice(22,4))==2683224&&mode1Row[26]==0,"Mode1 actor row carries worn enchant card");
            mode1Found=true;
        }
        mode1At+=mode1Len;
    }
    Check(mode1Found,"Mode1 worn row 13 present");
    // 宠物附魔走统一目录：旧 pet-beads.json（312 条）缺失的 10162406（creature，Limited 100990059..073，材料 10162410x20）。
    var petHero=Hero(2,0,[[65,10162406,1],[66,10162410,20],[67,490710447,1]],100000);
    petHero=petHero with{StateJson=PetInventory.Write(petHero.StateJson,new[]{new PetItem(0,100990059,1)})};
    var petNoMaterial=Hero(3,0,[[65,10162406,1],[67,490710447,1]],100000);
    petNoMaterial=petNoMaterial with{StateJson=PetInventory.Write(petNoMaterial.StateJson,new[]{new PetItem(0,100990059,1)})};
    var petWrongTarget=Hero(4,0,[[65,10162406,1],[66,10162410,20]],100000);
    petWrongTarget=petWrongTarget with{StateJson=PetInventory.Write(petWrongTarget.StateJson,new[]{new PetItem(0,100990481,1)})};
    enchDb.Seed(petHero,petNoMaterial,petWrongTarget);
    var petChars=enchDb.Open();
    var petNotCreature=petChars.EnchantPet(petHero,67,7,0,0,out var whyPetType);
    Check(petNotCreature==null&&whyPetType.Contains("are not creature"),"equipment bead rejected on pet target: "+whyPetType);
    var petMissing=petChars.EnchantPet(petNoMaterial,65,7,0,0,out var whyPetMaterial);
    Check(petMissing==null&&whyPetMaterial.Contains("insufficient materials"),"pet bead material requirement: "+whyPetMaterial);
    var petBadTarget=petChars.EnchantPet(petWrongTarget,65,7,0,0,out var whyPetTarget);
    Check(petBadTarget==null&&whyPetTarget.Contains("limited list"),"pet bead limited target: "+whyPetTarget);
    var petSaved=petChars.EnchantPet(petHero,65,7,0,0,out var whyPet);
    Check(petSaved!=null&&PetInventory.Read(petSaved).Single(p=>p.Slot==0).EnchantCard==10162451
        &&CharStore.GetInventory(petSaved).Where(i=>i.ItemId is 10162406 or 10162410).Sum(i=>i.Count)==0,"pet bead from unified catalog: "+whyPet);
}

// 统一 NPC 商店：规则全部来自 PVF 生成的 npc-shops.json.gz（价格/材料/限购），不再逐商店写死。
using (var shopDb=new TestDatabase("npc_shop"))
{
    var now=new DateTimeOffset(2026,12,17,19,0,0,TimeSpan.FromHours(8));
    var cubeHero=Hero(1,0,[[367,3037,10]],0);
    var shortHero=Hero(2,0,[[367,3037,4]],0);
    var goldHero=Hero(3,0,[],100);
    var otherShopHero=Hero(4,0,[],10);
    var aliasHero=Hero(5,0,[],10000);
    var multiHero=Hero(6,0,[[65,3027,10],[364,3034,10]],0);
    var limitHero=Hero(7,0,[[65,490709560,16]],0);
    var equipHero=Hero(8,0,[],3500);
    var fruitHero=Hero(9,0,[[65,490710872,8]],0);
    var legacyCoinHero=Hero(10,0,[[91,490707440,1000],[92,490708123,5]],0);
    var leafHero=Hero(11,0,[[65,490025698,1000]],0);
    var slotHero=Hero(12,0,[[78,490710872,5],[91,490709560,7]],0);
    var giftHero=Hero(13,0,[[65,490710872,16]],0);
    shopDb.Seed(cubeHero,shortHero,goldHero,otherShopHero,aliasHero,multiHero,limitHero,equipHero,fruitHero,legacyCoinHero,leafHero,slotHero,giftHero);
    var shop=shopDb.Open();
    Check(NpcShopCatalog.Current.Count>8000,"unified shop catalog loaded: "+NpcShopCatalog.Current.Count);
    Check(NpcShopCatalog.Current.IsAccountCommon(490710872),"Seria shop common material flag from shop script");

    var colored=shop.BuyNpcShop(cubeHero,2,15,3034,2,now);
    Check(colored!=null&&CharStore.GetGold(colored.Row)==0
        &&CharStore.GetInventory(colored.Row).Single(i=>i.ItemId==3034).Slot==364
        &&CharStore.GetInventory(colored.Row).Single(i=>i.ItemId==3034).Count==2
        &&CharStore.GetInventory(colored.Row).All(i=>i.ItemId!=3037),"Seria colored crystal costs 5 clear cubes per unit");
    Check(shop.BuyNpcShop(shortHero,2,15,3035,1,now)==null,"Seria colored crystal rejects insufficient clear cubes");
    var clear=shop.BuyNpcShop(goldHero,2,15,3037,1,now);
    // V34 Seria replaced two legacy shop entries. Test that the current
    // shop cannot charge for removed goods. Mr3Checks verifies the fallback.
    Check(NpcShopCatalog.Current.Find(2,15,3037)==null && clear==null &&
        shop.FindCharacter(goldHero.Id)==goldHero,"V34 Seria rejects unlisted clear cubes without charging");
    var other=shop.BuyNpcShop(otherShopHero,1,2,3175,1,now);
    Check(other!=null&&CharStore.GetGold(other.Row)==0
        &&CharStore.GetInventory(other.Row).Single(i=>i.ItemId==3175).Count==1,"unified catalog buys from other NPC shop");

    // 10319281 是客户端克隆条目，服务端仍统一发放 10312874。
    var alias=shop.BuyNpcShop(aliasHero,2,15,10319281,1,now);
    Check(NpcShopCatalog.Current.Find(2,15,10319281)==null && alias==null &&
        shop.FindCharacter(aliasHero.Id)==aliasHero,"V34 Seria rejects unlisted guide alias without charging");
    // 两组材料支付：[need material] 3027x10 + 3034x10。
    var multi=shop.BuyNpcShop(multiHero,5,5,10099377,1,now);
    Check(multi!=null&&CharStore.GetInventory(multi.Row).Any(i=>i.ItemId==10099377)
        &&CharStore.GetInventory(multi.Row).Where(i=>i.ItemId==3027).Sum(i=>i.Count)==0
        &&CharStore.GetInventory(multi.Row).Where(i=>i.ItemId==3034).Sum(i=>i.Count)==0,"unified shop pays two material pairs");

    // [purchase limit] account weekly 2：一次买满后再次购买被拒绝。
    var limitOk=shop.BuyNpcShop(limitHero,2,15,490709559,2,now);
    Check(limitOk!=null&&CharStore.GetInventory(limitOk.Row).Single(i=>i.ItemId==490709559).Count==2,"NPC shop purchase limit allows up to maximum");
    Check(shop.BuyNpcShop(limitHero,2,15,490709559,1,now)==null,"NPC shop purchase limit rejects over maximum");
    // C707 限购次数查询：100 客户端 4 张表（0/1 角色、2/3 账号），已购次数按账号累计投影到组2。
    var limitCounts=shop.GetNpcShopPurchaseCounts(limitOk.Row,2,now);
    var limit707=Packets.ShopPurchaseCounts707(limitCounts);
    Check(limitCounts.Any(c=>c.Group==2&&c.Product==490709559&&c.Purchased==2)
        &&limit707.Length==25&&limit707[0]==1&&BitConverter.ToInt32(limit707,9)==1
        &&BitConverter.ToInt32(limit707,13)==490709559&&BitConverter.ToInt32(limit707,17)==2,
        "C707 projects account purchase count into 4-table ACK");
    // 森中仙灵 玲珑徽章自选礼盒 490710885：脚本 account accumulate 1，重选角色后必须回 1/1。
    var giftBuy=shop.BuyNpcShop(giftHero,400001121,400000235,490710885,1,now);
    Check(giftBuy!=null&&CharStore.GetInventory(giftBuy.Row).Any(i=>i.ItemId==490710885),"Seria emblem gift box first purchase");
    Check(shop.BuyNpcShop(giftBuy!.Row,400001121,400000235,490710885,1,now)==null,"Seria emblem gift box account limit 1 rejects second purchase");
    var giftCounts=shop.GetNpcShopPurchaseCounts(giftBuy.Row,400001121,now);
    var gift707=Packets.ShopPurchaseCounts707(giftCounts);
    Check(giftCounts.Any(c=>c.Group==2&&c.Product==490710885&&c.Purchased==1)
        &&gift707.Length==25&&gift707[0]==1&&BitConverter.ToInt32(gift707,9)==1
        &&BitConverter.ToInt32(gift707,13)==490710885&&BitConverter.ToInt32(gift707,17)==1,
        "C707 projects emblem gift box account-limit count 1");
    // 回归：707 不能在 Dispatch 前被未央专用逻辑拦截（否则森中仙灵只回 17B 空表，界面显示 0/1）。
    var npcShopGame=new GameServer(shopDb.Cfg,shop,shopDb.Log);
    const BindingFlags npcFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var npcOnline=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",npcFlags)!.GetValue(npcShopGame)!;
    var npcSes=new GameSession{Authed=true,Selected=giftBuy.Row,Account=giftBuy.Row.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    npcOnline[npcSes.Selected.Id]=npcSes;
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",npcFlags)!.Invoke(npcShopGame,[npcSes.Stream,npcSes,"local",(ushort)707,BitConverter.GetBytes(400001121u)])!;
    var npcRaw=((MemoryStream)npcSes.Stream).ToArray();
    (byte Cls,ushort Op,byte[] Body) npc707=default;
    for(int at=0;at+16<=npcRaw.Length;)
    {
        int len=BitConverter.ToInt32(npcRaw,at+3);
        if(len<16||at+len>npcRaw.Length)break;
        ushort op=BitConverter.ToUInt16(npcRaw,at+1);
        if(npcRaw[at]==1&&op==707)npc707=(npcRaw[at],op,npcRaw.AsSpan(at+16,len-16).ToArray());
        at+=len;
    }
    Check(npc707.Op==707&&npc707.Body.Length==25&&npc707.Body[0]==1
        &&BitConverter.ToInt32(npc707.Body,9)==1
        &&BitConverter.ToInt32(npc707.Body,13)==490710885&&BitConverter.ToInt32(npc707.Body,17)==1,
        "dispatch C707 returns NPC shop account limit instead of Miang-only empty table");

    // 装备类商品（Stackable=false）用金币购买，数量只允许 1。
    var equip=shop.BuyNpcShop(equipHero,1,2,401000104,1,now);
    Check(equip!=null&&CharStore.GetGold(equip.Row)==0
        &&CharStore.GetInventory(equip.Row).Any(i=>i.ItemId==401000104),"unified shop buys equipment");

    // 世界树果实（[stack in account common item inventory]）：8 个换梦想白金徽章礼盒 490710903；
    // 同时 op13 list45 应投影这种大区共享材料供客户端购买校验读取。
    var common45=Packets.CommonInventory45(fruitHero);
    Check(common45[0]==45&&BitConverter.ToUInt16(common45,1)==1
        &&BitConverter.ToUInt32(common45,5)==490710872&&BitConverter.ToUInt32(common45,9)==8,
        "common inventory45 projects shop account-common material");
    var fruitBuy=shop.BuyNpcShop(fruitHero,400001121,400000235,490710903,1,now);
    Check(fruitBuy!=null&&CharStore.GetInventory(fruitBuy.Row).Any(i=>i.ItemId==490710903)
        &&CharStore.GetInventory(fruitBuy.Row).All(i=>i.ItemId!=490710872),
        "Seria world-tree-fruit shop exchange 490710903");

    // 共享材料（圣者金币、世界树果实）属于材料栏 121-176，不能落在消耗品栏 65-120；旧存档登录时迁移。
    Check(CharStore.CategoryRange(490709560)==(121,176)&&CharStore.CategoryRange(490710872)==(121,176)
        &&CharStore.CategoryRange(490025698)==(121,176),"account-common materials map to material tab 121-176");
    var moved=shop.NormalizeAccountCommonSlots(slotHero);
    Check(CharStore.GetInventory(moved).All(i=>i.ItemId is not (490710872 or 490709560) || i.Slot>=121&&i.Slot<=176),
        "legacy account-common material slots migrate to material tab");

    // 旧版圣者金币 490707440 / 490708123 登录合并为新币 490709560，赛丽亚“圣者金币”页签可购买。
    var migrated=shop.MigrateSaintCoins(legacyCoinHero);
    Check(CharStore.GetInventory(migrated).Where(i=>i.ItemId is 490707440 or 490708123).Sum(i=>i.Count)==0
        &&CharStore.GetInventory(migrated).Where(i=>i.ItemId==490709560).Sum(i=>i.Count)==1005,"legacy Saint coins migrate to 490709560");
    var saintBuy=shop.BuyNpcShop(migrated,2,15,490709559,1,now);
    Check(saintBuy!=null&&CharStore.GetInventory(saintBuy.Row).Any(i=>i.ItemId==490709559)
        &&CharStore.GetInventory(saintBuy.Row).Where(i=>i.ItemId==490709560).Sum(i=>i.Count)==997,"Seria Saint coin shop buys with migrated coins");

    // 伽拉德（7周年商店）世界树之叶：脚本属于大区共享材料，list45 必须包含它，
    // 且 150 叶兑换 490025681 应成功。之前邮件领取后只刷新主背包、list45 未刷新导致客户端报不足。
    var leaf45=Packets.CommonInventory45(leafHero);
    var leafBytes=leaf45.AsSpan(3).ToArray();
    bool leafIn45=false;
    for(int i=0;i+153<=leafBytes.Length;i+=153)
        if(BitConverter.ToUInt32(leafBytes,i+2)==490025698&&BitConverter.ToUInt32(leafBytes,i+6)==1000) leafIn45=true;
    Check(leaf45[0]==45&&leafIn45,"common inventory45 projects world tree leaf");
    var leafBuy=shop.BuyNpcShop(leafHero,500000175,400000232,490025681,1,now);
    Check(leafBuy!=null&&CharStore.GetInventory(leafBuy.Row).Any(i=>i.ItemId==490025681)
        &&CharStore.GetInventory(leafBuy.Row).Where(i=>i.ItemId==490025698).Sum(i=>i.Count)==850,"Galad shop buys with world tree leaf");
}


// 徽章系统：徽章专属背包、时装修饰开孔/镶嵌、徽章合成、时装分解、徽章升级、装备开孔/镶嵌。
using (var embDb=new TestDatabase("emblem_system"))
{
    CharRow EmblemHero(int id, object inventory, object[]? avatars=null, object? craft=null) => new(id,"local"+id,0,"emb"+id,100,0,
        JsonSerializer.Serialize(new { level=100, job=0, gold=1000, inventory, avatar_inventory=avatars??Array.Empty<object>(), equipment=new[]{new[]{13,100060745}}, equipment_craft=craft }));
    var drillHero=EmblemHero(1,new object[]{new object[]{65,7421,1},new object[]{289,2050,3},new object[]{290,2051,1},new object[]{11,100150581,1},new object[]{291,2510035,1},new object[]{293,2510035,1},new object[]{292,2510036,1},new object[]{294,490706394,1},new object[]{66,2749124,1}},
        new object[]{new object[]{0,405560044,3,1700000000L,1,0}});
    var skinHero=EmblemHero(6,new object[]{new object[]{65,7421,1}},new object[]{new object[]{0,101580155,3,1700000000L,1,0}});
    var compHero=EmblemHero(2,new object[]{new object[]{289,2050,2},new object[]{290,2051,2}});
    var disHero=EmblemHero(3,new object[]{new object[]{65,1,1}},new object[]{new object[]{0,1690013,3,1700000000L,1,0}});
    var eqHero=EmblemHero(4,new object[]{new object[]{10,100312830,1},new object[]{65,2749124,1},new object[]{289,2053,1},new object[]{290,2053,1}},
        null,new Dictionary<string,object>{{"10",new{Item=100312830,Emblems=Array.Empty<uint>()}}});
    var moveHero=EmblemHero(5,new object[]{new object[]{65,2050,2}});
    embDb.Seed(drillHero,skinHero,compHero,disHero,eqHero,moveHero);
    var emb=embDb.Open();
    Check(EmblemCatalog.Current.EmblemCount>2000&&EmblemCatalog.Current.IsEmblem(2050),"emblem catalog loaded: "+EmblemCatalog.Current.EmblemCount);
    Check(CharStore.CategoryRange(2050)==(289,360)&&CharStore.CategoryRange(2050)==(289,360),"emblems map to emblem bag 289-360");
    var movedEmb=emb.NormalizeEmblemSlots(moveHero);
    Check(CharStore.GetInventory(movedEmb).Single(i=>i.ItemId==2050).Slot==289,"legacy emblem moves into emblem bag");

    // 开孔
    var drilled=emb.DrillAvatarSocket(drillHero,0,405560044,65,out var whyDrill);
    Check(drilled!=null&&CharStore.GetInventory(drilled).All(i=>i.ItemId!=7421),"avatar drill consumes 7421: "+whyDrill);
    var drilledSockets=CharStore.GetAvatarBagSockets(drilled!)[0];
    Check(drilledSockets.Length==30&&BitConverter.ToUInt16(drilledSockets,0)==1&&BitConverter.ToInt32(drilledSockets,2)==-1,"avatar drill writes A socket layout");
    Check(emb.DrillAvatarSocket(drilled!,0,405560044,65,out var whyDrill2)==null,"avatar drill rejects already opened: "+whyDrill2);
    Check(emb.DrillAvatarSocket(skinHero,0,101580155,65,out var whyDrillSkin)==null&&whyDrillSkin.Contains("does not support drilling"),
        "avatar drill rejects non-ordinary part (skin slot8): "+whyDrillSkin);

    // 镶嵌
    var rem=new List<CharStore.EmblemRemaining>();
    var embedded=emb.EmbedAvatarEmblems(drilled!,1,0,new[]{(289,2050L,0)},rem,out var whyEmb);
    Check(embedded!=null&&BitConverter.ToInt32(CharStore.GetAvatarBagSockets(embedded!)[0],2)==2050&&rem.Single().Remaining==2,"avatar emblem embed writes socket: "+whyEmb);
    var embedded2=emb.EmbedAvatarEmblems(embedded!,1,0,new[]{(289,2050L,1)},rem,out var whyEmb2);
    Check(embedded2!=null&&BitConverter.ToInt32(CharStore.GetAvatarBagSockets(embedded2!)[0],8)==2050,"avatar emblem second socket: "+whyEmb2);
    // 110 规则：已镶嵌孔位可用新徽章覆盖，原徽章不返还。
    var overwritten=emb.EmbedAvatarEmblems(embedded2!,1,0,new[]{(289,2050L,0)},rem,out var whyOverwrite);
    Check(overwritten!=null&&rem.Single().Remaining==0&&BitConverter.ToInt32(CharStore.GetAvatarBagSockets(overwritten!)[0],2)==2050
        &&BitConverter.ToInt32(CharStore.GetAvatarBagSockets(overwritten!)[0],8)==2050,
        "avatar emblem replaces occupied socket without refund: "+whyOverwrite);
    Check(emb.EmbedAvatarEmblems(drilled!,1,0,new[]{(290,2051L,0)},rem,out var whyColor)==null&&whyColor.Contains("color"),"avatar emblem rejects wrong color: "+whyColor);
    var row198=Packets.AvatarRow168(0,405560044,3,1700000000L,0,0,CharStore.GetAvatarBagSockets(embedded2!)[0]);
    Check(row198.Length==198&&BitConverter.ToUInt32(row198,156)==30&&BitConverter.ToInt32(row198,162)==2050,"avatar row carries sockets: len="+row198.Length);

    // 装备开孔 + 镶嵌（B 插槽护肩）+ 徽章升级
    var eqRem2=new List<CharStore.EmblemRemaining>();
    var openedShoulder=emb.OpenEquipmentSocket(overwritten!,11,66,eqRem2,out var whySockB);
    Check(openedShoulder!=null&&CharStore.GetCraftState(openedShoulder!)[11].Emblems!.Length==2,"equipment shoulder opens B sockets: "+whySockB);
    var planted=emb.EmbedEquipmentEmblems(openedShoulder!,11,new[]{(291,2510035L,0)},eqRem2,out var whyPlant);
    Check(planted!=null&&CharStore.GetCraftState(planted!)[11].Emblems![0]==2510035,"equipment B emblem embedded: "+whyPlant);
    var replanted=emb.EmbedEquipmentEmblems(planted!,11,new[]{(293,2510035L,0)},eqRem2,out var whyReplant);
    Check(replanted!=null&&CharStore.GetCraftState(replanted!)[11].Emblems![0]==2510035
        &&CharStore.GetInventory(replanted!).All(i=>i.ItemId!=2510035),"equipment emblem replaces occupied socket without refund: "+whyReplant);
    var upgraded=emb.UpgradeEmbeddedEmblem(replanted!,11,0,292,294,out var whyUpg);
    Check(upgraded!=null&&CharStore.GetCraftState(upgraded!)[11].Emblems![0]==490706343,"emblem upgrade changes embedded emblem: "+whyUpg);
    Check(CharStore.GetInventory(upgraded!).All(i=>i.ItemId!=490706394)&&CharStore.GetInventory(upgraded!).Where(i=>i.ItemId==2510036).Sum(i=>i.Count)==0,"emblem upgrade consumes material and ticket");

    // 合成
    var compRewards=new List<(long Item,long Count)>();
    var compounded=emb.CompoundEmblems(compHero,new[]{(289,2050L),(289,2050L)},compRewards,out var whyComp);
    Check(compounded!=null&&compRewards.Count>0&&CharStore.GetInventory(compounded!).All(i=>i.ItemId!=2050),"emblem compound consumes inputs and grants rewards: "+whyComp);
    var compRewardEmblems=compRewards.Where(r=>EmblemCatalog.Current.IsEmblem(r.Item)).Sum(r=>r.Count);
    Check(CharStore.GetInventory(compounded!).Where(i=>EmblemCatalog.Current.IsEmblem(i.ItemId)).All(i=>i.Slot>=289&&i.Slot<=360),"emblem compound rewards go to emblem bag");
    Check(emb.CompoundEmblems(compHero,new[]{(290,2051L),(290,2051L)},compRewards,out var whyComp2)==null,"emblem compound stale input rejected: "+whyComp2);

    // 时装分解
    var disGrants=new List<(int Slot,long Item,long Count)>();
    var avatarDisassembled=emb.DisassembleAvatar(disHero,0,1690013,disGrants,out var whyDis);
    Check(avatarDisassembled!=null&&disGrants.Count>0&&CharStore.GetAvatarInventory(avatarDisassembled!).All(a=>a.ItemId!=1690013),"avatar disassembly removes avatar and grants rewards: "+whyDis);
    Check(CharStore.GetInventory(avatarDisassembled!).Where(i=>EmblemCatalog.Current.IsEmblem(i.ItemId)).All(i=>i.Slot>=289&&i.Slot<=360),"avatar disassembly emblem rewards go to emblem bag");

    // 装备开孔 + 镶嵌
    var eqRem=new List<CharStore.EmblemRemaining>();
    var opened=emb.OpenEquipmentSocket(eqHero,10,65,eqRem,out var whySock);
    Check(opened!=null&&CharStore.GetCraftState(opened!)[10].Emblems!.Length==2,"equipment socket open writes emblem sockets: "+whySock);
    var eqEmbed=emb.EmbedEquipmentEmblems(opened!,10,new[]{(289,2053L,0)},eqRem,out var whyEqEmb);
    Check(eqEmbed!=null&&CharStore.GetCraftState(eqEmbed!)[10].Emblems![0]==2053,"equipment emblem embed writes socket: "+whyEqEmb);
    Check(emb.OpenEquipmentSocket(opened!,10,65,eqRem,out var whySock2)==null,"equipment socket open rejects already opened: "+whySock2);
}

// 徽章协议入口：206 开孔、201 镶嵌经 DispatchAsync 正常回包（不抛异常、状态落库）。
using (var embProtoDb=new TestDatabase("emblem_proto"))
{
    var ph=Hero(30,0,[[65,7421,1],[289,2050,1]],0);
    ph=ph with{StateJson=JsonSerializer.Serialize(new{
        level=100,job=0,gold=10,inventory=new object[]{new object[]{65,7421,1},new object[]{289,2050,1}},
        // 后格 slot1 先于前格 slot0：连续分解时只允许动请求槽，不得因全量重建误删前面格。
        avatar_inventory=new object[]{new object[]{0,405560044,3,1700000000L,1,0},new object[]{1,1690013,3,1700000000L,1,0}},
        equipment=new[]{new[]{13,100060745}}})};
    embProtoDb.Seed(ph);
    var protoStore=embProtoDb.Open();
    var protoGame=new GameServer(embProtoDb.Cfg,protoStore,embProtoDb.Log);
    const BindingFlags pflags=BindingFlags.Instance|BindingFlags.NonPublic;
    var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",pflags)!.GetValue(protoGame)!;
    var ps=new GameSession{Authed=true,Selected=ph,Account=ph.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    online[ph.Id]=ps;
    async Task SendProto(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",pflags)!.Invoke(protoGame,[ps.Stream,ps,"local",op,body])!;
    await SendProto(206,new byte[]{0,0,0xec,0x5a,0x2c,0x18,65,0});
    Check(CharStore.GetInventory(ps.Selected!).All(i=>i.ItemId!=7421)&&CharStore.GetAvatarBagSockets(ps.Selected!).ContainsKey(0),"dispatch 206 drills avatar socket");
    await SendProto(201,new byte[]{1,0,0,1,0,0,0,1,0x21,0x01,0,0,0,0,0});
    Check(BitConverter.ToInt32(CharStore.GetAvatarBagSockets(ps.Selected!)[0],2)==2050,"dispatch 201 embeds avatar emblem");
    // 202 连续分解：ACK202 后只发 N14(list=0) 增量，不发 N13 全量（否则批量重铸目标槽位失步）。
    ps.Stream.SetLength(0);ps.Stream.Position=0;
    await SendProto(202,new byte[]{1,0,0x9d,0xc9,0x19,0x00});
    var disFrames=new List<(byte Cls,ushort Op,int Len)>();
    var rawFrames=((MemoryStream)ps.Stream).ToArray();
    for(int at=0;at+16<=rawFrames.Length;)
    {
        int len=BitConverter.ToInt32(rawFrames,at+3);
        disFrames.Add((rawFrames[at],BitConverter.ToUInt16(rawFrames,at+1),len));
        if(len<16)break;
        at+=len;
    }
    Check(CharStore.GetAvatarInventory(ps.Selected!).Any(a=>a.Slot==0&&a.ItemId==405560044)
        &&CharStore.GetAvatarInventory(ps.Selected!).All(a=>a.ItemId!=1690013),"dispatch 202 disassembles only requested rear slot");
    Check(disFrames.Any(f=>f.Cls==1&&f.Op==202)&&disFrames.Any(f=>f.Cls==0&&f.Op==14)
        &&disFrames.All(f=>f.Cls!=0||f.Op!=13),"dispatch 202 emits ack + N14 delta without N13 snapshot: "
        +string.Join(",",disFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Len}")));
    ps.Stream.SetLength(0);ps.Stream.Position=0;
    await SendProto(202,new byte[]{1,0,0x9d,0xc9,0x19,0x00});
    Check(CharStore.GetAvatarInventory(ps.Selected!).Any(a=>a.Slot==0&&a.ItemId==405560044),"repeated 202 stale slot does not delete front avatar");
}

// 邮件独立存储 mails.json：领取/删除/标已读只写小文件，不再每次重写 122MB 的 auction.json。
using (var mailDb=new TestDatabase("mail_split"))
{
    var mh=Hero(61,0,[],0);
    mailDb.Seed(mh);
    var mstore=mailDb.Open();
    var mgame=new GameServer(mailDb.Cfg,mstore,mailDb.Log);
    const BindingFlags mf=BindingFlags.Instance|BindingFlags.NonPublic;
    var mailId=mgame.GmSendMailAsync(61,mh.AccountId,490710872,8,0,"t","b").GetAwaiter().GetResult();
    var mailFile=Path.Combine(mailDb.Root,"state","mails.json");
    var aucFile=Path.Combine(mailDb.Root,"state","auction.json");
    Check(File.Exists(mailFile)&&File.Exists(aucFile)&&File.ReadAllText(mailFile).Contains("\"ToCharId\":61"),
        "mail split writes mails.json alongside auction.json");
    var monline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",mf)!.GetValue(mgame)!;
    var mses=new GameSession{Authed=true,Selected=mh,Account=mh.AccountId,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};
    monline[mh.Id]=mses;
    var mdisp=typeof(GameServer).GetMethod("DispatchAsync",mf)!;
    async Task SendMailOp(ushort op,byte[] body)=>await (Task)mdisp.Invoke(mgame,[mses.Stream,mses,"local",op,body])!;
    var aucStamp=File.GetLastWriteTimeUtc(aucFile);
    var b134=new List<byte>();b134.AddRange(BitConverter.GetBytes(1u));b134.AddRange(BitConverter.GetBytes((ulong)mailId));b134.AddRange(BitConverter.GetBytes((ushort)2));
    await SendMailOp(134,b134.ToArray());
    await Task.Delay(50);
    Check(File.GetLastWriteTimeUtc(aucFile)==aucStamp&&File.Exists(mailFile),"mail state change only writes mails.json");
    // 重新加载优先 mails.json：auction.json 里该邮件仍是 Read=false，mails.json 是 true。
    var mgame2=new GameServer(mailDb.Cfg,mailDb.Open(),mailDb.Log);
    var ensure=(Task)typeof(GameServer).GetMethod("EnsureAuctionStateAsync",mf)!.Invoke(mgame2,null)!;
    await ensure;
    var mstate=ensure.GetType().GetProperty("Result")!.GetValue(ensure)!;
    var mails=(System.Collections.IEnumerable)mstate.GetType().GetProperty("Mails")!.GetValue(mstate)!;
    bool mailRead=false;
    foreach(var mm in mails){if((ulong)mm.GetType().GetProperty("Id")!.GetValue(mm)! == mailId)mailRead=(bool)mm.GetType().GetProperty("Read")!.GetValue(mm)!;}
    Check(mailRead,"mailbox reload prefers mails.json over auction.json");
}

// 智慧的引导Buff药剂：城镇使用给5次增益并推473图标；单人智慧的引导入场扣1次并翻倍史诗命中率。
using (var wbDb=new TestDatabase("wisdom_buff"))
{
    var wbHero=Hero(71,0,[[65,490708540,2],[66,10312874,50]],0);
    wbDb.Seed(wbHero);
    var wb=wbDb.Open();
    long nowUnix=DateTimeOffset.Parse("2026-12-17T10:00:00Z").ToUnixTimeSeconds();
    var wb1=wb.ActivateWisdomBuff(wbHero,65,nowUnix,nowUnix*1000,out var whyWb);
    Check(wb1!=null&&CharStore.WisdomBuffRemaining(wb1,nowUnix)==5&&CharStore.GetInventory(wb1).First(i=>i.ItemId==490708540).Count==1,
        "wisdom buff potion activates 5 entries: "+whyWb);
    Check(CharStore.NextWisdomBuffReset(nowUnix)==nowUnix+12*3600
        &&CharStore.WisdomBuffRemaining(wb1,CharStore.NextWisdomBuffReset(nowUnix))==0,
        "wisdom buff resets at next 06:00 UTC+8");
    Check(wb.ActivateWisdomBuff(wb1!,65,nowUnix+1,nowUnix*1000+1000,out var whyWb2)==null&&whyWb2.Contains("still has unused"),
        "wisdom buff rejects second use while entries remain: "+whyWb2);
    Check(Convert.ToHexString(Packets.VariousBuff473(1301,5))=="0115050000050000000000000000000000"
        &&Convert.ToHexString(Packets.VariousBuff474(1301))=="0115050000",
        "wisdom buff icon uses 473/474 buff 1301");
    var wbSolo=wb.SpendWisdomEntry(wb1!,true,nowUnix+2);
    Check(wbSolo.Row!=null&&wbSolo.Boosted&&wbSolo.Remaining==4&&CharStore.WisdomBuffRemaining(wbSolo.Row,nowUnix+2)==4
        &&CharStore.WisdomStoneCount(wbSolo.Row)==32&&CharStore.GetFatigue(wbSolo.Row)==148,
        "wisdom solo entry consumes stones, 8 fatigue and one buff charge");
    var wbParty=wb.SpendWisdomEntry(wbSolo.Row!,false,nowUnix+3);
    Check(wbParty.Row!=null&&!wbParty.Boosted&&wbParty.Remaining==4&&CharStore.WisdomStoneCount(wbParty.Row)==14&&CharStore.GetFatigue(wbParty.Row)==140,
        "wisdom party entry consumes stones and 8 fatigue but no buff charge");
    // The second draw is conditional on a normal pillar. Probe both sides
    // of the exact integer boundary instead of comparing random runs.
    foreach(var (ring,potion,weight) in new[]{(false,false,13000),(true,false,18000),(false,true,26000),(true,true,31000)})
    {
        const long scale=100000, mythic=70, gold=10000;
        long threshold=weight*scale-gold*scale-mythic*13000;
        byte Roll(long second){
            int calls=0;
            return DungeonRewards.PrepareWisdom(0,bound=>++calls switch {1=>50000L,2=>second,_=>0L},luckyRing:ring,potion:potion).NativeType;
        }
        Check(Roll(threshold-1)==3 && Roll(threshold)==0,"wisdom boundary "+weight);
        Check(DungeonRewards.PrepareWisdom(0,_=>0,luckyRing:ring,potion:potion).NativeType==6,"mythic pillar "+weight);
    }
    int wc0=0;var wp0=DungeonRewards.PrepareWisdom(0,bound=>{wc0++;return wc0==1?50000L:wc0==2?bound/10:0L;},false);
    int wc1=0;var wp1=DungeonRewards.PrepareWisdom(0,bound=>{wc1++;return wc1==1?50000L:wc1==2?bound/10:0L;},potion:true);
    Check(wp0.NativeType==0&&wp1.NativeType==3,"wisdom buff doubles epic hit rate: "+wp0.NativeType+"/"+wp1.NativeType);
}


// 礼盒预开孔：110 规则 model=4 的克隆稀有装扮选中后自带 [avatar type select] 第4行孔位。
using (var gdb=new TestDatabase("gift_presockets"))
{
    var gh=Hero(81,0,[[65,10151894,1]],0);
    gdb.Seed(gh);
    var gstore=gdb.Open();
    uint[] gids=[101550946,101561081,101570842,101520903,101501102,101511262,101530865,101541018];
    var gbody=new List<byte>();
    gbody.AddRange(BitConverter.GetBytes((ushort)65));
    gbody.AddRange(BitConverter.GetBytes(1u));
    gbody.Add(0);gbody.Add(0);
    foreach(var id in gids)gbody.AddRange(BitConverter.GetBytes(id));
    gbody.Add(0);gbody.Add(0);
    var gplan=GiftCatalog.Build(gh,gbody.ToArray(),160,1700000000);
    var gupdated=gstore.CommitGift(gh,gplan);
    Check(gupdated!=null&&gplan.NewAvatarSlots.Count==8&&gplan.InitialSockets.Count==8,
        "box model4 schedules initial avatar sockets: slots="+gplan.NewAvatarSlots.Count+" sockets="+gplan.InitialSockets.Count);
    var capSock=gupdated==null?null:CharStore.GetAvatarBagSocket(gupdated,gplan.Avatars.Single(a=>a.ItemId==101550946).Slot);
    Check(capSock!=null&&capSock.Length==30&&Convert.ToHexString(capSock).StartsWith("0100FFFFFFFF0100FFFFFFFF"),
        "clone avatar cap gets two A sockets: "+(capSock==null?"null":Convert.ToHexString(capSock)));
    var shoesSock=gupdated==null?null:CharStore.GetAvatarBagSocket(gupdated,gplan.Avatars.Single(a=>a.ItemId==101501102).Slot);
    Check(shoesSock!=null&&shoesSock.Length==30&&Convert.ToHexString(shoesSock).StartsWith("1000FFFFFFFF0400FFFFFFFF0400FFFFFFFF"),
        "clone avatar shoes gets S/C/C sockets: "+(shoesSock==null?"null":Convert.ToHexString(shoesSock)));
}


// 礼盒奖励 42（coin_general.stk 复活币）：本客户端不能右键使用，礼包直接记入 slot 1 复活币余额；
// 旧存档背包里的 42 由 NormalizeRevivalCoins 1:1 合并，op507 兜底使用也按同样口径。
using (var r42db=new TestDatabase("gift_revival_coin_42"))
{
    var r42hero=Hero(82,0,[[65,490025818,1],[1,1,100]],0);
    var r42legacy=Hero(84,0,[[118,42,6],[1,1,104]],0);
    var r42useHero=Hero(85,0,[[118,42,6],[1,1,104]],0);
    r42db.Seed(r42hero,r42legacy,r42useHero);
    var r42store=r42db.Open();
    var r42plan=GiftCatalog.Build(r42hero,new byte[]{65,0,1,0,0,0},160,1700000000);
    var r42after=r42store.CommitGift(r42hero,r42plan);
    Check(r42plan.Rewards.Any(r=>r.Item==42&&r.Kind=="coin"&&r.Count==3)
        &&r42plan.Inventory.All(i=>i.ItemId!=42)
        &&r42after!=null
        &&CharStore.GetInventory(r42after!).Where(i=>i.ItemId==1&&i.Slot==1).Sum(i=>i.Count)==103
        &&CharStore.GetInventory(r42after!).All(i=>i.ItemId!=42),
        "gift box revival coin reward 42 credits slot1 currency (100->103)");
    var r42bag=r42legacy;
    var r42norm=r42store.NormalizeRevivalCoins(r42bag);
    Check(CharStore.GetInventory(r42norm).Where(i=>i.ItemId==1&&i.Slot==1).Sum(i=>i.Count)==110
        &&CharStore.GetInventory(r42norm).All(i=>i.ItemId!=42),
        "legacy item42 stack merges into revival currency 104+6=110");
    var r42used=r42store.UseRevivalCoinItem(r42useHero,118,42);
    Check(r42used!=null&&CharStore.GetInventory(r42used!).Where(i=>i.ItemId==1&&i.Slot==1).Sum(i=>i.Count)==110
        &&CharStore.GetInventory(r42used!).All(i=>i.ItemId!=42),
        "op507 item42 use consumes one and credits revival currency");
}

// 带孔穿戴时装（Mode1 123B扩展行）叠加宠物注入时行遍历不得错位。
{
    var skinSocks=EmblemCatalog.Current.InitialSockets(412580091);
    var wornList=new List<(int Slot,long ItemId,int Period,long PurchasedAt,int Ability)>{(8,412580091L,3,1700000000L,0)};
    var sockMap=new Dictionary<int,byte[]>{{8,skinSocks}};
    var m1=Packets.Mode1Dynamic(new[]{(8,412580091u)},new List<(int,int)>(),0,S100LogBytes.TownUserInfo549,wornList,null,0,100,0,0,null,null,null,0,sockMap);
    var petJson="{\"pet_inventory\":"+JsonSerializer.Serialize(new[]{new PetItem(1000,400990652,1)})+"}";
    var petRow=Hero(83,0,[],0) with{StateJson=petJson};
    var withPet=PetInventory.Actor(m1,petRow);
    Check(Packets.ActorAvatarRowLength(m1,134)==153&&withPet.Length==m1.Length+119&&withPet[133]==2,
        "actor walker handles socketed avatar row before pet injection: len="+withPet.Length+" count="+withPet[133]);
}


// 神器装扮升级(1787)：110 规则升级成功继承目标稀有装扮的插槽/徽章。
using (var uaDb=new TestDatabase("unique_upgrade_sockets"))
{
    var rareSock=EmblemCatalog.Current.InitialSockets(112560114);
    var rareSockHex=Convert.ToHexString(rareSock);
    var uaHero=new CharRow(84,"local84",0,"hero84",100,11,JsonSerializer.Serialize(new{
        level=100,job=11,gold=0,
        inventory=new object[]{new object[]{65,490706388,1}},
        avatar_inventory=new object[]{new object[]{0,112560114,3,1700000000L,1,0,rareSockHex}}
    }));
    uaDb.Seed(uaHero);
    var uaStore=uaDb.Open();
    var ureq=new UniqueAvatarRequest(0,65,-1,-1,0,412560117,AvatarOptionRules.Default(412560117),1);
    Check(UniqueAvatarCatalog.TryPlan(uaHero,ureq,0,0,out var uplan,out var uerr)&&uplan!=null,
        "unique avatar upgrade plans: "+uerr);
    var uhandled=uaStore.CommitUniqueAvatar(uaHero,uplan!);
    var upBag=uhandled is null?new List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)>():CharStore.GetAvatarInventory(uhandled);
    var upgraded=upBag.SingleOrDefault(a=>a.ItemId==412560117);
    var upSock=uhandled==null?null:CharStore.GetAvatarBagSocket(uhandled,upgraded.Slot);
    Check(uhandled!=null&&upgraded.ItemId==412560117&&upSock!=null&&Convert.ToHexString(upSock)==rareSockHex,
        "unique avatar upgrade inherits rare socket hex: "+(upSock==null?"null":Convert.ToHexString(upSock)));
}


// 公会勋章系统（110 LocalMedalInventory/LocalMedalGem）：list38 勋章/守护珠背包、C823 镶嵌、商店与礼盒入包。
using (var gmDb=new TestDatabase("guild_medal"))
{
    object[] gmMedalBag={new{Slot=0,Item=100380058,Count=1,Gems=""},new{Slot=1,Item=100380017,Count=1,Gems=""},
        new{Slot=56,Item=90083,Count=2,Gems=""},new{Slot=57,Item=90082,Count=1,Gems=""},
        new{Slot=58,Item=90001,Count=1,Gems=""},new{Slot=59,Item=90200,Count=1,Gems=""}};
    var gmh=new CharRow(91,"local91",0,"medal91",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=1000,inventory=new object[]{new object[]{65,490011648,2000}},
        equipment=new object[]{new object[]{13,100060745}},medal_inventory=gmMedalBag}));
    gmDb.Seed(gmh);
    var gm=gmDb.Open();
    Check(MedalDaphne.IsMedal(100380058)&&MedalDaphne.IsMedal(100380000)&&MedalDaphne.IsGuardianGem(90083)&&MedalDaphne.IsGuardianGem(90001)
        &&!MedalDaphne.IsGuardianGem(90200)&&!MedalDaphne.Dedicated(90200),
        "guild medal catalog restricts list38 to medals and guardian gems 90001-90123");
    // 装备勋章（list38 -> worn 32）后镶嵌。
    var equipped=gm.MoveMedal(gmh,38,0,3,32);
    Check(equipped!=null&&CharStore.GetEquipment(equipped!).Any(e=>e.EquipSlot==32&&e.ItemId==100380058)
        &&CharStore.GetMedals(equipped!).All(m=>m.Slot!=0),"guild medal equips into worn slot32");
    var gemmed=gm.AttachGem(equipped!,100380058,56,90083,3,out var gerr);
    Check(gemmed!=null&&gerr==0&&CharStore.GetCraftState(gemmed!)[65568].Gems=="0000000000005400"
        &&CharStore.GetMedals(gemmed!).Single(m=>m.Item==90083).Count==1,
        "C823 embeds guardian gem at socket3 and consumes one stack");
    var worn14=Packets.WornUpdate14(32,32,100380058,null,null,CharStore.GetCraftState(gemmed!));
    Check(worn14.Length==156&&BitConverter.ToUInt16(worn14,104+6)==84,
        "worn N14 carries guardian gems at Raw119 0x65");
    Check(gm.AttachGem(gemmed!,100380058,57,90082,0,out var gerr2)==null&&gerr2==0x114
        &&CharStore.GetMedals(gemmed!).Any(m=>m.Slot==57&&m.Item==90082&&m.Count==1),
        "C823 rejects same guardian-gem attribute group in another socket with error 0x114");
    var gemmed2=gm.AttachGem(gemmed!,100380058,57,90082,3,out var gerr3);
    Check(gemmed2!=null&&gerr3==0&&CharStore.GetCraftState(gemmed2!)[65568].Gems=="0000000000005300"
        &&CharStore.GetMedals(gemmed2!).All(m=>m.Slot!=57),
        "C823 overwrites the same socket and removes the last gem stack");
    var gemmed3=gm.AttachGem(gemmed2!,100380058,58,90001,0,out var gerr4);
    Check(gemmed3!=null&&CharStore.GetCraftState(gemmed3!)[65568].Gems=="0200000000005300",
        "C823 allows a different attribute group in another socket");
    Check(gm.AttachGem(gemmed3!,100380058,59,90200,0,out _)==null
        &&gm.AttachGem(gemmed3!,100380017,58,90001,0,out _)==null,
        "C823 rejects non-guardian flag gems and mismatched equipped medal");
    var unequipped=gm.MoveMedal(gemmed3!,3,32,38,ushort.MaxValue);
    var backMedal=unequipped==null?null:CharStore.GetMedals(unequipped).FirstOrDefault(m=>m.Item==100380058);
    Check(unequipped!=null&&backMedal!=null&&backMedal.Gems=="0200000000005300"
        &&CharStore.GetEquipment(unequipped!).All(e=>e.EquipSlot!=32),
        "unequipping guild medal preserves its embedded guardian gems");

    // 公会勋章/守护珠 NPC 商店（皇室派遣使莱茵 383:150）直接进入 list38。
    var shopHero=new CharRow(92,"local92",0,"medal92",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{65,490011648,2400}}}));
    // 普通商店使用默认角色档案，需先写入 characters 表供 CommitCharacterState 更新。
    gmDb.Seed(shopHero);
    var medalBuy=gm.BuyNpcShop(shopHero,383,150,100380051,1,DateTimeOffset.Parse("2026-12-17T10:00:00Z"));
    Check(medalBuy!=null&&CharStore.GetMedals(medalBuy!.Row).Any(m=>m.Item==100380051&&m.Slot is >=0 and <=55)
        &&CharStore.GetInventory(medalBuy.Row).All(i=>i.ItemId!=100380051)
        &&CharStore.GetInventory(medalBuy.Row).Where(i=>i.ItemId==490011648).Sum(i=>i.Count)==1400,
        "guild medal shop purchase routes medal into list38 slots0-55");
    var gemBuy=gm.BuyNpcShop(medalBuy!.Row,383,150,90002,2,DateTimeOffset.Parse("2026-12-17T10:00:01Z"));
    Check(gemBuy!=null&&CharStore.GetMedals(gemBuy!.Row).Any(m=>m.Item==90002&&m.Count==2&&m.Slot is >=56 and <=111)
        &&CharStore.GetInventory(gemBuy.Row).All(i=>i.ItemId!=90002),
        "guild guardian gem shop purchase routes gems into list38 slots56-111");

    // 公会守护珠礼袋 490011649 开盒进入 list38；奖励不落主背包。
    var giftHero=new CharRow(93,"local93",0,"medal93",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{65,490011649,1}},equipment=new object[]{new object[]{13,100060745}}}));
    gmDb.Seed(giftHero);
    byte[] giftBody={65,0,1,0,0,0};
    var giftPlan=GiftCatalog.Build(giftHero,giftBody,160,1700000000);
    var giftAfter=gm.CommitGift(giftHero,giftPlan);
    Check(giftPlan.Medals.Count==1&&MedalDaphne.IsGuardianGem(giftPlan.Medals[0].Item)
        &&giftPlan.Inventory.All(i=>i.ItemId!=giftPlan.Medals[0].Item)
        &&giftAfter!=null&&CharStore.GetMedals(giftAfter!).Any(m=>m.Item==giftPlan.Medals[0].Item&&m.Slot is >=56 and <=111)
        &&CharStore.GetInventory(giftAfter!).All(i=>i.ItemId!=giftPlan.Medals[0].Item),
        "guild guardian gift box grants guardian gem into list38 only");

    // C823 协议入口：N13 c38 → N14 worn → ACK823 → N2 actor。
    var protoHero=new CharRow(94,"local94",0,"medal94",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{65,490011648,10}},
        equipment=new object[]{new object[]{13,100060745},new object[]{32,100380058}},
        medal_inventory=new object[]{new{Slot=56,Item=90083,Count=2,Gems=""}}}));
    gmDb.Seed(protoHero);
    var protoStore=gmDb.Open();
    var protoGame=new GameServer(gmDb.Cfg,protoStore,gmDb.Log);
    const BindingFlags gmFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var gmOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",gmFlags)!.GetValue(protoGame)!;
    var gs=new GameSession{Authed=true,Selected=protoHero,Account=protoHero.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    gmOnline[protoHero.Id]=gs;
    async Task SendGm(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",gmFlags)!.Invoke(protoGame,[gs.Stream,gs,"local",op,body])!;
    var c823=new List<byte>();c823.AddRange(BitConverter.GetBytes(100380058u));c823.AddRange(BitConverter.GetBytes((ushort)56));c823.AddRange(BitConverter.GetBytes(90083u));c823.Add((byte)3);
    await SendGm(823,c823.ToArray());
    var gmFrames=new List<(byte Cls,ushort Op,byte[] Body)>();
    var gmRaw=((MemoryStream)gs.Stream).ToArray();
    for(int at=0;at+16<=gmRaw.Length;)
    {
        ushort op=BitConverter.ToUInt16(gmRaw,at+1);
        int total=BitConverter.ToInt32(gmRaw,at+3);
        int len=total-16;
        if(len<0||at+total>gmRaw.Length)break;
        gmFrames.Add((gmRaw[at],op,gmRaw.AsSpan(at+16,len).ToArray()));
        at+=total;
    }
    var ack823=gmFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==823);
    Check(gmFrames.Any(f=>f.Cls==0&&f.Op==13&&f.Body.Length>=3&&f.Body[0]==38)
        &&gmFrames.Any(f=>f.Cls==0&&f.Op==14&&f.Body.Length==156)
        &&ack823.Op==823&&ack823.Body.SequenceEqual(new byte[]{1})
        &&gmFrames.Any(f=>f.Cls==0&&f.Op==2)
        &&CharStore.GetMedals(gs.Selected!).Single(m=>m.Item==90083).Count==1,
        "dispatch C823 sends c38 N13, N14 worn, ACK823 and actor2: "+string.Join(",",gmFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    gs.Stream.SetLength(0);gs.Stream.Position=0;
    var gemSlot57=new List<byte>();gemSlot57.AddRange(BitConverter.GetBytes(100380058u));gemSlot57.AddRange(BitConverter.GetBytes((ushort)56));gemSlot57.AddRange(BitConverter.GetBytes(90083u));gemSlot57.Add((byte)0);
    await SendGm(823,gemSlot57.ToArray());
    var dupRaw=((MemoryStream)gs.Stream).ToArray();
    Check(dupRaw.Length>=19&&dupRaw[0]==1&&dupRaw[1]==0x37&&dupRaw[2]==0x03&&dupRaw[16]==0&&dupRaw[17]==0x14&&dupRaw[18]==0x01,
        "dispatch C823 duplicate attribute returns ACK823 [0,0x14,0x01]");
}

// 公会副本通关奖励：每次通关发放公会守护珠礼袋 490011649（110 guilddungeonstyle gauge ratio 99/100）。
using (var grDb=new TestDatabase("guild_clear_reward"))
{
    var grHero=new CharRow(96,"local96",0,"guild96",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=1000000,inventory=Array.Empty<object>(),equipment=new object[]{new object[]{13,100060745}}}));
    grDb.Seed(grHero);
    var gr=grDb.Open();
    gr.GuildAction(grHero,"create",text:"勋章公会");
    grHero=gr.FindCharacter(96)!;
    var grGame=new GameServer(grDb.Cfg,gr,grDb.Log);
    const BindingFlags grFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var layout=GuildDungeon.Catalog.Value.Layouts.Single(l=>l.Id==8500);
    var bossMonster=GuildDungeon.Catalog.Value.Rooms[layout.Boss].Single(m=>m[3]==3);
    var grSession=new GameSession{Authed=true,Selected=grHero,Account=grHero.AccountId,Phase="Dungeon",Town=8,Area=2,
        DungeonId=8500,MapId=layout.Boss,GuildInstance=1,DungeonEnteredAt=DateTimeOffset.UtcNow,Stream=new MemoryStream()};
    grSession.KilledByMap[layout.Boss]=new HashSet<uint>{ (uint)bossMonster[0] };
    var grMethod=typeof(GameServer).GetMethod("CreditGuildClearAsync",grFlags)!;
    ((Task)grMethod.Invoke(grGame,[grSession.Stream,grSession])!).GetAwaiter().GetResult();
    var grAfter=gr.FindCharacter(96)!;
    Check(CharStore.GetInventory(grAfter).Any(i=>i.ItemId==490011649),"guild dungeon clear grants guardian gift box 490011649");
}

// 魔王契约角色服务：自动修理（副本内触发/6次限额/897已用次数）、7种Buff次数、HP/MP自动恢复标记。
using (var pcDb=new TestDatabase("premium_contracts"))
{
    var pcNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    int coatMax=RepairCatalog.MaxDurability(100060745);
    Check(coatMax>0,"auto repair coat max durability known");
    var pcHero=new CharRow(101,"local101",0,"contract101",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=500000,inventory=Array.Empty<object>(),
        equipment=new object[]{new object[]{13,100060745}},
        durability=new Dictionary<string,int>{["65549"]=0}}));
    pcDb.Seed(pcHero);
    void SetSettings(string account,Dictionary<byte,long> deadlines){
        using var c=new NpgsqlConnection(pcDb.Cfg.ConnectionString);c.Open();
        using var cmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c);
        cmd.Parameters.AddWithValue("a",account);cmd.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(deadlines));cmd.ExecuteNonQuery();
    }
    SetSettings(pcHero.AccountId,new Dictionary<byte,long>{
        {PremiumContracts.ServiceKey(PremiumContracts.AutoRepairSlot),pcNow+604800},
        {PremiumContracts.ServiceKey(PremiumContracts.SevenBuffSlot),pcNow+604800},
        {PremiumContracts.GrowthType,pcNow+604800}});
    var pcStore=pcDb.Open();
    var pcGame=new GameServer(pcDb.Cfg,pcStore,pcDb.Log);
    const BindingFlags pcFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var pcOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",pcFlags)!.GetValue(pcGame)!;
    var ps=new GameSession{Authed=true,Selected=pcHero,Account=pcHero.AccountId,Phase="Dungeon",Town=8,Area=2,DungeonId=1001,
        DungeonEnteredAt=DateTimeOffset.UtcNow,Stream=new MemoryStream()};
    pcOnline[pcHero.Id]=ps;
    async Task SendPc(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",pcFlags)!.Invoke(pcGame,[ps.Stream,ps,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> PcFrames(){
        var raw=((MemoryStream)ps.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        ps.Stream.SetLength(0);ps.Stream.Position=0;return list;
    }
    // 副本内自动修理（C23 7B）应被接受：ACK23 + 背包/穿戴 N13 + 带已用次数的 897。
    await SendPc(23,new byte[]{0,255,255,255,255,1,0});
    var autoFrames=PcFrames();
    var autoAck=autoFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==23);
    Check(autoAck.Op==23&&autoAck.Body.Length==10&&autoAck.Body[0]==1
        &&BitConverter.ToUInt16(autoAck.Body,6)==65535
        &&autoFrames.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==0)
        &&autoFrames.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==3)
        &&autoFrames.Any(f=>f.Cls==1&&f.Op==897&&f.Body.Length==77&&f.Body[5+6*9+8]==1)
        &&CharStore.GetDurabilityFor(pcStore.FindCharacter(101),100060745,65549)==coatMax
        &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[6]==1,
        "auto repair works inside dungeon and reports used count: "+string.Join(",",autoFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    // 已满耐久再次上报：Unchanged 接受，不扣次数。
    await SendPc(23,new byte[]{0,255,255,255,255,1,0});
    var unchangedFrames=PcFrames();
    Check(unchangedFrames.Any(f=>f.Cls==1&&f.Op==23&&f.Body.Length==10&&f.Body[0]==1)
        &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[6]==1,"auto repair unchanged consumes no use");
    // 每日 6 次上限：第 7 次拒绝并保持 0 耐久。
    for(int i=2;i<=6;i++){
        pcStore.SetDurability(pcHero.AccountId,101,65549,0);
        await SendPc(23,new byte[]{0,255,255,255,255,1,0});
        var loopFrames=PcFrames();
        Check(loopFrames.Any(f=>f.Cls==1&&f.Op==23&&f.Body.Length==10&&f.Body[0]==1)
            &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[6]==i,"auto repair use "+i+"/6");
    }
    pcStore.SetDurability(pcHero.AccountId,101,65549,0);
    await SendPc(23,new byte[]{0,255,255,255,255,1,0});
    var quotaFrames=PcFrames();
    Check(quotaFrames.Count==1&&quotaFrames[0].Op==23&&quotaFrames[0].Body.SequenceEqual(new byte[]{0,0,0})
        &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[6]==6
        &&CharStore.GetDurabilityFor(pcStore.FindCharacter(101),100060745,65549)==0,"auto repair beyond 6 uses rejected");
    // C897：7种Buff上报扣每日次数并回传快照已用字节。
    ps.Selected=pcStore.FindCharacter(101);
    var seven=new byte[76];seven[0]=1;seven[2]=3;
    await SendPc(897,seven);
    var sevenFrames=PcFrames();
    Check(sevenFrames.Any(f=>f.Cls==1&&f.Op==897&&f.Body.Length==77&&f.Body[5+3*9+8]==1)
        &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[3]==1,"seven-buff report consumes daily use and returns snapshot");
    await SendPc(897,seven);
    var sevenFrames2=PcFrames();
    Check(sevenFrames2.Any(f=>f.Cls==1&&f.Op==897&&f.Body.Length==77&&f.Body[5+3*9+8]==2)
        &&CharStore.GetServiceUsage(pcStore.FindCharacter(101),DateTimeOffset.UtcNow)[3]==2,"seven-buff second report increments use");
    // C897：HP/MP自动恢复上报回传本局 slot4 used=1。
    var hpmp=new byte[76];hpmp[0]=1;hpmp[2]=4;
    await SendPc(897,hpmp);
    var hpmpFrames=PcFrames();
    Check(hpmpFrames.Any(f=>f.Cls==1&&f.Op==897&&f.Body.Length==77&&f.Body[5+4*9+8]==1),"hp/mp recovery report marks slot4 used in dungeon");
}

// 公会客户端协议：C156 查名 → C731 介绍 → C733 认证邀请 → C68 创建 → 目录/成员/重名检查。
using (var gcDb=new TestDatabase("guild_client"))
{
    var gcHero=new CharRow(111,"local111",0,"guild111",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=300000,inventory=Array.Empty<object>(),equipment=new object[]{new object[]{13,100060745}}}));
    gcDb.Seed(gcHero);
    var gcStore=gcDb.Open();
    var gcGame=new GameServer(gcDb.Cfg,gcStore,gcDb.Log);
    const BindingFlags gcFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var gcOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",gcFlags)!.GetValue(gcGame)!;
    var gcs=new GameSession{Authed=true,Selected=gcHero,Account=gcHero.AccountId,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};
    gcOnline[gcHero.Id]=gcs;
    async Task SendGc(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",gcFlags)!.Invoke(gcGame,[gcs.Stream,gcs,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> GcFrames(){
        var raw=((MemoryStream)gcs.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        gcs.Stream.SetLength(0);gcs.Stream.Position=0;return list;
    }
    byte[] Block(string text){var bytes=System.Text.Encoding.GetEncoding(54936).GetBytes(text);var w=new List<byte>();Wire.PutU32(w,(uint)bytes.Length);w.AddRange(bytes);return w.ToArray();}
    // 查名可用
    await SendGc(156,Block("测试公会"));
    var nameFrames=GcFrames();
    Check(nameFrames.Any(f=>f.Cls==1&&f.Op==156&&f.Body.SequenceEqual(new byte[]{1})),"guild name check available");
    // 介绍文字
    await SendGc(731,Block("欢迎加入"));
    var introFrames=GcFrames();
    Check(introFrames.Any(f=>f.Cls==1&&f.Op==731&&f.Body.SequenceEqual(new byte[]{1})),"guild introduction accepted");
    // 认证邀请（私服自动通过）
    var invite=new List<byte>{1};invite.AddRange(Block("认证人"));
    await SendGc(733,invite.ToArray());
    var invFrames=GcFrames();
    Check(invFrames.Any(f=>f.Cls==1&&f.Op==733&&f.Body.SequenceEqual(new byte[]{1}))
        &&invFrames.Any(f=>f.Cls==0&&f.Op==673&&f.Body.SequenceEqual(new byte[]{1})),"guild certification invite auto-accepted");
    // 创建扣 30 万
    await SendGc(68,new byte[]{1,0,0,0});
    var createFrames=GcFrames();
    var ack68=createFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==68);
    var n71=createFrames.FirstOrDefault(f=>f.Cls==0&&f.Op==71);
    var n70=createFrames.FirstOrDefault(f=>f.Cls==0&&f.Op==70);
    var guildAfter=gcStore.FindCharacter(111)!;
    Check(ack68.Op==68&&ack68.Body.SequenceEqual(new byte[]{1})
        &&n71.Op==71&&n71.Body.Length>8&&BitConverter.ToUInt32(n71.Body,0)==1
        &&n70.Op==70&&n70.Body.Length>100
        &&createFrames.Any(f=>f.Cls==0&&f.Op==127&&f.Body.SequenceEqual(new byte[]{1}))
        &&createFrames.Any(f=>f.Cls==0&&f.Op==2)
        &&createFrames.Any(f=>f.Cls==0&&f.Op==13)
        &&CharStore.GetGold(guildAfter)==0
        &&gcStore.ReadGuildBook().Guilds.SingleOrDefault(g=>g.Members.ContainsKey(111))?.Name=="测试公会",
        "guild client create sends ACK68/N71/N70/N127/N2/N13 and debits 300000: "+string.Join(",",createFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    // 目录请求 1445 mode2 返回 1 个公会
    await SendGc(1445,new byte[]{2,0,0,0,0,0});
    var dirFrames=GcFrames();
    var dirFrame=dirFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==1445);
    Check(dirFrame.Op==1445&&dirFrame.Body.Length>10&&dirFrame.Body[0]==1&&BitConverter.ToUInt32(dirFrame.Body,1)==1,
        "guild directory lists created guild");
    // 成员列表 140 与重名校验 107
    await SendGc(140,new byte[]{0,0,0,0});
    var memFrames=GcFrames();
    Check(memFrames.Any(f=>f.Cls==1&&f.Op==140&&f.Body.Length>10&&f.Body[0]==1&&BitConverter.ToUInt32(f.Body,1)==1),"guild members returns created guild");
    await SendGc(156,Block("测试公会"));
    var dupFrames=GcFrames();
    Check(dupFrames.Any(f=>f.Cls==1&&f.Op==156&&f.Body.SequenceEqual(new byte[]{0,0,0})),"guild name check for member rejected with error 0");
}

// Mode1 装备行守护珠：数据区在模板 offset 61（Late(0x65,8) 块），不能写 65 破坏 69/70 字节块头。
{
    var gems = "0000000040000000";
    var craft = new Dictionary<int, CharStore.CraftState> { [65568] = new CharStore.CraftState(100380059, Gems: gems) };
    var eq = new[] { (32, 100380059u) };
    var pkt = Packets.Mode1Dynamic(eq, Array.Empty<(int, int)>(), 0UL, S100LogBytes.TownUserInfo549, null, null, 8, 100, 50, 0, craft);
    var row = pkt.AsSpan(134, 115).ToArray();
    bool header = row[57] == 8 && row[58] == 0 && row[59] == 0 && row[60] == 0;
    bool data = row.AsSpan(61, 8).SequenceEqual(Convert.FromHexString(gems));
    bool tail = row[69] == 0 && row[70] == 5 && row[71] == 0 && row[72] == 0 && row[73] == 0;
    Check(pkt[133] == 1 && pkt.Length >= 134 + 115 && header && data && tail,
        $"mode1 gem row offset61 header={header} data={data} tail={tail} bytes={Convert.ToHexString(row.AsSpan(57, 17))}");
    var unseal = new Dictionary<int, (byte Count, byte[] Ids, byte[] W1, byte[] W2)> { [65568] = (1, new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 }) };
    var pkt2 = Packets.Mode1Dynamic(eq, Array.Empty<(int, int)>(), 0UL, S100LogBytes.TownUserInfo549, null, unseal, 8, 100, 50, 0, craft);
    var row2 = pkt2.AsSpan(134, 120).ToArray();
    Check(row2[38] == 1 && row2[62] == 8 && row2.AsSpan(66, 8).SequenceEqual(Convert.FromHexString(gems)) && row2[74] == 0 && row2[75] == 5,
        $"mode1 gem row shifted by unseal header={row2[62]} bytes={Convert.ToHexString(row2.AsSpan(57, 22))}");
}

// 三大契约缺口：达人过期回收并退 SP、霸王契约穿戴等级 +10 放宽、晶之契约 C527 选择/N889/30s 消耗。
using (var ctDb=new TestDatabase("premium_gaps"))
{
    long ctNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    const BindingFlags ctFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    void SetCtSettings(string account,Dictionary<byte,long> deadlines){
        using var c=new NpgsqlConnection(ctDb.Cfg.ConnectionString);c.Open();
        using var cmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",c);
        cmd.Parameters.AddWithValue("a",account);cmd.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(deadlines));cmd.ExecuteNonQuery();
    }
    // --- 达人契约过期回收 ---
    int tSkill=-1,capBase=0,capPlus=0;SkillCatalog.Def? tDef=null;
    for(int id=1;id<=350&&tSkill<0;id++){
        var smDef=SkillBranches.Get(0,id,0);if(smDef==null||smDef.UsesTp)continue;
        int smCa=SkillCatalog.Cap(smDef,100),smCb=SkillCatalog.Cap(smDef,105);
        if(smCa>=1&&smCb>smCa){tSkill=id;capBase=smCa;capPlus=smCb;tDef=smDef;}
    }
    Check(tSkill>0&&capPlus>capBase,$"skill master test skill found id={tSkill} cap={capBase}->{capPlus}");
    long refundExpected=0;for(int rank=capBase+1;rank<=capPlus;rank++)refundExpected+=SkillQuestDiscounts.Cost(0,tSkill,tDef!,rank,false);
    var smRow=new CharRow(201,"local201",0,"cmskill",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,grow_type=0,gold=0,sp_spent=9000,inventory=Array.Empty<object>(),equipment=Array.Empty<object>(),
        skills=new object[]{new object[]{tSkill,capPlus,0}}}));
    ctDb.Seed(smRow);
    SetCtSettings(smRow.AccountId,new Dictionary<byte,long>{{PremiumContracts.SkillMasterType,ctNow+3600}});
    var ctStore=ctDb.Open();
    var smActive=ctStore.ExpireSkillMaster(smRow,ctNow);
    Check(smActive!=null&&ReferenceEquals(smActive,smRow)&&CharStore.GetSpSpent(smRow)==9000,"skill master active keeps skills");
    SetCtSettings(smRow.AccountId,new Dictionary<byte,long>{{PremiumContracts.SkillMasterType,ctNow-10}});
    var smExpired=ctStore.ExpireSkillMaster(smRow,ctNow);
    Check(smExpired!=null&&!ReferenceEquals(smExpired,smRow)
        &&CharStore.GetSkills(smExpired).TryGetValue(tSkill,out var smSk)&&smSk.Level==capBase
        &&CharStore.GetSpSpent(smExpired)==9000-refundExpected
        &&CharStore.AvailableSp(smExpired)==CharStore.TotalSpForLevel(100)-(9000-refundExpected),
        $"skill master expiry clamps skill {tSkill} to {capBase} refund={refundExpected} sp={CharStore.GetSpSpent(smExpired)} skills={string.Join(",",CharStore.GetSkills(smExpired).Select(kv=>kv.Key+":"+kv.Value.Level))}");
    // --- 霸王契约穿戴等级 +10 ---
    var eqRow=new CharRow(203,"local203",0,"cmequip",50,0,JsonSerializer.Serialize(new{
        level=50,job=0,gold=0,inventory=new object[]{new object[]{9,26339,1}},equipment=Array.Empty<object>()}));
    ctDb.Seed(eqRow);
    SetCtSettings(eqRow.AccountId,new Dictionary<byte,long>());
    var eqStore=ctDb.Open();
    var eqGame=new GameServer(ctDb.Cfg,eqStore,ctDb.Log);
    var moveEquip=typeof(GameServer).GetMethod("MoveEquipmentItemspace",ctFlags)!;
    (bool Ok,string Error) TryEquip(CharRow row){
        var ses=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Stream=new MemoryStream()};
        var r=moveEquip.Invoke(eqGame,[ses,(byte)0,(ushort)9,(byte)3,(ushort)0xFFFF,(uint)0])!;
        return ((bool)r.GetType().GetProperty("Ok")!.GetValue(r)!,(string)(r.GetType().GetProperty("Error")!.GetValue(r)??""));
    }
    var eqNo=TryEquip(eqRow);
    Check(!eqNo.Ok, $"equip level 60 at level 50 without conqueror rejected: {eqNo.Error}");
    SetCtSettings(eqRow.AccountId,new Dictionary<byte,long>{{PremiumContracts.ConquerorType,ctNow+3600}});
    var eqYes=TryEquip(eqRow);
    var eqSaved=eqStore.FindCharacter(203)!;
    Check(eqYes.Ok&&CharStore.GetEquipment(eqSaved).Any(e=>e.EquipSlot==17&&e.ItemId==26339),
        $"conqueror allows level 50 wear level 60 (+10): ok={eqYes.Ok} err={eqYes.Error}");
    // --- 晶之契约 ---
    var crRow=new CharRow(204,"local204",0,"cmcrystal",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{367,3037,2}},equipment=Array.Empty<object>()}));
    ctDb.Seed(crRow);
    SetCtSettings(crRow.AccountId,new Dictionary<byte,long>{{PremiumContracts.CrystalType,ctNow+3600}});
    var crStore=ctDb.Open();
    var crGame=new GameServer(ctDb.Cfg,crStore,ctDb.Log);
    var crOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",ctFlags)!.GetValue(crGame)!;
    var crs=new GameSession{Authed=true,Selected=crRow,Account=crRow.AccountId,Phase="Town",Stream=new MemoryStream()};
    crOnline[crRow.Id]=crs;
    async Task SendCr(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",ctFlags)!.Invoke(crGame,[crs.Stream,crs,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> CrFrames(){
        var raw=((MemoryStream)crs.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        crs.Stream.SetLength(0);crs.Stream.Position=0;return list;
    }
    // 未持有黑色小晶块(3033) 选 0 被拒绝：ACK527 [0,0,0] + N488 公告
    await SendCr(527,new byte[]{0,0});
    var crReject=CrFrames();
    Check(crReject.Any(f=>f.Cls==1&&f.Op==527&&f.Body.SequenceEqual(new byte[]{0,0,0}))
        &&crReject.Any(f=>f.Cls==0&&f.Op==488&&f.Body.Length>5&&f.Body[0]==0),"crystal select without crystal rejected with notice488");
    // 选择 4（无色小晶块 3037，拥有 2）
    await SendCr(527,new byte[]{0,4});
    var crAck=CrFrames();
    Check(crAck.Any(f=>f.Cls==1&&f.Op==527&&f.Body.SequenceEqual(new byte[]{1,0,4}))
        &&CharStore.GetCrystalSelection(crStore.FindCharacter(204))==4,"crystal select 4 accepted and persisted");
    // 重复选择 origin1 回放接受
    await SendCr(527,new byte[]{1,4});
    var crReplay=CrFrames();
    Check(crReplay.Any(f=>f.Cls==1&&f.Op==527&&f.Body.SequenceEqual(new byte[]{1,1,4})),"crystal replay accepted with echoed origin");
    // 进城契约投影下发 N889 当前选择
    crs.Selected=crStore.FindCharacter(204);
    await (Task)typeof(GameServer).GetMethod("SendPremiumContractsAsync",ctFlags)!.Invoke(crGame,[crs.Stream,crs])!;
    var crTot=CrFrames();
    Check(crTot.Any(f=>f.Cls==0&&f.Op==889&&f.Body.SequenceEqual(new byte[]{0,4})),"premium projection sends N889 selection");
    // 副本内 30s 周期消耗：首次仅起算，31s 后扣 1 个
    var cycleMethod=typeof(GameServer).GetMethod("MaybeCrystalCycleAsync",ctFlags)!;
    async Task CycleAt(DateTimeOffset at)=>await (Task)cycleMethod.Invoke(crGame,[crs.Stream,crs,at])!;
    crs.Phase="Dungeon";crs.DungeonId=1001;crs.DungeonEnteredAt=DateTimeOffset.UtcNow;
    crs.PremiumDeadlines=new Dictionary<byte,long>{{PremiumContracts.CrystalType,ctNow+3600}};
    var t0=DateTimeOffset.UtcNow;
    await CycleAt(t0);CrFrames();
    await CycleAt(t0.AddSeconds(29));
    Check(CharStore.GetInventory(crStore.FindCharacter(204)).Where(i=>i.ItemId==3037).Sum(i=>i.Count)==2,"crystal cycle waits full 30s");
    await CycleAt(t0.AddSeconds(31));
    var cycFrames=CrFrames();
    Check(CharStore.GetInventory(crStore.FindCharacter(204)).Where(i=>i.ItemId==3037).Sum(i=>i.Count)==1
        &&cycFrames.Any(f=>f.Cls==0&&f.Op==13&&f.Body.Length>3),"crystal cycle consumes 1 at 30s and pushes bag");
    var t1=DateTimeOffset.UtcNow;
    await CycleAt(t1);CrFrames();
    await CycleAt(t1.AddSeconds(31));
    var cycLast=CrFrames();
    Check(CharStore.GetInventory(crStore.FindCharacter(204)).All(i=>i.ItemId!=3037)
        &&cycLast.Any(f=>f.Cls==0&&f.Op==66&&f.Body.Length==11&&f.Body[2]==97&&BitConverter.ToUInt64(f.Body,3)==0)
        &&cycLast.Any(f=>f.Cls==0&&f.Op==889&&f.Body.SequenceEqual(new byte[]{0,255})),"crystal cycle depletion sends N66 0 and N889 FF");
}


// 公会申请/审批/N2公会投影：角色创建公会后 N2 带公会ID/名称/会标；另一角色 C348 申请、C365 待办、C352 名单、C350 批准后入会。
using (var gaDb=new TestDatabase("guild_apply_flow"))
{
    var gaMaster=new CharRow(121,"local121",0,"gamaster",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=500000,inventory=Array.Empty<object>(),equipment=Array.Empty<object>()}));
    var gaApply=new CharRow(122,"local122",0,"gaapply",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=500000,inventory=Array.Empty<object>(),equipment=Array.Empty<object>()}));
    gaDb.Seed(gaMaster,gaApply);
    var gaStore=gaDb.Open();
    gaStore.GuildAction(gaMaster,"create",text:"测试会");
    gaMaster=gaStore.FindCharacter(121)!;
    gaApply=gaStore.FindCharacter(122)!;
    var gaGame=new GameServer(gaDb.Cfg,gaStore,gaDb.Log);
    const BindingFlags gaFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var gaOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",gaFlags)!.GetValue(gaGame)!;
    var gaMs=new GameSession{Authed=true,Selected=gaMaster,Account=gaMaster.AccountId,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};
    var gaAs=new GameSession{Authed=true,Selected=gaApply,Account=gaApply.AccountId,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};
    gaOnline[121]=gaMs;gaOnline[122]=gaAs;
    async Task SendGa(GameSession ses,ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",gaFlags)!.Invoke(gaGame,[ses.Stream,ses,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> GaFrames(GameSession ses){
        var raw=((MemoryStream)ses.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        ses.Stream.SetLength(0);ses.Stream.Position=0;return list;
    }
    byte[] GaText(string text){var bytes=System.Text.Encoding.GetEncoding(54936).GetBytes(text);var w=new List<byte>();Wire.PutU32(w,(uint)bytes.Length);w.AddRange(bytes);return w.ToArray();}
    // N2 公会产生：测试会 6 字节 + 模板名4字节；应含公会ID/名/会标。
    var gaN2=(byte[])typeof(GameServer).GetMethod("UserInfo637For",gaFlags)!.Invoke(gaGame,[gaMs,(byte)2,false])!;
    int gaNameLen=BitConverter.ToInt32(gaN2,147);
    int gaPetStart=151+gaNameLen+6+350+34;
    Check(BitConverter.ToUInt32(gaN2,gaPetStart-5)==1
        &&BitConverter.ToUInt32(gaN2,gaPetStart+15)==6u
        &&System.Text.Encoding.GetEncoding(54936).GetString(gaN2,gaPetStart+19,6)=="测试会"
        &&BitConverter.ToUInt32(gaN2,gaPetStart+19+6)==1
        &&BitConverter.ToUInt16(gaN2,gaPetStart+19+6+4)==0
        &&BitConverter.ToUInt32(gaN2,gaPetStart+19+6+4+2)==1,"mode0 actor carries guild id/name/mark");
    // 另一角色申请
    var applyBody=GaText("测试会").Concat(GaText("请加入")).ToArray();
    await SendGa(gaAs,348,applyBody);
    var applyFrames=GaFrames(gaAs);
    var ack348=applyFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==348);
    Check(ack348.Op==348&&ack348.Body.Length>10&&ack348.Body[0]==1&&BitConverter.ToUInt32(ack348.Body,1)==1
        &&gaStore.ReadGuildBook().Guilds.SingleOrDefault(g=>g.Members.ContainsKey(122))==null,"guild apply ACK348 applied struct");
    await SendGa(gaAs,365,Array.Empty<byte>());
    var pendingFrames=GaFrames(gaAs);
    var n308=pendingFrames.FirstOrDefault(f=>f.Cls==0&&f.Op==308);
    Check(n308.Op==308&&n308.Body.Length>10&&n308.Body[0]==1&&BitConverter.ToUInt32(n308.Body,1)==1,"guild apply C365 returns pending N308");
    await SendGa(gaAs,1446,Array.Empty<byte>());
    var accFrames=GaFrames(gaAs);
    var ack1446=accFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==1446);
    Check(ack1446.Op==1446&&ack1446.Body.Length>20&&ack1446.Body[0]==1&&ack1446.Body[1]==1,"guild apply C1446 includes pending guild directory");
    await SendGa(gaAs,736,Array.Empty<byte>());
    var accAppFrames=GaFrames(gaAs);
    var ack736=accAppFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==736);
    Check(ack736.Op==736&&ack736.Body.Length>10&&ack736.Body[0]==1&&ack736.Body[1]==1,"guild apply C736 lists account application");
    await SendGa(gaMs,352,Array.Empty<byte>());
    var listFrames=GaFrames(gaMs);
    var ack352=listFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==352);
    Check(ack352.Op==352&&ack352.Body.Length>20&&ack352.Body[0]==1&&BitConverter.ToUInt32(ack352.Body,1)==1&&BitConverter.ToUInt32(ack352.Body,5)==122,"guild master C352 lists applicant");
    // 批准入会：ACK350 + 双方 N58/N2/N70/N127 与 352/308
    var approveBody=new List<byte>();Wire.PutU32(approveBody,122);approveBody.Add(1);
    await SendGa(gaMs,350,approveBody.ToArray());
    var approveFrames=GaFrames(gaMs);
    var ack350=approveFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==350);
    var peerFrames=GaFrames(gaAs);
    var peerN2=peerFrames.FirstOrDefault(f=>f.Cls==0&&f.Op==2);
    var joined=gaStore.ReadGuildBook().Guilds.SingleOrDefault(g=>g.Id==1);
    Check(ack350.Op==350&&ack350.Body.Length==6&&ack350.Body[0]==1
        &&approveFrames.Any(f=>f.Cls==0&&f.Op==58)&&approveFrames.Any(f=>f.Cls==0&&f.Op==70)&&approveFrames.Any(f=>f.Cls==0&&f.Op==127)&&approveFrames.Any(f=>f.Cls==1&&f.Op==352)
        &&peerFrames.Any(f=>f.Cls==0&&f.Op==58)&&peerN2.Op==2&&peerFrames.Any(f=>f.Cls==0&&f.Op==70)&&peerFrames.Any(f=>f.Cls==0&&f.Op==127&&f.Body.SequenceEqual(new byte[]{4}))&&peerFrames.Any(f=>f.Cls==0&&f.Op==308&&f.Body.SequenceEqual(new byte[]{0}))
        &&joined!=null&&joined.Members.ContainsKey(122)&&!joined.Applications.Contains(122),
        "guild approve joins applicant and pushes membership packets");
    // 批准后的 N2 公会字段也应存在
    var gaPeerN2=(byte[])typeof(GameServer).GetMethod("UserInfo637For",gaFlags)!.Invoke(gaGame,[gaAs,(byte)2,false])!;
    int gaPeerNameLen=BitConverter.ToInt32(gaPeerN2,147);
    int gaPeerPet=151+gaPeerNameLen+6+350+34;
    Check(BitConverter.ToUInt32(gaPeerN2,gaPeerPet-5)==1&&BitConverter.ToUInt32(gaPeerN2,gaPeerPet+15)==6,"approved member N2 carries guild projection");
}

// 100 客户端公会完整系统（对照 110）：公告/备注/招募、邀请/审批/退会/踢人/任命/转让/解散、
// 公会仓库存取/交换、捐献/扩容/购买内容、公会副本 N731、大厅 N1819、N2 投影与城镇恢复。
using (var gfDb=new TestDatabase("guild_full"))
{
    CharRow MakeGf(int id,string acct,string name,string json)=>new CharRow(id,acct,0,name,100,0,json);
    string InvJson(int gold,object[] inv,Dictionary<string,int>? dur=null,long power=-1)=>JsonSerializer.Serialize(new{
        level=100,job=0,gold,durability=dur??new Dictionary<string,int>(),stats=new Dictionary<string,long>(power>=0?new Dictionary<string,long>{["guild_power_war"]=power}:new Dictionary<string,long>()),
        inventory=inv,equipment=Array.Empty<object>()});
    object[] It(int slot,long item,long count)=>new object[]{slot,item,count};
    var gfMaster=MakeGf(301,"local301","一号",InvJson(5000000,new[]{It(65,2600414,10),It(9,100060745,1),It(66,3261,1800)},new Dictionary<string,int>{{"9",7}},2000));
    var gfMember=MakeGf(302,"local302","二号",InvJson(0,Array.Empty<object>()));
    var gfApply=MakeGf(303,"local303","三号",InvJson(0,Array.Empty<object>()));
    var gfFree=MakeGf(304,"local304","四号",InvJson(0,Array.Empty<object>()));
    var gfFive=MakeGf(305,"local305","五号",InvJson(0,Array.Empty<object>()));
    gfDb.Seed(gfMaster,gfMember,gfApply,gfFree,gfFive);
    var gfStore=gfDb.Open();
    var gfGame=new GameServer(gfDb.Cfg,gfStore,gfDb.Log);
    const BindingFlags gfFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var gfOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",gfFlags)!.GetValue(gfGame)!;
    GameSession NewGf(CharRow row){var ss=new GameSession{Authed=true,Selected=row,Account=row.AccountId,Phase="Town",Town=38,Area=1,Stream=new MemoryStream()};gfOnline[row.Id]=ss;return ss;}
    var gsM=NewGf(gfMaster);var gs2=NewGf(gfMember);var gs3=NewGf(gfApply);var gs4=NewGf(gfFree);var gs5=NewGf(gfFive);
    async Task SendGf(GameSession ses,ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",gfFlags)!.Invoke(gfGame,[ses.Stream,ses,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> GfFrames(GameSession ses){
        var raw=((MemoryStream)ses.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op2=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op2,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        ses.Stream.SetLength(0);ses.Stream.Position=0;return list;
    }
    byte[] GfText(string text){var bytes=System.Text.Encoding.GetEncoding(54936).GetBytes(text);var w=new List<byte>();Wire.PutU32(w,(uint)bytes.Length);w.AddRange(bytes);return w.ToArray();}
    byte[] GfU32(uint v){var w=new List<byte>();Wire.PutU32(w,v);return w.ToArray();}
    byte[] GfConcat(params byte[][] parts)=>parts.SelectMany(x=>x).ToArray();
    void GfSaveGuild(Action<Guild> change){
        using var c=new Npgsql.NpgsqlConnection(gfDb.Cfg.ConnectionString);c.Open();
        using var q=new Npgsql.NpgsqlCommand("SELECT registry FROM fresh_guilds WHERE world=1 FOR UPDATE",c);
        var book=JsonSerializer.Deserialize<CharStore.GuildBook>((string)q.ExecuteScalar()!)!;
        change(book.Guilds.Single());
        q.CommandText="UPDATE fresh_guilds SET registry=@r WHERE world=1";q.Parameters.AddWithValue("r",JsonSerializer.Serialize(book));q.ExecuteNonQuery();
    }
    // 建会
    var gfCreated=gfStore.CreateGuildClient(gsM.Selected,"星辰公会","欢迎来到星辰");
    gsM.Selected=gfCreated.Row;
    int gfId=gfCreated.Guild.Id;
    Check(gfCreated.Guild.Mark==1&&gfCreated.Guild.Notice=="欢迎来到星辰"&&gcMembers(gfId)==1
        &&gfStore.ReadGuildBook().Guilds.Single(g=>g.Id==gfId).Members[301].Grade==1,"guild full create");
    int gcMembers(int id)=>gfStore.ReadGuildBook().Guilds.SingleOrDefault(g=>g.Id==id)?.Members.Count??0;
    // N2 带公会投影（完整校验 DSTR 后专家段标记）
    var gfN2=(byte[])typeof(GameServer).GetMethod("UserInfo637For",gfFlags)!.Invoke(gfGame,[gsM,(byte)2,false])!;
    int gfNameLen=BitConverter.ToInt32(gfN2,147);int gfPet=151+gfNameLen+6+350+34;
    Check(BitConverter.ToUInt32(gfN2,gfPet-5)==(uint)gfId
        &&BitConverter.ToUInt32(gfN2,gfPet+15)==8u
        &&System.Text.Encoding.GetEncoding(54936).GetString(gfN2,gfPet+19,8)=="星辰公会"
        &&BitConverter.ToUInt32(gfN2,gfPet+19+8)==1
        &&BitConverter.ToUInt16(gfN2,gfPet+19+8+4)==0
        &&BitConverter.ToUInt32(gfN2,gfPet+19+8+4+2)==1,"N2 mode0 guild projection shifted correctly");
    // 公告 C154 / 备注 C224
    await SendGf(gsM,154,GfText("公告第一行\n第二行"));
    var gfNotice=GfFrames(gsM);
    Check(gfNotice.Any(f=>f.Cls==1&&f.Op==154&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfNotice.Any(f=>f.Cls==0&&f.Op==141&&f.Body.Length>12)
        &&gfStore.ReadGuildBook().Guilds.Single().Notice=="公告第一行\n第二行","guild notice C154 ACK+N141");
    await SendGf(gsM,224,GfText("我的备注"));
    var gfMemo=GfFrames(gsM);
    Check(gfMemo.Any(f=>f.Cls==1&&f.Op==224&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfMemo.Any(f=>f.Cls==0&&f.Op==197)
        &&gfStore.ReadGuildBook().Guilds.Single().Members[301].Memo=="我的备注","guild memo C224 ACK+N197");
    // 招募 C732：宣传+标签（保留审批入会 mode0）
    uint gfMask=(1u<<5)|(1u<<17);
    await SendGf(gsM,732,GfConcat(GfU32(gfMask),GfText("招募中"),new byte[]{0},GfU32(3),new byte[]{0}));
    var gfRecruit=GfFrames(gsM);
    var gfG=gfStore.ReadGuildBook().Guilds.Single();
    Check(gfRecruit.Any(f=>f.Cls==1&&f.Op==732&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfRecruit.Any(f=>f.Cls==0&&f.Op==70)
        &&gfG.Promotion=="招募中"&&gfG.Tags==3u&&gfG.RecruitmentMode==0,"guild recruitment C732 saved");
    // 搜索 C1445 三种模式与详情 C737
    await SendGf(gsM,1445,GfConcat(new byte[]{0},GfText("星辰")));
    var gfSearch=GfFrames(gsM);
    var gfDir=gfSearch.FirstOrDefault(f=>f.Cls==1&&f.Op==1445);
    Check(gfDir.Op==1445&&gfDir.Body[0]==1&&BitConverter.ToUInt32(gfDir.Body,1)==1
        &&gfDir.Body[5]==0&&gfDir.Body[6]==1&&BitConverter.ToUInt32(gfDir.Body,7)==(uint)gfId,"guild search mode0 name");
    await SendGf(gsM,1445,GfConcat(new byte[]{1},GfText("一号")));
    var gfSearch2=GfFrames(gsM);
    Check(gfSearch2.Any(f=>f.Cls==1&&f.Op==1445&&f.Body[0]==1&&BitConverter.ToUInt32(f.Body,1)==1),"guild search mode1 master");
    await SendGf(gsM,1445,new byte[]{2,1,0,0,0,0});
    var gfSearch3=GfFrames(gsM);
    Check(gfSearch3.Any(f=>f.Cls==1&&f.Op==1445&&f.Body[0]==1&&BitConverter.ToUInt32(f.Body,1)==1),"guild search mode2 tags");
    await SendGf(gsM,737,GfConcat(GfText("星辰公会"),GfU32(0)));
    var gfDetail=GfFrames(gsM);
    var gf737=gfDetail.FirstOrDefault(f=>f.Cls==1&&f.Op==737);
    Check(gf737.Op==737&&gf737.Body[0]==1&&BitConverter.ToUInt32(gf737.Body,1)==(uint)gfId,"guild detail C737");
    // 邀请 302 C151 → N147；C152 接受 → N148，入会 grade4
    await SendGf(gsM,151,GfConcat(new byte[]{1},GfText("二号")));
    var gfInvFrames=GfFrames(gsM);
    var gfN147=GfFrames(gs2);
    Check(gfInvFrames.Any(f=>f.Cls==1&&f.Op==151&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfN147.Any(f=>f.Cls==0&&f.Op==147&&f.Body.Length>20),"guild invite C151 ACK+N147");
    await SendGf(gs2,152,new byte[]{1});
    var gfAcc=GfFrames(gs2);
    var gfInviter=GfFrames(gsM);
    var gfAfterJoin=gfStore.ReadGuildBook().Guilds.Single();
    Check(gfAcc.Any(f=>f.Cls==1&&f.Op==152&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfAcc.Any(f=>f.Cls==0&&f.Op==58)&&gfAcc.Any(f=>f.Cls==0&&f.Op==2)&&gfAcc.Any(f=>f.Cls==0&&f.Op==70)&&gfAcc.Any(f=>f.Cls==0&&f.Op==127&&f.Body.SequenceEqual(new byte[]{4}))
        &&gfInviter.Any(f=>f.Cls==0&&f.Op==148)
        &&gfAfterJoin.Members.ContainsKey(302)&&gfAfterJoin.GradeOf(302)==4,"guild invite accept joins grade4");
    // 成员无权限改招募：ACK732 [0,7,0]
    await SendGf(gs2,732,GfConcat(GfU32(1u<<1),GfText(""),new byte[]{0},GfU32(0),new byte[]{0}));
    var gfRecruitDeny=GfFrames(gs2);
    Check(gfRecruitDeny.Any(f=>f.Cls==1&&f.Op==732&&f.Body.SequenceEqual(new byte[]{0,7,0})),"guild recruitment member denied 7");
    // 申请 303 C348 → ACK348 Applied；C365 N308；C352 列表；C350 批准
    await SendGf(gs3,348,GfConcat(GfText("星辰公会"),GfText("求加入")));
    var gfApplyFrames=GfFrames(gs3);
    var gf348=gfApplyFrames.FirstOrDefault(f=>f.Cls==1&&f.Op==348);
    Check(gf348.Op==348&&gf348.Body[0]==1&&BitConverter.ToUInt32(gf348.Body,1)==(uint)gfId,"guild apply C348 ACK Applied");
    await SendGf(gs3,365,Array.Empty<byte>());
    var gfPending=GfFrames(gs3);
    Check(gfPending.Any(f=>f.Cls==0&&f.Op==308&&f.Body[0]==1&&BitConverter.ToUInt32(f.Body,1)==(uint)gfId),"guild pending C365 N308");
    await SendGf(gs2,352,Array.Empty<byte>());
    var gfNoPerm=GfFrames(gs2);
    Check(gfNoPerm.Any(f=>f.Cls==1&&f.Op==352&&f.Body.SequenceEqual(new byte[]{0,36,0})),"guild applicant list member denied 36");
    await SendGf(gsM,352,Array.Empty<byte>());
    var gfList=GfFrames(gsM);
    var gf352=gfList.FirstOrDefault(f=>f.Cls==1&&f.Op==352);
    Check(gf352.Op==352&&gf352.Body[0]==1&&BitConverter.ToUInt32(gf352.Body,1)==1&&BitConverter.ToUInt32(gf352.Body,5)==303,"guild applicant list C352");
    await SendGf(gsM,350,GfConcat(GfU32(303),new byte[]{1}));
    var gfApproveSelf=GfFrames(gsM);
    var gfApprovePeer=GfFrames(gs3);
    var gfAfterApprove=gfStore.ReadGuildBook().Guilds.Single();
    Check(gfApproveSelf.Any(f=>f.Cls==1&&f.Op==350&&f.Body.Length==6&&f.Body[0]==1)
        &&gfApproveSelf.Any(f=>f.Cls==0&&f.Op==58)&&gfApproveSelf.Any(f=>f.Cls==0&&f.Op==70)&&gfApproveSelf.Any(f=>f.Cls==1&&f.Op==352)
        &&gfApprovePeer.Any(f=>f.Cls==0&&f.Op==58)&&gfApprovePeer.Any(f=>f.Cls==0&&f.Op==2)&&gfApprovePeer.Any(f=>f.Cls==0&&f.Op==308&&f.Body.SequenceEqual(new byte[]{0}))
        &&gfAfterApprove.Members.ContainsKey(303)&&gfAfterApprove.GradeOf(303)==4,"guild approve C350 joins and notifies");
    // 切自由加入后 304 直接入会
    await SendGf(gsM,732,GfConcat(GfU32((1u<<1)|(1u<<5)|(1u<<17)),GfText("自由加入"),new byte[]{0},GfU32(5),new byte[]{1}));
    GfFrames(gsM);
    await SendGf(gs4,348,GfConcat(GfText("星辰公会"),GfText("直接进")));
    var gfFreeFrames=GfFrames(gs4);
    Check(gfFreeFrames.Any(f=>f.Cls==1&&f.Op==348&&f.Body[0]==1)
        &&gfFreeFrames.Any(f=>f.Cls==0&&f.Op==58)&&gfFreeFrames.Any(f=>f.Cls==0&&f.Op==70)
        &&gfStore.ReadGuildBook().Guilds.Single().Members.ContainsKey(304),"guild free join mode joins immediately");
    // 切回审批后 305 申请→撤回
    await SendGf(gsM,732,GfConcat(GfU32(1u<<1),GfText(""),new byte[]{0},GfU32(0),new byte[]{0}));
    GfFrames(gsM);
    await SendGf(gs5,348,GfConcat(GfText("星辰公会"),GfText("待审")));
    GfFrames(gs5);
    Check(gfStore.ReadGuildBook().Guilds.Single().Applications.Contains(305),"guild approval mode stores pending");
    await SendGf(gs5,349,GfU32((uint)gfId));
    GfFrames(gs5);
    Check(!gfStore.ReadGuildBook().Guilds.Single().Applications.Contains(305),"guild application cancel C349");
    // 仓库：C261 查询
    await SendGf(gsM,261,Array.Empty<byte>());
    var gfCargoRead=GfFrames(gsM);
    var gf261=gfCargoRead.FirstOrDefault(f=>f.Cls==1&&f.Op==261);
    Check(gf261.Op==261&&gf261.Body[0]==1&&BitConverter.ToUInt32(gf261.Body,1)==8&&BitConverter.ToUInt16(gf261.Body,5)==0,"guild cargo C261 initial");
    // 存入材料 4 个 → ACK247 + N237(159B) + N13
    byte[] PushBody(byte list,ushort src,uint item,uint cnt,ushort dst){var w=new List<byte>{list};Wire.PutU16(w,src);Wire.PutU32(w,item);Wire.PutU32(w,cnt);Wire.PutU16(w,dst);return w.ToArray();}
    byte[] PopBody(ushort slot,uint item,uint cnt,byte list){var w=new List<byte>();Wire.PutU16(w,slot);Wire.PutU32(w,item);Wire.PutU32(w,cnt);w.Add(list);return w.ToArray();}
    byte[] MoveBody(ushort s,uint si,ushort d,uint di){var w=new List<byte>();Wire.PutU16(w,s);Wire.PutU32(w,si);Wire.PutU16(w,d);Wire.PutU32(w,di);return w.ToArray();}
    await SendGf(gsM,247,PushBody(0,65,2600414,4,0));
    var gfPush=GfFrames(gsM);
    var gf247=gfPush.FirstOrDefault(f=>f.Cls==1&&f.Op==247);
    var gf237=gfPush.FirstOrDefault(f=>f.Cls==0&&f.Op==237);
    Check(gf247.Op==247&&gf247.Body.Length==10&&gf247.Body[0]==1&&BitConverter.ToUInt32(gf247.Body,4)==4&&BitConverter.ToUInt16(gf247.Body,8)==0
        &&gf237.Op==237&&gf237.Body.Length==159&&BitConverter.ToUInt32(gf237.Body,0)==8&&BitConverter.ToUInt16(gf237.Body,4)==1
        &&gfPush.Any(f=>f.Cls==0&&f.Op==13)
        &&CharStore.GetInventory(gfStore.FindCharacter(301)!).Single(i=>i.ItemId==2600414).Count==6,"guild cargo deposit material");
    // 取出 2 个
    await SendGf(gsM,248,PopBody(0,2600414,2,0));
    var gfPop=GfFrames(gsM);
    var gf248=gfPop.FirstOrDefault(f=>f.Cls==1&&f.Op==248);
    Check(gf248.Op==248&&gf248.Body.Length==10&&gf248.Body[0]==1&&BitConverter.ToUInt32(gf248.Body,6)==2
        &&CharStore.GetInventory(gfStore.FindCharacter(301)!).Single(i=>i.ItemId==2600414).Count==8
        &&gfStore.ReadGuildBook().Guilds.Single().CargoItems[0].Count==2,"guild cargo withdraw material");
    // 装备存入保留耐久 → 取出恢复
    gsM.Selected=gfStore.FindCharacter(301)!;
    await SendGf(gsM,247,PushBody(0,9,100060745,1,5));
    GfFrames(gsM);
    var gfCargoGear=gfStore.ReadGuildBook().Guilds.Single().CargoItems[5];
    Check(gfCargoGear.ItemId==100060745&&gfCargoGear.Durability==7
        &&!CharStore.GetInventory(gsM.Selected).Any(i=>i.ItemId==100060745),"guild cargo deposit gear keeps durability");
    await SendGf(gsM,248,PopBody(5,100060745,1,0));
    var gfGearPop=GfFrames(gsM);
    var gfGearSlot=BitConverter.ToUInt16(gfGearPop.First(f=>f.Cls==1&&f.Op==248).Body,4);
    gsM.Selected=gfStore.FindCharacter(301)!;
    Check(CharStore.GetInventory(gsM.Selected).Any(i=>i.Slot==gfGearSlot&&i.ItemId==100060745)
        &&CharStore.GetDurability(gsM.Selected).GetValueOrDefault(gfGearSlot)==7,"guild cargo withdraw gear restores durability");
    // 仓内交换：放入两件不同物品后 C249
    await SendGf(gsM,247,PushBody(0,65,2600414,2,0));GfFrames(gsM);gsM.Selected=gfStore.FindCharacter(301)!;
    await SendGf(gsM,247,PushBody(0,9,100060745,1,1));GfFrames(gsM);gsM.Selected=gfStore.FindCharacter(301)!;
    await SendGf(gsM,249,MoveBody(0,2600414,1,100060745));
    var gfSwap=GfFrames(gsM);
    var gfCargoAfterSwap=gfStore.ReadGuildBook().Guilds.Single().CargoItems;
    Check(gfSwap.Any(f=>f.Cls==1&&f.Op==249&&f.Body.Length==5&&f.Body[0]==1)
        &&gfCargoAfterSwap[0].ItemId==100060745&&gfCargoAfterSwap[1].ItemId==2600414,"guild cargo swap C249");
    // 拒绝：超数量存入 → ACK [0,0,0] + N237 刷新
    await SendGf(gsM,247,PushBody(0,65,2600414,999,2));
    var gfPushBad=GfFrames(gsM);
    Check(gfPushBad.Any(f=>f.Cls==1&&f.Op==247&&f.Body.SequenceEqual(new byte[]{0,0,0}))
        &&gfPushBad.Any(f=>f.Cls==0&&f.Op==237),"guild cargo invalid deposit rejected and refresh N237");
    // 捐献 C346：扣金币、基金增加、ACK + N70 + N13 + N488
    int gfGoldBefore=CharStore.GetGold(gfStore.FindCharacter(301)!);
    await SendGf(gsM,346,BitConverter.GetBytes(10000));
    var gfDonate=GfFrames(gsM);
    Check(gfDonate.Any(f=>f.Cls==1&&f.Op==346&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfDonate.Any(f=>f.Cls==0&&f.Op==70)&&gfDonate.Any(f=>f.Cls==0&&f.Op==13)&&gfDonate.Any(f=>f.Cls==0&&f.Op==488)
        &&CharStore.GetGold(gfStore.FindCharacter(301)!)==gfGoldBefore-10000
        &&gfStore.ReadGuildBook().Guilds.Single().Funds==10000,"guild donate C346");
    // C17 公会聊天与 /公会捐献 命令
    byte[] ChatBody(byte kind2,string text){var w=new List<byte>{kind2,0,0,0,0,0,0};w.AddRange(GfText(text));return w.ToArray();}
    await SendGf(gsM,17,ChatBody(6,"大家好啊"));
    var gfChatSelf=GfFrames(gsM);
    var gfChatPeer=GfFrames(gs2);
    Check(gfChatSelf.Any(f=>f.Cls==1&&f.Op==17&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfChatSelf.Any(f=>f.Cls==0&&f.Op==65&&f.Body[0]==6)
        &&gfChatPeer.Any(f=>f.Cls==0&&f.Op==65),"guild chat C17 ACK+N65 broadcast");
    int gfFundBefore= (int)gfStore.ReadGuildBook().Guilds.Single().Funds;
    await SendGf(gsM,17,ChatBody(6,"/公会捐献 1000"));
    var gfDonateChat=GfFrames(gsM);
    Check(gfDonateChat.Any(f=>f.Cls==1&&f.Op==17&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfDonateChat.Any(f=>f.Cls==0&&f.Op==70)&&gfDonateChat.Any(f=>f.Cls==0&&f.Op==488)
        &&gfStore.ReadGuildBook().Guilds.Single().Funds==gfFundBefore+1000
        ,"guild chat donate command");
    // 仓库扩容 C265：金币100万/公会战点2000/3261券1800
    gsM.Selected=gfStore.FindCharacter(301)!;
    await SendGf(gsM,265,Array.Empty<byte>());
    var gfUp=GfFrames(gsM);
    var gfAfterUp=gfStore.ReadGuildBook().Guilds.Single();
    gsM.Selected=gfStore.FindCharacter(301)!;
    Check(gfUp.Any(f=>f.Cls==1&&f.Op==265&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfUp.Any(f=>f.Cls==0&&f.Op==70)&&gfUp.Any(f=>f.Cls==0&&f.Op==237)&&gfUp.Any(f=>f.Cls==0&&f.Op==13)
        &&gfAfterUp.CargoCapacity==16
        &&CharStore.GetGold(gsM.Selected)==gfGoldBefore-11000-1000000
        &&!CharStore.GetInventory(gsM.Selected).Any(i=>i.ItemId==3261)
        &&(System.Text.Json.Nodes.JsonNode.Parse(gsM.Selected.StateJson)?["stats"]?["guild_power_war"]?.GetValue<long>()??-1)==0,"guild cargo upgrade C265");
    // 公会点购买内容 C753：先给公会点，再买 11(仓库+16)、12(+8)、16/17/18(成员上限)
    GfSaveGuild(g=>g.GuildPoints=1000000);
    await SendGf(gsM,753,GfU32(11));
    var gfBuy=GfFrames(gsM);
    var gfBuyAck=gfBuy.FirstOrDefault(f=>f.Cls==1&&f.Op==753);
    Check(gfBuyAck.Op==753&&gfBuyAck.Body.Length==6&&gfBuyAck.Body[0]==1&&BitConverter.ToUInt32(gfBuyAck.Body,2)==11
        &&gfBuy.Any(f=>f.Cls==0&&f.Op==70)&&gfBuy.Any(f=>f.Cls==0&&f.Op==237)
        &&gfStore.ReadGuildBook().Guilds.Single().CargoCapacity==32,"guild buy content C753 cargo 16");
    await SendGf(gsM,753,GfU32(12));GfFrames(gsM);
    await SendGf(gsM,753,GfU32(16));GfFrames(gsM);
    Check(gfStore.ReadGuildBook().Guilds.Single().CargoCapacity==40&&gfStore.ReadGuildBook().Guilds.Single().MemberCapacity==500,"guild buy content cargo 8 and member 500");
    await SendGf(gsM,753,GfU32(17));GfFrames(gsM);
    await SendGf(gsM,753,GfU32(18));GfFrames(gsM);
    await SendGf(gsM,753,GfU32(17));
    var gfSkip=GfFrames(gsM);
    Check(gfStore.ReadGuildBook().Guilds.Single().MemberCapacity==1000
        &&gfSkip.Any(f=>f.Cls==1&&f.Op==753&&f.Body.SequenceEqual(new byte[]{0,0,0})),"guild buy content member tiers and reject duplicate");
    // 公会副本 C73 → N731；通关 8500 后净化度/公会点/月贡献增加
    await SendGf(gsM,73,Array.Empty<byte>());
    var gfDun=GfFrames(gsM);
    var gf731=gfDun.FirstOrDefault(f=>f.Cls==0&&f.Op==731);
    Check(gf731.Op==731&&gf731.Body.Length==65&&gf731.Body[0]==1&&BitConverter.ToUInt32(gf731.Body,13)==6,"guild dungeon C73 N731 rows");
    var gfClearBefore=gfStore.ReadGuildBook().Guilds.Single().GuildPoints;
    gfStore.GuildAction(gfStore.FindCharacter(301)!,"dungeon-clear",gfId,amount:8500,clearTime:12345);
    await SendGf(gsM,73,Array.Empty<byte>());
    var gfDun2=GfFrames(gsM);
    var gf731b=gfDun2.FirstOrDefault(f=>f.Cls==0&&f.Op==731);
    var gfGaugeG=gfStore.ReadGuildBook().Guilds.Single();
    Check(gfGaugeG.DungeonGauges.GetValueOrDefault(8500u)==150&&gfGaugeG.GuildPoints==gfClearBefore+10
        &&gfGaugeG.Members[301].MonthlyContribution==20
        &&BitConverter.ToUInt32(gf731b.Body,17)==8500&&BitConverter.ToUInt32(gf731b.Body,17+4)==1,"guild dungeon clear updates gauge/points/contribution");
    // 大厅 N1819 与 C1762（条件不足拒绝）
    await SendGf(gsM,339,Array.Empty<byte>());
    var gfInfo=GfFrames(gsM);
    var gf1819=gfInfo.FirstOrDefault(f=>f.Cls==0&&f.Op==1819);
    Check(gf1819.Op==1819&&gf1819.Body.Length==128&&BitConverter.ToUInt32(gf1819.Body,0)==400001060&&BitConverter.ToUInt32(gf1819.Body,4)==1,"guild hall N1819");
    var gfHallBody=new byte[69];BitConverter.GetBytes(1u).CopyTo(gfHallBody,13);BitConverter.GetBytes(400001060u).CopyTo(gfHallBody,17);
    await SendGf(gsM,1762,gfHallBody);
    var gfHall=GfFrames(gsM);
    Check(gfHall.Any(f=>f.Cls==1&&f.Op==1762&&f.Body.Length==9&&f.Body[0]==1&&BitConverter.ToUInt32(f.Body,1)==1&&BitConverter.ToUInt32(f.Body,5)!=0)
        &&gfHall.Any(f=>f.Cls==0&&f.Op==488),"guild hall upgrade C1762 rejected with reason");
    // 职级任命 C126、转让 C155、踢人 C153、退出、解散
    await SendGf(gsM,126,GfConcat(new byte[]{1},GfText("二号"),new byte[]{2}));
    var gfGrade=GfFrames(gsM);
    var gfGradePeer=GfFrames(gs2);
    Check(gfGrade.Any(f=>f.Cls==1&&f.Op==126&&f.Body[0]==1)
        &&gfGradePeer.Any(f=>f.Cls==0&&f.Op==140&&f.Body.SequenceEqual(new byte[]{2}))
        &&gfStore.ReadGuildBook().Guilds.Single().GradeOf(302)==2,"guild grade C126");
    await SendGf(gsM,155,GfConcat(new byte[]{1},GfText("二号")));
    var gfDeleg=GfFrames(gsM);
    var gfDelegPeer=GfFrames(gs2);
    var gfAfterDeleg=gfStore.ReadGuildBook().Guilds.Single();
    bool GfN2Then127(List<(byte Cls,ushort Op,byte[] Body)> fs,byte grade)=>fs.Select((f,i)=>f.Cls==0&&f.Op==2&&i+1<fs.Count
        &&fs[i+1].Cls==0&&fs[i+1].Op==127&&fs[i+1].Body.SequenceEqual(new byte[]{grade})).Any(x=>x);
    Check(gfDeleg.Any(f=>f.Cls==1&&f.Op==155&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfDelegPeer.Any(f=>f.Cls==0&&f.Op==149)&&gfDelegPeer.Any(f=>f.Cls==0&&f.Op==150)
        &&gfDeleg.Any(f=>f.Cls==0&&f.Op==140&&f.Body.SequenceEqual(new byte[]{2}))&&GfN2Then127(gfDeleg,2)
        &&gfDelegPeer.Any(f=>f.Cls==0&&f.Op==140&&f.Body.SequenceEqual(new byte[]{1}))&&GfN2Then127(gfDelegPeer,1)
        &&gfAfterDeleg.Master==302&&gfAfterDeleg.GradeOf(302)==1&&gfAfterDeleg.GradeOf(301)==2,"guild delegate C155");
    await SendGf(gs2,153,GfConcat(new byte[]{1},GfText("一号")));
    var gfKick=GfFrames(gs2);
    var gfKicked=GfFrames(gsM);
    Check(gfKick.Any(f=>f.Cls==1&&f.Op==153&&f.Body[0]==1)
        &&gfKicked.Any(f=>f.Cls==0&&f.Op==151&&f.Body.Length==0)&&gfKicked.Any(f=>f.Cls==0&&f.Op==2)
        &&!gfStore.ReadGuildBook().Guilds.Single().Members.ContainsKey(301),"guild kick C153");
    // 离开公会 C153 空名（304）
    await SendGf(gs4,153,GfConcat(new byte[]{0},GfText("")));
    var gfLeave=GfFrames(gs4);
    Check(gfLeave.Any(f=>f.Cls==1&&f.Op==153&&f.Body[0]==1)
        &&gfLeave.Any(f=>f.Cls==0&&f.Op==151&&f.Body.Length==0)
        &&!gfStore.ReadGuildBook().Guilds.Single().Members.ContainsKey(304),"guild leave C153 empty identity");
    // 仓库非空时解散失败；清空后可解散
    await SendGf(gs2,303,Array.Empty<byte>());
    var gfDis1=GfFrames(gs2);
    Check(gfDis1.Any(f=>f.Cls==1&&f.Op==303&&f.Body.SequenceEqual(new byte[]{0,0,0})),"guild dissolve blocked by cargo");
    // 取出剩余两件物品
    gs2.Selected=gfStore.FindCharacter(302)!;
    // 给会长临时背包空间并取出：slot0 装备、slot1 材料
    var gfCargoNow=gfStore.ReadGuildBook().Guilds.Single().CargoItems;
    foreach(var kv in gfCargoNow.OrderBy(k=>k.Key).ToArray()){
        await SendGf(gs2,248,PopBody((ushort)kv.Key,(uint)kv.Value.ItemId,(uint)kv.Value.Count,0));
        GfFrames(gs2);gs2.Selected=gfStore.FindCharacter(302)!;
    }
    Check(gfStore.ReadGuildBook().Guilds.Single().CargoItems.Count==0,"guild cargo emptied before dissolve");
    await SendGf(gs2,303,Array.Empty<byte>());
    var gfDis2=GfFrames(gs2);
    Check(gfDis2.Any(f=>f.Cls==1&&f.Op==303&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfDis2.Any(f=>f.Cls==0&&f.Op==151&&f.Body.Length==0)&&gfDis2.Any(f=>f.Cls==0&&f.Op==2)
        &&gfStore.ReadGuildBook().Guilds.Count==0,"guild dissolve C303");
    // 城镇恢复：重建公会后调用 RestoreGuildInTownAsync 应推送 N70/N127/N1819
    var gfRestore=gfStore.CreateGuildClient(gfStore.FindCharacter(301)!,"恢复公会","");
    gsM.Selected=gfRestore.Row;gfOnline[301]=gsM;
    var gfRestoreStream=new MemoryStream();var gsRestore=new GameSession{Authed=true,Selected=gfRestore.Row,Account=gfRestore.Row.AccountId,Phase="Town",Stream=gfRestoreStream};gfOnline[301]=gsRestore;
    await (Task)typeof(GameServer).GetMethod("RestoreGuildInTownAsync",gfFlags)!.Invoke(gfGame,[gsRestore.Stream,gsRestore])!;
    var gfRestoreFrames=GfFrames(gsRestore);
    Check(gfRestoreFrames.Any(f=>f.Cls==0&&f.Op==70)&&gfRestoreFrames.Any(f=>f.Cls==0&&f.Op==127&&f.Body.SequenceEqual(new byte[]{1}))
        &&gfRestoreFrames.Any(f=>f.Cls==0&&f.Op==1819&&f.Body.Length==128),"town guild restore sends N70/N127/N1819");
}

// 账号金库：自由交易[free]消耗品/材料可入仓、金币存取C307/C308、仓内交换C19、整理C20 list12。
using (var acDb=new TestDatabase("account_cargo"))
{
    var acHero=new CharRow(901,"local901",0,"cargo901",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=5000000,inventory=new object[]{
            new object[]{121,3166,20},new object[]{122,10312876,5},new object[]{123,10313659,7}}}));
    acDb.Seed(acHero);
    using(var acConn=new NpgsqlConnection(acDb.Cfg.ConnectionString)){
        acConn.Open();
        using var cmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10002,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",acConn);
        cmd.Parameters.AddWithValue("a",acHero.AccountId);
        cmd.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes("{\"Capacity\":8,\"Gold\":0,\"Items\":[]}"));
        cmd.ExecuteNonQuery();
    }
    Check(CharStore.AccountCargoGoldLimit(1)==10_000_000&&CharStore.AccountCargoGoldLimit(8)==100_000_000
        &&CharStore.AccountCargoGoldLimit(240)==400_000_000,"account cargo gold limits by capacity");
    Check(AccountCargoPolicy.Allows(3166,false)&&AccountCargoPolicy.Allows(10312876,false)
        &&AccountCargoPolicy.Allows(490710462,false)&&AccountCargoPolicy.Allows(490710470,false)
        &&AccountCargoPolicy.Allows(490710858,false)&&AccountCargoPolicy.Allows(490710473,false)
        &&!AccountCargoPolicy.Allows(100110012,false),
        "account cargo allows free-trade consumables and materials");
    var acStore=acDb.Open();
    var acGame=new GameServer(acDb.Cfg,acStore,acDb.Log);
    const BindingFlags acFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var acOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",acFlags)!.GetValue(acGame)!;
    var acs=new GameSession{Authed=true,Selected=acHero,Account=acHero.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    acOnline[acHero.Id]=acs;
    async Task SendAc(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",acFlags)!.Invoke(acGame,[acs.Stream,acs,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> AcFrames(){
        var raw=((MemoryStream)acs.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        acs.Stream.SetLength(0);acs.Stream.Position=0;return list;
    }
    byte[] C19(byte sl,ushort ss,uint si,uint cnt,byte dl,ushort ds,uint di){
        var b=new byte[28];b[0]=sl;BitConverter.GetBytes(ss).CopyTo(b,1);BitConverter.GetBytes(si).CopyTo(b,3);
        BitConverter.GetBytes(cnt).CopyTo(b,7);b[11]=dl;BitConverter.GetBytes(ds).CopyTo(b,12);
        BitConverter.GetBytes(di).CopyTo(b,14);BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(b,22);return b;
    }
    // [free] 道具入仓：3166 ×10 到槽5，10312876 ×5 到槽4，10313659 ×7 到槽2
    await SendAc(19,C19(0,121,3166,10,12,5,0));
    var acMove1=AcFrames();
    Check(acMove1.Any(f=>f.Cls==1&&f.Op==19&&f.Body.Length==11&&f.Body[0]==1)
        &&acMove1.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==12)
        &&CharStore.GetInventory(acStore.FindCharacter(901)).Where(i=>i.ItemId==3166).Sum(i=>i.Count)==10,
        "account cargo accepts free-trade material 3166");
    await SendAc(19,C19(0,122,10312876,5,12,4,0));AcFrames();
    await SendAc(19,C19(0,123,10313659,7,12,2,0));AcFrames();
    var acSnap=acStore.AccountCargoSnapshot(acHero.AccountId);
    Check(acSnap["Items"]!.AsArray().Count==3&&acSnap["Items"]!.AsArray().Any(n=>n![0]!.GetValue<int>()==5&&n[1]!.GetValue<long>()==3166),
        "account cargo stores three free-trade items");
    // 仓内整理 C20 list12：按道具ID紧凑排到槽0..2
    await SendAc(20,new byte[]{6,0,0,0,0x10,0x0C,0x18,0x16,0x20,0});
    var acSort=AcFrames();
    var acSorted=acStore.AccountCargoSnapshot(acHero.AccountId)["Items"]!.AsArray();
    Check(acSort.Any(f=>f.Cls==1&&f.Op==20&&f.Body.Length>0&&f.Body[0]==1)
        &&acSort.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==12)
        &&acSorted.Count==3&&acSorted[0]![0]!.GetValue<int>()==0&&acSorted[0]![1]!.GetValue<long>()==3166
        &&acSorted[1]![0]!.GetValue<int>()==1&&acSorted[1]![1]!.GetValue<long>()==10312876
        &&acSorted[2]![0]!.GetValue<int>()==2&&acSorted[2]![1]!.GetValue<long>()==10313659,
        "account cargo sort list12 compacts items by id");
    // 仓内交换：槽0 ↔ 槽2（客户端 count=0/inst=0，dstInst=目标道具）
    await SendAc(19,C19(12,0,0,0,12,2,10313659));
    var acSwap=AcFrames();
    var acSwapped=acStore.AccountCargoSnapshot(acHero.AccountId)["Items"]!.AsArray();
    Check(acSwap.Any(f=>f.Cls==1&&f.Op==19&&f.Body.Length==11&&f.Body[0]==1&&f.Body[8]==12&&BitConverter.ToUInt16(f.Body,9)==2)
        &&acSwapped[0]![0]!.GetValue<int>()==0&&acSwapped[0]![1]!.GetValue<long>()==10313659
        &&acSwapped[2]![0]!.GetValue<int>()==2&&acSwapped[2]![1]!.GetValue<long>()==3166,
        "account cargo swaps item slots C19 12->12");
    // 金币存入 C307 / 取出 C308
    await SendAc(307,BitConverter.GetBytes(1000000u));
    var acDep=AcFrames();
    var acDepAck=acDep.FirstOrDefault(f=>f.Cls==1&&f.Op==307);
    Check(acDepAck.Op==307&&acDepAck.Body.Length==5&&acDepAck.Body[0]==1&&BitConverter.ToUInt32(acDepAck.Body,1)==1000000
        &&acDep.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==0)&&acDep.Any(f=>f.Cls==0&&f.Op==13&&f.Body[0]==12)
        &&CharStore.GetGold(acStore.FindCharacter(901))==4000000
        &&BrandNewCargoGold(acStore,acHero.AccountId)==1000000,
        "account cargo deposit gold C307");
    await SendAc(308,BitConverter.GetBytes(400000u));
    var acWit=AcFrames();
    var acWitAck=acWit.FirstOrDefault(f=>f.Cls==1&&f.Op==308);
    Check(acWitAck.Op==308&&acWitAck.Body.Length==5&&acWitAck.Body[0]==1&&BitConverter.ToUInt32(acWitAck.Body,1)==400000
        &&CharStore.GetGold(acStore.FindCharacter(901))==4400000
        &&BrandNewCargoGold(acStore,acHero.AccountId)==600000,
        "account cargo withdraw gold C308");
    await SendAc(308,BitConverter.GetBytes(2000000u));
    var acOver=AcFrames();
    Check(acOver.Any(f=>f.Cls==1&&f.Op==308&&f.Body.SequenceEqual(new byte[]{0,20,0}))
        &&CharStore.GetGold(acStore.FindCharacter(901))==4400000
        &&BrandNewCargoGold(acStore,acHero.AccountId)==600000,
        "account cargo withdraw over balance rejected");
    // 账号金库整理锁定：锁定槽0后整理不移动该物品，N13 行 [96]=1；解锁后恢复按ID紧凑排列
    await SendAc(705,new byte[]{12,0,0});
    var acLock=AcFrames();
    Check(acLock.Any(f=>f.Cls==1&&f.Op==705&&f.Body.SequenceEqual(new byte[]{1,12,0,0})),
        "account cargo lock C705 ack");
    await SendAc(20,new byte[]{6,0,0,0,0x10,0x0C,0x18,0x16,0x20,0});
    var acLockSort=AcFrames();
    var acLockItems=acStore.AccountCargoSnapshot(acHero.AccountId)["Items"]!.AsArray();
    bool acLockRow=false;
    foreach(var f in acLockSort.Where(f=>f.Cls==0&&f.Op==13&&f.Body.Length>9&&f.Body[0]==12)){
        int at=9;
        while(at+153<=f.Body.Length){
            if(BitConverter.ToUInt16(f.Body,at)==0&&BitConverter.ToUInt32(f.Body,at+2)==10313659u&&f.Body[at+96]==1)acLockRow=true;
            at+=153;
        }
    }
    Check(acLockRow
        &&acLockItems.Count==3
        &&acLockItems.Any(n=>n![0]!.GetValue<int>()==0&&n[1]!.GetValue<long>()==10313659)
        &&acLockItems.Any(n=>n![0]!.GetValue<int>()==1&&n[1]!.GetValue<long>()==3166)
        &&acLockItems.Any(n=>n![0]!.GetValue<int>()==2&&n[1]!.GetValue<long>()==10312876),
        "account cargo sort respects locked slot and row flag");
    await SendAc(706,new byte[]{12,0,0});
    var acUnlock=AcFrames();
    Check(acUnlock.Any(f=>f.Cls==1&&f.Op==706&&f.Body.SequenceEqual(new byte[]{1,12,0,0})),
        "account cargo unlock C706 ack");
    await SendAc(20,new byte[]{6,0,0,0,0x10,0x0C,0x18,0x16,0x20,0});
    AcFrames();
    var acUnlockedItems=acStore.AccountCargoSnapshot(acHero.AccountId)["Items"]!.AsArray();
    Check(acUnlockedItems.Count==3
        &&acUnlockedItems.Any(n=>n![0]!.GetValue<int>()==0&&n[1]!.GetValue<long>()==3166)
        &&acUnlockedItems.Any(n=>n![0]!.GetValue<int>()==1&&n[1]!.GetValue<long>()==10312876)
        &&acUnlockedItems.Any(n=>n![0]!.GetValue<int>()==2&&n[1]!.GetValue<long>()==10313659),
        "account cargo sort compacts after unlock");
    long BrandNewCargoGold(CharStore st,string account){
        var snap=st.AccountCargoSnapshot(account);
        return snap["Gold"]?.Deserialize<long>()??0;
    }
}

// 副本入口统一校验：5107 根特城外可进入；缺房间表的副本拒绝进入而不是发无效 mapId 导致客户端闪退。
using (var dgDb=new TestDatabase("dungeon_guard"))
{
    var dgHero=new CharRow(902,"local902",0,"dungeon902",100,0,JsonSerializer.Serialize(new{
        level=100,job=11,gold=0,fatigue=156,accepted_quests=new uint[]{6371},inventory=new object[]{new object[]{65,10312874,54}},equipment=new object[]{new object[]{13,100060745}}}));
    dgDb.Seed(dgHero);
    Check(!Packets.IsDungeonSupported(5107)&&!Packets.IsDungeonSupported(100000165)
        &&Packets.IsDungeonSupported(100000151)
        &&!Packets.IsDungeonSupported(1)&&!Packets.IsDungeonSupported(3600)
        &&Packets.IsDungeonSupported(200)&&Packets.IsDungeonSupported(530)&&Packets.IsDungeonSupported(4)
        &&Packets.IsDungeonSupported(100000018)&&Packets.IsDungeonSupported(100002511)&&Packets.IsDungeonSupported(100002512)
        &&Packets.RoomMonsterCount(100003442u)==0&&Packets.RoomMonsterCount(100003443u)==19&&Packets.IsBossRoom(100003443u)
        &&Packets.TryGetBossRoomCoords(100002511u,out byte abx,out byte aby)&&abx==1&&aby==0,
        "autogen dungeon rooms/layouts loaded from PVF dgn+map; no-map legacy entries still rejected");
    var q6371=SirocoQuestChain.ForDungeon(5107,new[]{6371u},6371);
    var q6372=SirocoQuestChain.ForDungeon(5107,new[]{6372u},6372);
    var q6378=SirocoQuestChain.ForDungeon(5107,new[]{6378u},6378);
    var q6228=SirocoQuestChain.ForDungeon(100000165,new[]{6228u},6228);
    Check(q6371!=null&&q6371.First==35909u&&q6371.Boss==35916u&&q6371.Target==35916u&&q6371.Maze==0&&q6371.Rooms.Length==8
        &&q6372!=null&&q6372.First==35917u&&q6372.Boss==35925u&&q6372.Maze==1&&q6372.Rooms.Length==9
        &&q6378!=null&&q6378.First==292101549u&&q6378.Boss==292101555u&&q6378.Maze==7&&q6378.Rooms.Length==7
        &&q6228!=null&&q6228.First==100000307u&&q6228.Boss==100000311u&&q6228.Rooms.Length==5
        &&SirocoQuestChain.ForDungeon(5107,Array.Empty<uint>(),0)==null
        &&CharStore.WisdomQuest(6371)&&CharStore.WisdomQuest(6378),
        "quest special dungeon layouts for 6371-6378/6228");
    Check(Packets.RoomMonsterCount(35909u)==4&&Packets.RoomMonsterCount(35916u)==5
        &&Packets.RoomMonsterCount(35925u)==8&&Packets.RoomMonsterCount(292101555u)==1
        &&Packets.IsMapDataReady(35901u)&&Packets.IsMapDataReady(292101137u)&&!Packets.IsMapDataReady(5107u),
        "quest special dungeon rooms loaded from map scripts");
    var q12483=SirocoQuestChain.ForDungeon(100002576,new[]{12483u},0);
    Check(Packets.HasNativeDungeonRooms(100002576)&&Packets.IsDungeonSupported(100002576)&&CharStore.WisdomQuest(12483)
        &&q12483!=null&&q12483.Quest==12483&&q12483.First==100003453u&&q12483.Boss==100003512u&&q12483.Target==100003512u&&q12483.Maze==0&&q12483.Rooms.Length==2
        &&Packets.IsMapDataReady(100003453u)&&Packets.IsMapDataReady(100003512u)
        &&Packets.RoomMonsterCount(100003453u)==0&&Packets.RoomMonsterCount(100003512u)==18
        &&!Packets.IsBossRoom(100003453u)&&Packets.IsBossRoom(100003512u),
        "watcher of crack quest 12483 layout/rooms (18 monsters, boss 109013276)");
    var dgStore=dgDb.Open();
    var dgGame=new GameServer(dgDb.Cfg,dgStore,dgDb.Log);
    const BindingFlags dgFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var dgOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",dgFlags)!.GetValue(dgGame)!;
    var dgs=new GameSession{Authed=true,Selected=dgHero,Account=dgHero.AccountId,Phase="Town",Town=6,Area=1,Stream=new MemoryStream()};
    dgs.AcceptedQuests.Add(6371);
    dgOnline[dgHero.Id]=dgs;
    async Task SendDg(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",dgFlags)!.Invoke(dgGame,[dgs.Stream,dgs,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> DgFrames(){
        var raw=((MemoryStream)dgs.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        dgs.Stream.SetLength(0);dgs.Stream.Position=0;return list;
    }
    int dgFatigueBefore=CharStore.GetFatigue(dgHero);
    var dgBad=new byte[25];BitConverter.GetBytes(1u).CopyTo(dgBad,0);
    await SendDg(16,dgBad);
    var dgBadFrames=DgFrames();
    Check(dgBadFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.SequenceEqual(new byte[]{0,20,0}))
        &&dgBadFrames.Any(f=>f.Cls==0&&f.Op==488)
        &&!dgBadFrames.Any(f=>f.Op==29||f.Op==28)
        &&dgs.Phase=="Town"&&dgs.DungeonId==0&&dgs.MapId==0
        &&CharStore.GetFatigue(dgStore.FindCharacter(902))==dgFatigueBefore,
        "unsupported dungeon rejected without invalid mapId or fatigue charge: "+string.Join(",",dgBadFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    var dgNoQuest=new byte[25];BitConverter.GetBytes(5107u).CopyTo(dgNoQuest,0);BitConverter.GetBytes(6371u).CopyTo(dgNoQuest,16);
    dgs.AcceptedQuests.Clear();
    await SendDg(16,dgNoQuest);
    var dgNoQuestFrames=DgFrames();
    Check(dgNoQuestFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.SequenceEqual(new byte[]{0,20,0}))
        &&dgNoQuestFrames.Any(f=>f.Cls==0&&f.Op==488)&&!dgNoQuestFrames.Any(f=>f.Op==29||f.Op==28)
        &&dgs.Phase=="Town"&&dgs.DungeonId==0&&dgs.MapId==0,
        "quest dungeon 5107 rejected when quest not accepted");
    dgs.AcceptedQuests.Add(6371);
    var dgGood=new byte[25];BitConverter.GetBytes(5107u).CopyTo(dgGood,0);BitConverter.GetBytes(6371u).CopyTo(dgGood,16);
    await SendDg(16,dgGood);
    var dgGoodFrames=DgFrames();
    Check(dgGoodFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.Length==4&&f.Body[0]==1&&f.Body[1]==3)
        &&dgGoodFrames.Any(f=>f.Cls==0&&f.Op==28)&&dgGoodFrames.Any(f=>f.Cls==0&&f.Op==29)
        &&dgs.DungeonId==5107&&dgs.MapId==35909u&&dgs.SirocoChainQuest==6371&&dgs.Phase=="DungeonSelect",
        "quest dungeon 5107 enters via quest layout 6371: "+string.Join(",",dgGoodFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    dgs.Phase="Dungeon";
    var dgMove=new byte[100];dgMove[0]=4;dgMove[1]=0;
    await SendDg(45,dgMove);
    var dgMoveFrames=DgFrames();
    Check(dgMoveFrames.Any(f=>f.Cls==1&&f.Op==45&&f.Body.SequenceEqual(new byte[]{1}))
        &&dgMoveFrames.Any(f=>f.Cls==0&&f.Op==29)
        &&dgs.MapId==35910u&&dgs.Phase=="DungeonSelect"&&dgs.SirocoChainQuest==6371,
        "quest dungeon 5107 moves rooms via quest layout");
    // Character reloads on entry must see the same accepted quest as the session.
    dgs.Selected=dgStore.SetAcceptedQuests(dgs.Account,902,[12483u])!;
    Check(CharStore.GetAcceptedQuests(dgs.Selected).Contains(12483u),"watcher quest 12483 persisted before entry");
    dgs.AcceptedQuests.Clear();dgs.AcceptedQuests.Add(12483);
    dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();
    var dgW=new byte[25];BitConverter.GetBytes(100002576u).CopyTo(dgW,0);
    await SendDg(16,dgW);
    var dgWFrames=DgFrames();
    Check(dgWFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.Length==4&&f.Body[0]==1&&f.Body[1]==3)
        &&dgWFrames.Any(f=>f.Cls==0&&f.Op==29)&&!dgWFrames.Any(f=>f.Op==488)
        &&dgs.DungeonId==100002576&&dgs.MapId==100003453u&&dgs.SirocoChainQuest==12483&&dgs.Phase=="DungeonSelect",
        "watcher of crack story dungeon enters via quest 12483 layout");
    dgs.Phase="Dungeon";
    var dgWMove=new byte[100];dgWMove[0]=1;dgWMove[1]=0;
    await SendDg(45,dgWMove);
    var dgWMoveFrames=DgFrames();
    Check(dgWMoveFrames.Any(f=>f.Cls==1&&f.Op==45&&f.Body.SequenceEqual(new byte[]{1}))
        &&dgWMoveFrames.Any(f=>f.Cls==0&&f.Op==29)
        &&dgs.MapId==100003512u&&dgs.Phase=="DungeonSelect",
        "watcher of crack story dungeon moves to boss room 100003512");
    dgs.Phase="Dungeon";
    async Task DefeatRoom(){
        var actors=dgs.Season?.Monsters ?? Packets.BaseRoomMonsters(dgs.MapId);
        foreach(var actor in actors.Where(m=>m.Item5!=1))
            await SendDg(39,BitConverter.GetBytes((uint)actor.Item1));
    }
    await SendDg(37,[]);
    await DefeatRoom();
    var dgWKillFrames=DgFrames();
    var dgWRow=dgStore.FindCharacter(902)!;
    Check(dgWKillFrames.Any(f=>f.Cls==0&&f.Op==31)&&CharStore.WisdomReady(dgWRow,12483),
        "watcher of crack boss room clear marks quest 12483 ready");
    // 完成任务12483后解锁裂缝注视者/终末的引导（原版要求通关任务12483）。
    var dgDone=dgStore.CompleteQuests("local902",902,new[]{12483u});
    Check(dgDone.Row!=null&&CharStore.GetCompletedQuests(dgDone.Row).Contains(12483),
        "watcher unlock quest 12483 marked completed");
    dgs.Selected=dgDone.Row!;
    // Live entry selects one of multiple V34 watcher routes. Walk the
    // selected graph, using the actual actors and the server's ground drops.
    dgs.AcceptedQuests.Clear();dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();dgs.Op31Sent=false;dgs.SettlementStarted=false;
    int watcherStartFatigue=CharStore.GetFatigue(dgStore.FindCharacter(902)!);
    Check(CharStore.WisdomStoneCount(dgs.Selected)==54 && watcherStartFatigue>=16,"watcher entry budget");
    var agEnter=new byte[25];BitConverter.GetBytes(100002511u).CopyTo(agEnter,0);
    await SendDg(16,agEnter);
    var agFrames=DgFrames();
    var route=dgs.Season!.Dungeon;
    Check(agFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.Length==4&&f.Body[0]==1&&f.Body[1]==3)
        &&agFrames.Any(f=>f.Cls==0&&f.Op==28)&&agFrames.Any(f=>f.Cls==0&&f.Op==29)
        &&dgs.DungeonId==100002511&&route.Id==dgs.DungeonId&&dgs.MapId==route.First&&dgs.Phase=="DungeonSelect"&&dgs.SirocoChainQuest==0,
        "watcher 100002511 enters selected layout "+route.Maze);
    var paths=new Queue<List<SeasonCatalog.Room>>();
    var visited=new HashSet<uint>{route.First};
    paths.Enqueue([route.At(route.First)]);
    List<SeasonCatalog.Room> pathToBoss=[];
    while(paths.TryDequeue(out var trial)){
        var end=trial[^1];
        if(end.Id==route.Boss){pathToBoss=trial;break;}
        foreach(var next in route.Rooms)
            if(route.Move(end,next.X,next.Y)?.Id==next.Id && visited.Add(next.Id))paths.Enqueue([..trial,next]);
    }
    Check(pathToBoss.Count>=2,"watcher has a live path to boss");
    foreach(var room in pathToBoss){
        if(room.Id!=route.First){
            await SendDg(45,[room.X,room.Y,..new byte[98]]);
            var move=DgFrames();
            Check(move.Any(f=>f.Cls==1&&f.Op==45&&f.Body.SequenceEqual(new byte[]{1}))
                &&move.Any(f=>f.Cls==0&&f.Op==29)&&dgs.MapId==room.Id,"watcher move to "+room.Id);
        }
        await SendDg(37,[]);
        await DefeatRoom();
    }
    var agKillFrames=DgFrames();
    Check(dgs.MapId==route.Boss && dgs.WisdomLootGranted &&
        dgs.GroundDrops.Values.Any(d=>d.Map==route.Boss && d.Count>0),"watcher grants ground drops on final kill");
    Check(agKillFrames.Any(f=>f.Cls==0&&f.Op==31)&&dgs.SettlementStarted,
        "watcher boss clear triggers settlement31");
    var agRowAfter=dgStore.FindCharacter(902)!;
    Check(CharStore.WisdomStoneCount(agRowAfter)==27&&CharStore.GetFatigue(agRowAfter)==watcherStartFatigue-8,
        "watcher entry consumes 27 guidance stones and 8 fatigue");
    // 门票不足拒绝进入：再进一次消耗剩余27石；第三次无票被拒绝且不扣疲劳。
    dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;dgs.KilledByMap.Clear();dgs.GroundDrops.Clear();
    await SendDg(16,agEnter);
    var agSecondFrames=DgFrames();
    var agRowSecond=dgStore.FindCharacter(902)!;
    Check(agSecondFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.Length==4&&f.Body[0]==1&&f.Body[1]==3)
        &&dgs.DungeonId==100002511&&dgs.MapId==dgs.Season!.Dungeon.First
        &&CharStore.WisdomStoneCount(agRowSecond)==0&&CharStore.GetFatigue(agRowSecond)==watcherStartFatigue-16,
        "second watcher entry consumes remaining stones and 8 fatigue");
    dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;
    await SendDg(16,agEnter);
    var agNoTicketFrames=DgFrames();
    var agRowDenied=dgStore.FindCharacter(902)!;
    Check(agNoTicketFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.SequenceEqual(new byte[]{0,20,0}))
        &&agNoTicketFrames.Count(f=>f.Cls==1&&f.Op==16)==1
        &&!agNoTicketFrames.Any(f=>f.Op==28||f.Op==29)
        &&dgs.Phase=="Town"&&dgs.DungeonId==0
        &&CharStore.WisdomStoneCount(agRowDenied)==0&&CharStore.GetFatigue(agRowDenied)==watcherStartFatigue-16,
        "watcher entry rejected when tickets insufficient without charging fatigue");
    // 同一地图占多个格子的副本（60：11101 在 (1,0) 和 (1,1)）：换格子清空旧击杀并重新可杀。
    dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.KilledByMap.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;
    var agDup=new byte[25];BitConverter.GetBytes(60u).CopyTo(agDup,0);
    await SendDg(16,agDup);DgFrames();
    dgs.Phase="Dungeon";
    var agKill1=new byte[4];BitConverter.GetBytes(402u).CopyTo(agKill1,0);await SendDg(39,agKill1);DgFrames();
    bool killedBefore=dgs.KilledByMap.TryGetValue(11101u,out var agKilledSet)&&agKilledSet.Contains(402u);
    var dupMove=new byte[100];dupMove[0]=1;dupMove[1]=1;
    await SendDg(45,dupMove);var dupMoveFrames=DgFrames();
    bool resetAfterMove=!dgs.KilledByMap.TryGetValue(11101u,out var agKilledAfter)||!agKilledAfter.Contains(402u);
    Check(killedBefore&&resetAfterMove&&dgs.MapId==11101u&&dgs.Room==3,
        "autogen repeated map cell resets kills when moving to another cell");
    // 自动生成的剧情任务布局（Quest 12430 -> 副本 400001383，迷宫0）：接任务后走 Siroco 任务布局并切房。
    var agLayouts=SirocoQuestChain.Layouts.Value;
    Check(agLayouts.GroupBy(l=>l.Quest).All(g=>g.Count()==1)
        &&SirocoQuestChain.ForDungeon(400001383u,new[]{12430u},12430) is {} aql&&aql.Quest==12430u&&aql.First==400004000u&&aql.Boss==400004001u&&aql.Maze==0&&aql.Rooms.Length==2,
        "autogen quest layout 12430 merged into SirocoQuestChain without duplicate quests");
    dgs.AcceptedQuests.Clear();dgs.AcceptedQuests.Add(12430);dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;
    var aqEnter=new byte[25];BitConverter.GetBytes(400001383u).CopyTo(aqEnter,0);
    await SendDg(16,aqEnter);
    var aqFrames=DgFrames();
    Check(aqFrames.Any(f=>f.Cls==1&&f.Op==16&&f.Body.Length==4&&f.Body[0]==1&&f.Body[1]==3)
        &&aqFrames.Any(f=>f.Cls==0&&f.Op==29)&&dgs.DungeonId==400001383&&dgs.MapId==400004000u&&dgs.SirocoChainQuest==12430,
        "autogen quest dungeon 400001383 enters via quest 12430 layout");
    dgs.Phase="Dungeon";
    var aqMove=new byte[100];aqMove[0]=1;aqMove[1]=0;
    await SendDg(45,aqMove);
    var aqMoveFrames=DgFrames();
    Check(aqMoveFrames.Any(f=>f.Cls==1&&f.Op==45&&f.Body.SequenceEqual(new byte[]{1}))
        &&aqMoveFrames.Any(f=>f.Cls==0&&f.Op==29)&&dgs.MapId==400004001u&&dgs.Room==1,
        "autogen quest dungeon 400001383 moves to boss room 400004001 via quest layout");
    // 空首领房自动结算：501 两房都无怪，进入首领房 15092 读图完成(op37)即发 noti31。
    dgs.AcceptedQuests.Clear();dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.SirocoChainQuest=0;dgs.LoadedStoryRooms.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;dgs.KilledByMap.Clear();
    var zbEnter=new byte[25];BitConverter.GetBytes(501u).CopyTo(zbEnter,0);
    await SendDg(16,zbEnter);DgFrames();
    dgs.Phase="Dungeon";
    var zbMove=new byte[100];zbMove[0]=1;zbMove[1]=0;
    await SendDg(45,zbMove);DgFrames();
    dgs.Phase="DungeonSelect";
    await SendDg(37,Array.Empty<byte>());
    var zbFrames=DgFrames();
    Check(zbFrames.Any(f=>f.Cls==0&&f.Op==31)&&dgs.SettlementStarted&&dgs.DungeonId==501&&dgs.MapId==15092u,
        "autogen empty-enemy boss room triggers clear31 after loading");
    // Check all routes, including cells that differ from the map default.
    var sendMap=typeof(GameServer).GetMethod("StartMapFor",dgFlags)!;
    int checkedCells=0;
    foreach(uint stormId in Enumerable.Range(100000008,143).Select(i=>(uint)i).Prepend(100000003u))
    {
        var layout=Packets.StormRoute(stormId)!;
        var run=new GameSession{DungeonId=stormId,Selected=dgs.Selected};
        for(int idx=0;idx<layout.Length;idx++)
        {
            var cell=layout[idx];
            run.Room=idx; run.MapId=cell[2];
            var wire=(byte[])sendMap.Invoke(dgGame,[run,cell[2],null,(byte)0])!;
            if(wire.Length<18 || wire[0]!=cell[0] || wire[1]!=cell[1] ||
                BitConverter.ToUInt32(wire,14)!=cell[2] || Packets.RoomAt(stormId,wire[0],wire[1]).Index!=idx)
                throw new Exception($"Storm N29/C45 mismatch for {stormId} at {idx} map {cell[2]}");
            checkedCells++;
        }
    }
    Check(checkedCells==864,"Storm Route N29/C45 round-trip for 144 routes and 864 cells");
    // 共享已有地图但布局坐标不同（100000018 的 100000097 布局在 (1,0)，全局表是 (3,1)）：op29 坐标按布局覆盖。
    dgs.Phase="Town";dgs.DungeonId=0;dgs.MapId=0;dgs.Room=0;dgs.LoadedStoryRooms.Clear();dgs.SettlementStarted=false;dgs.Op31Sent=false;dgs.KilledByMap.Clear();
    var ovEnter=new byte[25];BitConverter.GetBytes(100000018u).CopyTo(ovEnter,0);
    await SendDg(16,ovEnter);
    var ovFirst=DgFrames().Last(f=>f.Cls==0&&f.Op==29).Body;
    await SendDg(37,[]);
    await DefeatRoom();
    // Server draws a route on entry. Check both the fixed shared cell
    // and the coordinates sent on the actual route, including hidden ones.
    Check(Packets.RoomAt(100000018,1,0).Index==1 && Packets.StormRoute(100000018)![1][2]==100000097,
        "Storm Route shared cell in layout 100000018");
    var ovRoute=Packets.StormRoute(dgs.DungeonId)!;
    Check(dgs.MapId==ovRoute[0][2] && ovFirst[0]==ovRoute[0][0] && ovFirst[1]==ovRoute[0][1],
        "Storm Route first room");
    var ovMove=new byte[100];ovMove[0]=(byte)ovRoute[1][0];ovMove[1]=(byte)ovRoute[1][1];
    await SendDg(45,ovMove);
    var ovFrames=DgFrames();
    var ov29=ovFrames.LastOrDefault(f=>f.Cls==0&&f.Op==29);
    Check(dgs.MapId==ovRoute[1][2]&&dgs.Room==1&&ov29.Body!=null&&ov29.Body.Length>=2&&ov29.Body[0]==ovMove[0]&&ov29.Body[1]==ovMove[1],
        "Storm Route sends the shared map coordinates after clearing room one");
}

// 背包整理锁定：C705/C706 锁定栏位、整理跳过锁定槽、N13 行 [96]=1、打开数据持久化。
using (var lkDb=new TestDatabase("inventory_lock"))
{
    var lkHero=new CharRow(903,"local903",0,"lock903",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{
            new object[]{121,3166,20},new object[]{122,10312876,5},new object[]{124,10313659,7}}}));
    lkDb.Seed(lkHero);
    Check(CharStore.GetBagSortLocks(lkHero).Count==0,"sort lock starts empty");
    var lkStore=lkDb.Open();
    var lkGame=new GameServer(lkDb.Cfg,lkStore,lkDb.Log);
    const BindingFlags lkFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var lkOnline=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",lkFlags)!.GetValue(lkGame)!;
    var lks=new GameSession{Authed=true,Selected=lkHero,Account=lkHero.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    lkOnline[lkHero.Id]=lks;
    async Task SendLk(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",lkFlags)!.Invoke(lkGame,[lks.Stream,lks,"local",op,body])!;
    List<(byte Cls,ushort Op,byte[] Body)> LkFrames(){
        var raw=((MemoryStream)lks.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        lks.Stream.SetLength(0);lks.Stream.Position=0;return list;
    }
    byte[] LockBody(byte list,ushort slot)=>new byte[]{list,(byte)(slot&0xFF),(byte)(slot>>8)};
    byte[] SortBody=new byte[]{6,0,0,0,0x10,0x00,0x18,0x03,0x20,0x00};
    await SendLk(705,LockBody(0,122));
    var lkAck=LkFrames();
    Check(lkAck.Any(f=>f.Cls==1&&f.Op==705&&f.Body.SequenceEqual(new byte[]{1,0,122,0}))
        &&CharStore.GetBagSortLocks(lkStore.FindCharacter(903)).Contains(122),"bag lock C705 ack and persist");
    await SendLk(20,SortBody);
    var lkSort=LkFrames();
    var sortedInv=CharStore.GetInventory(lkStore.FindCharacter(903));
    bool lkRowFlag=false;
    foreach(var f in lkSort.Where(f=>f.Cls==0&&f.Op==13&&f.Body.Length>=4&&f.Body[0]==0)){
        int count=BitConverter.ToUInt16(f.Body,3);int at=5;
        for(int i=0;i<count&&at+153<=f.Body.Length;i++,at+=153){
            if(BitConverter.ToUInt16(f.Body,at)==122&&BitConverter.ToUInt32(f.Body,at+2)==10312876u&&f.Body[at+96]==1)lkRowFlag=true;
        }
    }
    Check(sortedInv.Any(i=>i.Slot==122&&i.ItemId==10312876)
        &&sortedInv.Any(i=>i.Slot==123&&i.ItemId==10313659)
        &&sortedInv.Any(i=>i.Slot==121&&i.ItemId==3166)
        &&lkRowFlag,"bag sort skips locked slot and projects row flag");
    await SendLk(706,LockBody(0,122));
    var lkUnlock=LkFrames();
    Check(lkUnlock.Any(f=>f.Cls==1&&f.Op==706&&f.Body.SequenceEqual(new byte[]{1,0,122,0}))
        &&CharStore.GetBagSortLocks(lkStore.FindCharacter(903)).Count==0,"bag unlock C706 ack");
    await SendLk(20,SortBody);
    LkFrames();
    var compactInv=CharStore.GetInventory(lkStore.FindCharacter(903));
    Check(compactInv.Any(i=>i.Slot==121&&i.ItemId==3166)
        &&compactInv.Any(i=>i.Slot==122&&i.ItemId==10312876)
        &&compactInv.Any(i=>i.Slot==123&&i.ItemId==10313659),"bag sort compacts after unlock");
    await SendLk(705,LockBody(0,150));
    var lkBad=LkFrames();
    Check(lkBad.Any(f=>f.Cls==1&&f.Op==705&&f.Body.SequenceEqual(new byte[]{0,1,0,0})),"bag lock rejects empty slot");
}

// 通关过的房间再次进入统一按已加载房间恢复(create=0)：不重建地图、不重放房间动作/过场、不重置角色位置。
// 以幽冥监狱 3442 (53628/53629) 为例，53629 不在旧屏障/剧情角色白名单中，仍应恢复为已加载房间。
{
    Check(!Packets.CanResumeLoadedRoom(148,53629,new HashSet<uint>())
        && Packets.CanResumeLoadedRoom(148,53629,new HashSet<uint>{53629}),"loaded room resume helper");
    using var roomDb=new TestDatabase("story_room_3442");
    var roomHero=new CharRow(1,"prison",0,"test",53,2,"""{"level":53,"job":2,"accepted_quests":[3442],"completed_quests":[3441]}""");
    roomDb.Seed(roomHero);
    var roomStore=roomDb.Open();
    var roomGame=new GameServer(roomDb.Cfg,roomStore,roomDb.Log);
    using var roomWire=new MemoryStream();
    var roomSession=new GameSession{Selected=roomHero,Account=roomHero.AccountId,Authed=true,Phase="Dungeon",Stream=roomWire,
        DungeonId=148,SirocoChainQuest=3442,MapId=53628,AcceptedQuests=[3442]};
    roomSession.Roster.Add(roomHero);
    const BindingFlags roomFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",roomFlags)!.GetValue(roomGame)!)[1]=roomSession;
    void RoomDispatch(ushort op,byte x=0,byte y=0)
    {
        var data=new byte[op==45?100:8];
        if(op==45){data[0]=x;data[1]=y;}
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",roomFlags)!.Invoke(roomGame,[roomWire,roomSession,"local",op,data])!).GetAwaiter().GetResult();
    }
    void RoomMove(byte x,byte y,uint map,string expect)
    {
        RoomDispatch(45,x,y);
        Check(roomSession.MapId==map&&roomSession.Phase=="DungeonSelect","story room 3442 move "+map);
        RoomDispatch(37);
        Check(roomSession.Phase=="Dungeon","story room 3442 loaded "+map);
        Check(File.ReadLines(roomDb.Log.Path).Any(line=>line.Contains("story-room quest=3442")
            &&line.Contains($"to={map} ")&&line.Contains(expect)),"story room 3442 state "+map+" "+expect);
    }
    RoomDispatch(37);
    RoomMove(2,2,53629,"create=1 resume=False");
    RoomMove(2,3,53628,"create=0 resume=True");
    RoomMove(2,2,53629,"create=0 resume=True");
    Console.WriteLine("PASS story room 3442 revisit restores loaded rooms with create=0");
}

// 防具耐久归零无客户端 C23 请求时，服务端在耐久结算/进图后按生效的自动修理契约主动触发免费全修；
// 未购契约或无角色服务时保持只掉耐久不修理。
{
    long arNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    int arMax=RepairCatalog.MaxDurability(100060745);
    using var arDb=new TestDatabase("auto_repair_trigger");
    var arHero=new CharRow(120,"local120",0,"auto120",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=500000,inventory=Array.Empty<object>(),
        equipment=new object[]{new object[]{13,100060745}},
        durability=new Dictionary<string,int>{["65549"]=1}}));
    var arNoContract=new CharRow(121,"local121",0,"auto121",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=500000,inventory=Array.Empty<object>(),
        equipment=new object[]{new object[]{13,100060745}},
        durability=new Dictionary<string,int>{["65549"]=1}}));
    arDb.Seed(arHero,arNoContract);
    using(var arConn=new NpgsqlConnection(arDb.Cfg.ConnectionString)){
        arConn.Open();
        using var arCmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10003,@b)",arConn);
        arCmd.Parameters.AddWithValue("a",arHero.AccountId);
        arCmd.Parameters.AddWithValue("b",JsonSerializer.SerializeToUtf8Bytes(new Dictionary<byte,long>{
            {PremiumContracts.ServiceKey(PremiumContracts.AutoRepairSlot),arNow+604800}}));
        arCmd.ExecuteNonQuery();
    }
    var arStore=arDb.Open();
    var arGame=new GameServer(arDb.Cfg,arStore,arDb.Log);
    const BindingFlags arFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var arWear=typeof(GameServer).GetMethod("ApplyEquipmentWearAsync",arFlags)!;
    async Task<List<(byte Cls,ushort Op,byte[] Body)>> arWearOnce(CharRow hero){
        var session=new GameSession{Authed=true,Selected=hero,Account=hero.AccountId,Phase="Dungeon",
            DungeonEnteredAt=DateTimeOffset.UtcNow,Stream=new MemoryStream()};
        await (Task)arWear.Invoke(arGame,[session.Stream,session,false])!;
        var raw=((MemoryStream)session.Stream).ToArray();var list=new List<(byte Cls,ushort Op,byte[] Body)>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        return list;
    }
    var arFrames=await arWearOnce(arStore.FindCharacter(120)!);
    Check(arFrames.Any(f=>f.Cls==1&&f.Op==23&&f.Body.Length==10&&f.Body[0]==1)
        &&arFrames.Any(f=>f.Cls==0&&f.Op==13&&f.Body.Length>0&&f.Body[0]==3)
        &&arFrames.Any(f=>f.Cls==1&&f.Op==897&&f.Body.Length==77&&f.Body[5+6*9+8]==1)
        &&CharStore.GetDurabilityFor(arStore.FindCharacter(120),100060745,65549)==arMax
        &&CharStore.GetServiceUsage(arStore.FindCharacter(120),DateTimeOffset.UtcNow)[6]==1,
        "auto repair triggers on zero durability wear without C23: "+string.Join(",",arFrames.Select(f=>$"{f.Cls}:{f.Op}:{f.Body.Length}")));
    var noFrames=await arWearOnce(arStore.FindCharacter(121)!);
    Check(!noFrames.Any(f=>f.Cls==1&&f.Op==23)
        &&CharStore.GetDurabilityFor(arStore.FindCharacter(121),100060745,65549)==0,
        "no auto repair without active contract");
    Console.WriteLine("PASS auto repair server trigger on armor zero durability");
}

// [rune random box] 护石/符文礼盒统一开盒：魔界大战/圣痕/符文礼盒按 runesystem.etc 的职业与品质概率发放。
{
    using var rbDb=new TestDatabase("rune_random_box");
    var rbHero=new CharRow(130,"local130",0,"rune130",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,grow_type=1,gold=0,inventory=new object[]{
            new object[]{3,490708142,2},
            new object[]{4,490708141,1},
            new object[]{5,490014161,1},
            new object[]{6,10317422,1},
            new object[]{7,490022746,1},
            new object[]{8,490022747,1},
            new object[]{10,490708180,1}
        }}));
    rbDb.Seed(rbHero);
    var rbStore=rbDb.Open();
    var rbFirst=rbStore.OpenGuideTalismanBox(rbHero,3);
    Check(rbFirst.Row!=null&&rbFirst.Reward!=null&&rbFirst.Reward.Slot is >=0 and <80&&rbFirst.Remaining==1
        &&CharStore.IsTalisman(rbFirst.Reward.Item),"talisman box opens magic-box stone 490708142");
    var rbInfo=CharStore.FindTalisman(rbFirst.Reward!.Item);
    Check(rbInfo!=null&&rbInfo.Value.Level==95&&rbInfo.Value.Rarity is 2 or 3,"talisman box reward from pool");
    var rbSecond=rbStore.OpenGuideTalismanBox(rbFirst.Row!,3);
    Check(rbSecond.Row!=null&&rbSecond.Remaining==0&&CharStore.GetInventory(rbSecond.Row).All(i=>i.Slot!=3),"talisman box consumes last stack");
    var rbJob=rbStore.OpenGuideTalismanBox(rbSecond.Row!,4);
    var rbJobInfo=rbJob.Reward==null?null:CharStore.FindTalisman(rbJob.Reward.Item);
    Check(rbJobInfo!=null&&rbJobInfo.Value.Level==95&&rbJobInfo.Value.Rarity==3
        &&rbJobInfo.Value.Jobs.Contains("swordman")&&rbJobInfo.Value.Grows.Contains(1),"talisman box 490708141 job unique");
    var rbRare=rbStore.OpenGuideTalismanBox(rbJob.Row!,5);
    var rbRareInfo=rbRare.Reward==null?null:CharStore.FindTalisman(rbRare.Reward.Item);
    Check(rbRareInfo!=null&&rbRareInfo.Value.Level==95&&rbRareInfo.Value.Rarity==2
        &&rbRareInfo.Value.Jobs.Contains("swordman")&&rbRareInfo.Value.Grows.Contains(1),"talisman box 490014161 job rare");
    var rbRune=rbStore.OpenGuideTalismanBox(rbRare.Row!,6);
    Check(rbRune.Reward!=null&&rbRune.Reward.Slot is >=80 and <320&&rbRune.Remaining==0
        &&CharStore.IsRune(rbRune.Reward.Item)&&RuneBoxCatalog.RuneMeta(rbRune.Reward.Item)!=null,"rune stone 10317422 opens rune");
    var rbRuneJob=rbStore.OpenGuideTalismanBox(rbRune.Row!,7);
    var rbRuneMeta=rbRuneJob.Reward==null?null:RuneBoxCatalog.RuneMeta(rbRuneJob.Reward.Item);
    Check(rbRuneMeta!=null&&rbRuneMeta.Job=="swordman"&&rbRuneMeta.Grow==1
        &&EvildomBossRewards.RuneRarity(rbRuneJob.Reward!.Item)==3,"rune box 490022746 job unique");
    var rbRuneMid=rbStore.OpenGuideTalismanBox(rbRuneJob.Row!,8);
    var rbRuneMidMeta=rbRuneMid.Reward==null?null:RuneBoxCatalog.RuneMeta(rbRuneMid.Reward.Item);
    Check(rbRuneMidMeta!=null&&rbRuneMidMeta.Job=="swordman"&&rbRuneMidMeta.Grow==1
        &&EvildomBossRewards.RuneRarity(rbRuneMid.Reward!.Item)<=2,"rune box 490022747 job normal~rare");
    var rbWrong=rbStore.OpenGuideTalismanBox(rbRuneMid.Row!,10);
    Check(rbWrong.Row==null,"non-box item rejected by rune box open");
    var rbReload=rbDb.Open().FindCharacter(130)!;
    Check(CharStore.GetInventory(rbReload).All(i=>i.ItemId is not (490708142 or 490708141 or 490014161 or 10317422 or 490022746 or 490022747))
        &&CharStore.GetInventory(rbReload).Any(i=>i.Slot==10&&i.ItemId==490708180)
        &&CharStore.GetTalismanItems(rbReload).Count==7
        &&CharStore.GetTalismanItems(rbReload).All(t=>t.Item!=100400000),"rune box rewards persisted");
    Console.WriteLine("PASS rune random boxes open with job/rarity rules");
}

// 升级加速作战(368) 与刃影之歌(2107) 同时开启：681 按活动号分流、创建新角色回传角色ID可绑定、
// 选角 1588 优先显示已指定的升级加速角色；刃影之歌绑定仍独立可用。
{
    using var gbDb=new TestDatabase("growth_both_activities");
    var gbSeed=gbDb.Open();
    new ActivityControl(gbSeed.StateDir).Update(0,true,new[]{
        new ActivityControl.Entry(368,"升级加速作战",true),
        new ActivityControl.Entry(851,"升级加速作战·任务奖励",true),
        new ActivityControl.Entry(2107,"刃影之歌",true)
    });
    gbSeed.CreateAccount("growthboth","fixture-0");
    var gbChar=gbSeed.CreateCharacter("growthboth","gtone",0,0,1)!;
    gbSeed.CreateAccount("growthid","fixture-0");
    var gbIdChar=gbSeed.CreateCharacter("growthid","gtid",3,0,1)!;
    gbSeed.CreateAccount("bladeboth","fixture-0");
    var gbBladeChar=gbSeed.CreateCharacter("bladeboth","bladeone",11,0,5)!;
    var gbStore=gbDb.Open();
    var gbGame=new GameServer(gbDb.Cfg,gbStore,gbDb.Log);
    const BindingFlags gbFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var gbDispatch=typeof(GameServer).GetMethod("DispatchCoreAsync",gbFlags)!;
    (GameSession Session,MemoryStream Wire) gbNewSession(string account,CharRow? candidate=null){
        var s=new GameSession{Account=account,Authed=true,Phase="CharacterList",Stream=new MemoryStream(),NewBladeCandidateId=candidate?.Id??0};
        s.Roster=gbStore.ListCharacters(account);
        return(s,(MemoryStream)s.Stream);
    }
    List<(byte Cls,ushort Op,byte[] Body)> gbFrames(MemoryStream wire){
        var raw=wire.ToArray();var list=new List<(byte,ushort,byte[])>();
        for(int at=0;at+16<=raw.Length;){ushort op=BitConverter.ToUInt16(raw,at+1);int total=BitConverter.ToInt32(raw,at+3);int len=total-16;
            if(len<0||at+total>raw.Length)break;list.Add((raw[at],op,raw.AsSpan(at+16,len).ToArray()));at+=total;}
        return list;
    }
    byte[] gbFields(params uint[] values){var b=new byte[values.Length*4];for(int i=0;i<values.Length;i++)BitConverter.GetBytes(values[i]).CopyTo(b,i*4);return b;}
    void gbSend(GameSession s,MemoryStream wire,ushort op,byte[] body){
        ((Task)gbDispatch.Invoke(gbGame,[wire,s,"local",op,body])!).GetAwaiter().GetResult();
    }
    // 1) 两个活动都开：368 指定已有角色成功（不再被刃影之歌拦截）
    var gbS1=gbNewSession("growthboth");
    gbSend(gbS1.Session,gbS1.Wire,681,gbFields(368,1,0,0));
    var gbReply=gbFrames(gbS1.Wire).LastOrDefault(f=>f.Op==681);
    Check(gbReply.Body.Length==45&&gbReply.Body[0]==1&&BitConverter.ToUInt32(gbReply.Body,1)==368
        &&gbStore.GetGrowthBooster("growthboth").CharId==gbChar.Id,"growth booster binds with blade song open");
    var gbInfo=gbFrames(gbS1.Wire).Where(f=>f.Op==1588).LastOrDefault();
    Check(gbInfo.Body.Length==9&&gbInfo.Body[1]==1&&BitConverter.ToUInt32(gbInfo.Body,2)==0,"growth booster bind 1588 index");
    // 2) 选角刷新 1588 仍显示升级加速角色（不被刃影之歌空状态覆盖）
    gbS1.Wire.SetLength(0);gbSend(gbS1.Session,gbS1.Wire,8,[0,0,0]);
    var gbRoster1588=gbFrames(gbS1.Wire).LastOrDefault(f=>f.Op==1588);
    Check(gbRoster1588.Body.Length==9&&gbRoster1588.Body[1]==1&&BitConverter.ToUInt32(gbRoster1588.Body,2)==0
        &&BitConverter.ToUInt16(gbRoster1588.Body,6)==gbChar.Level,"growth booster roster keeps primary state");
    // 3) 创建新角色后客户端回传角色ID（超出名单下标范围）也能绑定
    var gbS2=gbNewSession("growthid");
    gbSend(gbS2.Session,gbS2.Wire,681,gbFields(368,1,(uint)gbIdChar.Id,0));
    var gbReply2=gbFrames(gbS2.Wire).LastOrDefault(f=>f.Op==681);
    Check(gbReply2.Body.Length==45&&gbReply2.Body[0]==1&&gbStore.GetGrowthBooster("growthid").CharId==gbIdChar.Id,
        "growth booster accepts created character id");
    // 4) 刃影之歌同时开启时仍可独立指定刃影角色（2107 走刃影逻辑）
    var gbS3=gbNewSession("bladeboth",gbBladeChar);
    gbSend(gbS3.Session,gbS3.Wire,681,gbFields(2107,1,0,0));
    var gbReply3=gbFrames(gbS3.Wire).LastOrDefault(f=>f.Op==681);
    Check(gbReply3.Body.Length==45&&gbReply3.Body[0]==1&&gbStore.GetBladeSong("bladeboth").CharId==gbBladeChar.Id
        &&gbStore.GetGrowthBooster("bladeboth").CharId==0,"blade song still binds independently");
    gbS3.Wire.SetLength(0);gbSend(gbS3.Session,gbS3.Wire,8,[0,0,0]);
    var gbRosterBlade=gbFrames(gbS3.Wire).LastOrDefault(f=>f.Op==1588);
    Check(gbRosterBlade.Body.Length==9&&gbRosterBlade.Body[1]==1&&BitConverter.ToUInt32(gbRosterBlade.Body,2)==0,
        "blade song roster shows bound blade character");
    Console.WriteLine("PASS growth booster and blade song coexist for create/bind");
}

// 特殊副本：每日特殊奖励次数按角色/账号持久化并在 N1734 反映；
// 根特皇宫/德洛斯矿山通关按 PVF dungeonspecialreward.etc 发特殊奖励；
// 黑鸦之境每日 4 图允许从普通城镇（切斯特小镇 80/3）进入。
{
    SpecialRewardCatalog.ResetForTests();
    Check(SpecialRewardCatalog.Warmup() == 15 && SpecialRewardCatalog.TryGet(100000180, out var srAlias)
        && srAlias.Id == 100000179 && srAlias.Cap == 2
        && SpecialRewardCatalog.TryGet(400001011, out var srWeek) && srWeek.CountId == 400001010, "special reward catalog blocks");
    using var srDb = new TestDatabase("special_rewards");
    var now = DateTimeOffset.UtcNow;
    string FreshState() => JsonSerializer.Serialize(new { level = 100, job = 0, gold = 0, inventory = Array.Empty<object>() });
    var srHero = new CharRow(910, "sracct", 0, "srhero", 100, 0, FreshState());
    var srHero2 = new CharRow(911, "sracct", 1, "srhero2", 100, 0, FreshState());
    var srGrant = new CharRow(912, "grantacct", 0, "srgrant", 100, 0, FreshState());
    srDb.Seed(srHero, srHero2, srGrant);
    var st = srDb.Open();
    var cur = srHero;
    for (int i = 0; i < 6; i++)
    {
        var q = st.ConsumeSpecialReward(cur, 100000002, now);
        Check(q.Ok && q.Granted && q.Row != null, "special reward consume ghent " + i);
        cur = q.Row!;
    }
    var q7 = st.ConsumeSpecialReward(cur, 100000002, now);
    Check(q7.Ok && !q7.Granted && st.RemainingSpecialReward(cur, 100000002, now) == 0, "special reward ghent daily cap");
    Check(st.RemainingSpecialReward(cur, 100000002, now.AddDays(1)) == 6, "special reward daily reset 06:00");
    var q179 = st.ConsumeSpecialReward(cur, 100000179, now);
    var q180 = st.ConsumeSpecialReward(q179.Row!, 100000180, now);
    var q181 = st.ConsumeSpecialReward(q180.Row!, 100000181, now);
    Check(q179.Granted && q180.Granted && !q181.Granted && st.RemainingSpecialReward(q181.Row!, 100000179, now) == 0,
        "special reward dark temple shared cap");
    cur = q181.Row!;
    for (int i = 0; i < 6; i++) cur = st.ConsumeSpecialReward(cur, 100000548, now).Row ?? cur;
    Check(st.RemainingSpecialReward(cur, 100000548, now) == 0
        && st.RemainingSpecialReward(srHero2, 100000548, now) == 0
        && st.RemainingSpecialReward(cur, 100000548, now.AddDays(8)) == 6, "special reward account-shared weekly cap");
    var countRows = st.SpecialRewardCountRows(cur, now);
    var srPkt = OculusRules.RewardCountsPacket(CharStore.GetDungeonCounts(cur, now), countRows);
    var pktRows = new Dictionary<uint, byte>();
    int pc = 1;
    for (int i = 0; i < srPkt[0]; i++) { pktRows[BitConverter.ToUInt32(srPkt, pc)] = srPkt[pc + 4]; pc += 5; }
    Check(pktRows.TryGetValue(100000002, out byte gRem) && gRem == 0
        && pktRows.TryGetValue(100000179, out byte dtRem) && dtRem == 0
        && pktRows.TryGetValue(100000180, out byte dtAliasRem) && dtAliasRem == 0
        && pktRows.TryGetValue(100000548, out byte revRem) && revRem == 0
        && pktRows.TryGetValue(100000522, out byte bc522Rem) && bc522Rem == 1, "special reward N1734 updated counts");

    var srStore = srDb.Open();
    var srGame = new GameServer(srDb.Cfg, srStore, srDb.Log);
    var srSession = new GameSession
    {
        Selected = srGrant, Account = "grantacct", Authed = true, Phase = "Dungeon",
        DungeonId = 100000002, DungeonDifficulty = 1, DungeonEnteredAt = now,
        Stream = new MemoryStream(), Roster = new List<CharRow> { srGrant }
    };
    var srMethod = typeof(GameServer).GetMethod("GrantSpecialRewardLootAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var grantedRow = ((Task<CharRow>)srMethod.Invoke(srGame, new object[] { srSession.Stream, srSession })!).GetAwaiter().GetResult();
    Check(grantedRow != null && srSession.SpecialRewards.Length >= 2 && srSession.FreeCardClaimed
        && CharStore.GetInventory(grantedRow).Any(i => i.ItemId == 10313056 && i.Count is >= 54 and <= 58)
        && CharStore.GetInventory(grantedRow).Any(i => i.ItemId == 490023243)
        && srStore.RemainingSpecialReward(grantedRow, 100000002, now) == 5,
        "special reward grant ghent materials and decrement count");

    using var bcDb = new TestDatabase("blackcrow_daily_entry");
    var bcHero = new CharRow(920, "bcacct", 0, "bcher", 100, 0, FreshState());
    bcDb.Seed(bcHero);
    var bcStore = bcDb.Open();
    var bcGame = new GameServer(bcDb.Cfg, bcStore, bcDb.Log);
    var bcSession = new GameSession { Selected = bcHero, Account = "bcacct", Authed = true, Phase = "Town", Town = 80, Area = 3, X = 302, Y = 188, GamePort = 20001, Stream = new MemoryStream(), Roster = new List<CharRow> { bcHero } };
    var bcOnline = (ConcurrentDictionary<int, GameSession>)typeof(GameServer).GetField("_online", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bcGame)!;
    bcOnline[bcHero.Id] = bcSession;
    var bcDispatch = typeof(GameServer).GetMethod("DispatchCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var bcBody = new byte[25];
    BitConverter.GetBytes(100000524u).CopyTo(bcBody, 0);
    bcBody[4] = 2;
    ((Task)bcDispatch.Invoke(bcGame, new object[] { bcSession.Stream, bcSession, "local", (ushort)16, bcBody })!).GetAwaiter().GetResult();
    var bcRaw = ((MemoryStream)bcSession.Stream).ToArray();
    var bcOps = new List<ushort>();
    for (int at = 0; at + 16 <= bcRaw.Length;)
    {
        ushort op = BitConverter.ToUInt16(bcRaw, at + 1); int total = BitConverter.ToInt32(bcRaw, at + 3);
        bcOps.Add(op); if (total <= 0) break; at += total;
    }
    Check(bcSession.DungeonId == 100000524 && bcSession.Phase is "DungeonSelect" or "Dungeon" && bcSession.SpecialRunKind == 0
        && bcOps.Contains(16) && CharStore.GetFatigue(bcSession.Selected) == 155,
        "blackcrow daily 524 enters as ordinary dungeon from chest town 80/3");
    // 周常 521 仍要求黑鸦之境特殊频道 107（普通城镇 80/3 拒绝）
    var bcSession2 = new GameSession { Selected = bcHero, Account = "bcacct", Authed = true, Phase = "Town", Town = 80, Area = 3, X = 302, Y = 188, GamePort = 20001, Stream = new MemoryStream(), Roster = new List<CharRow> { bcHero } };
    bcOnline[bcHero.Id] = bcSession2;
    var bcBody521 = new byte[25]; BitConverter.GetBytes(100000521u).CopyTo(bcBody521, 0); bcBody521[4] = 0;
    ((Task)bcDispatch.Invoke(bcGame, new object[] { bcSession2.Stream, bcSession2, "local", (ushort)16, bcBody521 })!).GetAwaiter().GetResult();
    Check(bcSession2.Phase == "Town" && bcSession2.SpecialRunKind == 0 && File.ReadAllText(bcDb.Log.Path).Contains("blackcrow-entry-denied16"),
        "blackcrow weekly still requires special channel");
    Console.WriteLine("PASS special reward quotas, grants and blackcrow daily entry");
}

// 扩展类物品统一逻辑：商城购买直接生效（物品栏/金库/装扮栏/技能类型），
// 活动发放保留可右键物品；专用 opcode 400/422/260 与 507 兜底均可生效。
{
    using var exDb = new TestDatabase("expansion_items");
    string ExState(params object[] inv) => JsonSerializer.Serialize(new
    {
        level = 100, job = 0, grow_type = 1, gold = 0, cera = 0, fatigue = 156,
        inventory = inv
    });
    var exHero = new CharRow(950, "expteam", 0, "exptester", 100, 0, ExState(
        new object[] { 65, 490025819, 1 },
        new object[] { 66, 490005371, 1 },
        new object[] { 67, 490025817, 1 },
        new object[] { 68, 821, 1 },
        new object[] { 69, 110, 1 },
        new object[] { 70, 2683901, 1 }));
    var exCash = new CharRow(951, "cashacct", 0, "cashtester", 100, 0, ExState());
    var exLegacy = new CharRow(952, "legacyacct", 0, "legacytester", 100, 0, ExState(
        new object[] { 10, 110, 1 },
        new object[] { 11, 821, 2 },
        new object[] { 12, 2683901, 1 },
        new object[] { 13, 490005371, 1 }));
    exDb.Seed(exHero, exCash, exLegacy);
    var exStore = exDb.Open();
    Check(exStore.SetCera("expteam", 950, 1000000) != null, "expansion test setup cera exp");
    Check(exStore.SetCera("cashacct", 951, 1000000) != null, "expansion test setup cera cash");
    var exGame = new GameServer(exDb.Cfg, exStore, exDb.Log);
    var exDispatch = typeof(GameServer).GetMethod("DispatchCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var exUserInfo = typeof(GameServer).GetMethod("UserInfo637For", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var exOnline = (ConcurrentDictionary<int, GameSession>)typeof(GameServer).GetField("_online", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(exGame)!;
    GameSession ExSession(CharRow row)
    {
        var s = new GameSession { Selected = row, Account = row.AccountId, Authed = true, Phase = "Town", Town = 38, Area = 0, Stream = new MemoryStream(), Roster = new List<CharRow> { row } };
        exOnline[row.Id] = s;
        return s;
    }
    List<(byte Cls, ushort Op, byte[] Body)> ExFrames(GameSession session)
    {
        var raw = ((MemoryStream)session.Stream).ToArray();
        var list = new List<(byte, ushort, byte[])>();
        for (int at = 0; at + 16 <= raw.Length;)
        {
            ushort op = BitConverter.ToUInt16(raw, at + 1); int total = BitConverter.ToInt32(raw, at + 3); int len = total - 16;
            if (len < 0 || at + total > raw.Length) break;
            list.Add((raw[at], op, raw.AsSpan(at + 16, len).ToArray())); at += total;
        }
        return list;
    }
    void ExSend(GameSession session, ushort op, byte[] body)
    {
        ((Task)exDispatch.Invoke(exGame, new object[] { session.Stream, session, "local", op, body })!).GetAwaiter().GetResult();
    }
    byte[] ExSlot(ushort slot) { var b = new byte[2]; BitConverter.GetBytes(slot).CopyTo(b, 0); return b; }
    byte[] ExUse507(ushort slot, uint action)
    {
        var b = new byte[19]; BitConverter.GetBytes(slot).CopyTo(b, 0); BitConverter.GetBytes(action).CopyTo(b, 7); return b;
    }
    byte[] ExBuy64(uint commodity)
    {
        var b = new byte[19]; b[2] = 1; BitConverter.GetBytes(commodity).CopyTo(b, 7); return b;
    }

    var exS = ExSession(exHero);
    // 1) 成长物品栏扩展券：客户端专用 C2S 422（body U16 slot）直接 +8 格
    ExSend(exS, 422, ExSlot(65));
    var exF422 = ExFrames(exS);
    Check(exF422.Any(f => f.Op == 422 && f.Body.Length == 1 && f.Body[0] == 1)
        && exF422.Any(f => f.Op == 66 && f.Body.SequenceEqual(new byte[] { 11, 0, 8, 0 }))
        && CharStore.GetExpansionStage(exS.Selected!) == 1
        && !CharStore.GetInventory(exS.Selected!).Any(i => i.Slot == 65),
        "C422 inventory expansion ticket +8 slots");
    // 2) 成长银质金库工具 490025817：右键 booster（op160）直接升银质 40 格，不再产出不可用的 110
    exS.Stream!.SetLength(0);
    var exOpenBody = new byte[8]; BitConverter.GetBytes((ushort)67).CopyTo(exOpenBody, 0); BitConverter.GetBytes(1u).CopyTo(exOpenBody, 4);
    ExSend(exS, 160, exOpenBody);
    var exF160 = ExFrames(exS);
    Check(exF160.Any(f => f.Op == 160 && f.Body.Length > 0 && f.Body[0] == 1)
        && exF160.Any(f => f.Op == 66 && f.Body.SequenceEqual(new byte[] { 1, 0, 40, 0 }))
        && CharStore.GetCargoStage(exS.Selected!) == 2 && CharStore.GetCargoCapacity(exS.Selected!) == 40
        && !CharStore.GetInventory(exS.Selected!).Any(i => i.Slot == 67),
        "growth silver cargo booster opens into direct 40-slot cargo upgrade");
    // 3) 通用装扮栏扩展券 490005371 右键（507 任意 action）-> +8 格 + op66 type14 + 装扮栏快照
    exS.Stream!.SetLength(0);
    ExSend(exS, 507, ExUse507(66, 294));
    var exF507 = ExFrames(exS);
    var exAvSnap = exF507.FirstOrDefault(f => f.Op == 13 && f.Body.Length >= 5 && f.Body[0] == 1);
    Check(exF507.Any(f => f.Op == 507 && f.Body.Length == 8 && f.Body[0] == 1)
        && exF507.Any(f => f.Op == 66 && f.Body.SequenceEqual(new byte[] { 14, 0, 8, 0 }))
        && CharStore.GetAvatarStage(exS.Selected!) == 1 && exAvSnap.Body.Length > 0
        && BitConverter.ToUInt16(exAvSnap.Body, 1) == 8,
        "generic avatar expansion ticket via 507 expands avatar bag and snapshot header");
    // 4) 通用金库扩展券（[upgrade cargo]）：专用 C2S 400 + U16 slot
    var exCargoRow = new CharRow(953, "cargoacct", 0, "cargotester", 100, 0, ExState(new object[] { new object[] { 5, 10302218, 1 } }));
    exDb.Seed(exCargoRow);
    var exCS = ExSession(exCargoRow);
    ExSend(exCS, 400, ExSlot(5));
    var exF400 = ExFrames(exCS);
    Check(exF400.Any(f => f.Op == 400 && f.Body.Length == 1 && f.Body[0] == 1)
        && exF400.Any(f => f.Op == 66 && f.Body.SequenceEqual(new byte[] { 1, 0, 24, 0 }))
        && CharStore.GetCargoStage(exCS.Selected!) == 1 && CharStore.GetCargoCapacity(exCS.Selected!) == 24,
        "C400 cargo expansion ticket advances one stage");

    // 5) 商城装扮栏扩展券(1阶段)：commodity 102644 直接生效，不发 2683901 物品
    var exCashS = ExSession(exCash);
    ExSend(exCashS, 64, ExBuy64(102644));
    var exF64a = ExFrames(exCashS);
    Check(exF64a.Any(f => f.Op == 64 && f.Body.Length >= 1 && f.Body[0] == 1)
        && exF64a.Any(f=>f.Op==53 && f.Body.Length==13)
        && exF64a.Any(f=>f.Op==13 && f.Body.Length>=5 && f.Body[0]==1 && BitConverter.ToUInt16(f.Body,1)==8)
        && CharStore.GetAvatarStage(exCashS.Selected!) == 1
        && !CharStore.GetInventory(exCashS.Selected!).Any(i => i.ItemId == 2683901 || i.ItemId == 490005371),
        "cash shop avatar expansion purchases directly without item");
    // 6) 商城技能类型扩展券：commodity 100494 直接解锁第二套技能类型，不发 821 物品
    exCashS.Stream!.SetLength(0);
    ExSend(exCashS, 64, ExBuy64(100494));
    var exF64b = ExFrames(exCashS);
    var exMode0 = (byte[])exUserInfo.Invoke(exGame, new object[] { exCashS, (byte)2, false })!;
    Check(exF64b.Any(f => f.Op == 64 && f.Body.Length >= 1 && f.Body[0] == 1)
        && exF64b.Any(f => f.Op == 2 && f.Body.Length >= 620 && f.Body[619] == 0)
        && exF64b.Any(f => f.Op == 19)
        && CharStore.IsSkillTreeExpanded(exCashS.Selected!)
        && !CharStore.GetInventory(exCashS.Selected!).Any(i => i.ItemId == 821)
        && CharStore.GetSkillTreeSnapshots(exCashS.Selected!).Count == 2
        && exMode0[619] == 0,
        "cash shop skill tree expansion directly unlocks dual skill trees");
    // 再用第二张应被拒绝（已解锁），不扣点券
    int exCeraBefore = exStore.GetCera(exCashS.Selected);
    exCashS.Stream!.SetLength(0);
    ExSend(exCashS, 64, ExBuy64(100494));
    var exF64c = ExFrames(exCashS);
    Check(exF64c.Any(f => f.Op == 64 && f.Body.Length >= 1 && f.Body[0] == 0)
        && exStore.GetCera(exCashS.Selected) == exCeraBefore,
        "cash shop second skill tree purchase rejected without charge");
    // 7) 技能类型切换 C2S 260：第一/第二套技能独立保存并按 active 回包
    var exDistinct = new Dictionary<int, (int Level, int Slot)> { [1] = (1, 1) };
    var exWithActive = exStore.SetSkillsAndSpSpent("cashacct", 951, exDistinct, 0);
    Check(exWithActive != null, "expansion skill tree setup active skills");
    exCashS.Selected = exWithActive!; exCashS.Roster[0] = exWithActive!;
    exCashS.Stream!.SetLength(0);
    ExSend(exCashS, 260, new byte[] { 0 });
    var exF260a = ExFrames(exCashS);
    Check(exF260a.Any(f => f.Op == 260 && f.Body.SequenceEqual(new byte[] { 1, 1 }))
        && CharStore.GetActiveSkillTree(exCashS.Selected!) == 1
        && CharStore.GetSkills(exCashS.Selected!).Count >= 1
        && exF260a.Any(f => f.Op == 19),
        "C260 switches to second skill tree and projects skill info");
    exCashS.Stream!.SetLength(0);
    ExSend(exCashS, 260, new byte[] { 1 });
    var exF260b = ExFrames(exCashS);
    Check(exF260b.Any(f => f.Op == 260 && f.Body.SequenceEqual(new byte[] { 1, 0 }))
        && CharStore.GetActiveSkillTree(exCashS.Selected!) == 0
        && CharStore.GetSkills(exCashS.Selected!).TryGetValue(1, out var exRestored) && exRestored.Level == 1 && exRestored.Slot == 1,
        "C260 switches back and restores first skill tree");
    var exMode1 = (byte[])typeof(GameServer).GetMethod("TownUserInfo549For", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(exGame, new object[] { exCashS })!;
    Check(exMode1.Length > 200, "dual skill tree projects Mode1 with second tree block");

    // 8) 修复前遗留物品：110 转可右键 490025817，821 自动解锁，阶段装扮券自动生效
    var exLegacySaved = exStore.NormalizeExpansionItems(exLegacy);
    Check(exLegacySaved != null
        && CharStore.GetInventory(exLegacySaved!).Any(i => i.Slot == 10 && i.ItemId == 490025817)
        && !CharStore.GetInventory(exLegacySaved!).Any(i => i.ItemId == 821 || i.ItemId == 2683901)
        && CharStore.GetInventory(exLegacySaved!).Any(i => i.Slot == 13 && i.ItemId == 490005371)
        && CharStore.IsSkillTreeExpanded(exLegacySaved!)
        && CharStore.GetAvatarStage(exLegacySaved!) == 1,
        "legacy unusable expansion items normalized");
    // 9) 活动/邮件发放归一化：110 -> 490025817，阶段装扮券 -> 可右键 490005371
    var exGrant = exStore.AddInventoryItem("legacyacct", 952, 110, 1);
    var exGrant2 = exStore.AddInventoryItem("legacyacct", 952, 2683902, 1);
    Check(ExpansionCatalog.UsableGrantVariant(110) == 490025817
        && ExpansionCatalog.UsableGrantVariant(2683902) == 490005371
        && exGrant.Row != null && CharStore.GetInventory(exGrant.Row).Any(i => i.ItemId == 490025817)
        && exGrant2.Row != null && CharStore.GetInventory(exGrant2.Row).Any(i => i.ItemId == 490005371),
        "activity/mail grants supply usable expansion item variants");
    Console.WriteLine("PASS expansion item unified purchase/use/normalize");
}
// 材料栏归类与旧存档迁移：包括商城来源的 [material] 材料（490023244 精炼的魂灭结晶等）进材料栏 121-176；
// 调整箱 15 和带保护动作的保护券 490710315 等留在消耗品栏 65-120。奇异矿石 2683441 属于材料栏；
// BOSS 掉落池按 PVF 独立掉落/智能掉落/特殊奖励 booster 包含 100 级神器/传说/史诗/神话装备，而不是固定保底旧装备。
{
    Check(CharStore.CategoryRange(490023244)==(121,176) && CharStore.CategoryRange(2683441)==(121,176)
        && CharStore.CategoryRange(15)==(65,120) && CharStore.CategoryRange(490710281)==(121,176) && CharStore.CategoryRange(490706388)==(121,176) && CharStore.CategoryRange(490706389)==(121,176)
        && CharStore.CategoryRange(490710315)==(65,120) && CharStore.CategoryRange(1117)==(65,120),
        "material tab keeps only real materials; consumables stay in 65-120");
    using var matDb=new TestDatabase("material_slots");
    var matHero=new CharRow(960,"matacct",0,"mather",100,0,
        JsonSerializer.Serialize(new{level=100,job=0,gold=0,inventory=new object[]{
            new object[]{66,490023244,115}, new object[]{67,15,1}, new object[]{68,1117,1},
            new object[]{121,3166,5}, new object[]{122,10313057,10}, new object[]{5,490710281,5},new object[]{69,490706388,7},new object[]{70,490706389,17},new object[]{126,490710315,1}}}));
    matDb.Seed(matHero);
    var matStore=matDb.Open();
    var matSaved=matStore.NormalizeMaterialSlots(matHero);
    var matInv=CharStore.GetInventory(matSaved);
    Check(matInv.Single(i=>i.ItemId==490023244).Slot is >=121 and <=176
        && matInv.Single(i=>i.ItemId==15).Slot is >=65 and <=120
        && matInv.Single(i=>i.ItemId==1117).Slot is >=65 and <=120
        && matInv.Single(i=>i.ItemId==490710281).Slot is >=121 and <=176
        && matInv.Single(i=>i.ItemId==490706388 && i.Count==7).Slot is >=121 and <=176
        && matInv.Single(i=>i.ItemId==490706389 && i.Count==17).Slot is >=121 and <=176
        && matInv.Single(i=>i.ItemId==490710315).Slot is >=65 and <=120
        && matInv.Single(i=>i.ItemId==10313057).Slot==122,
        "misplaced materials migrate to material tab and misrouted consumables migrate back to 65-120");
    // 账号金库取出商城 [material] 物品：客户端按材料栏空槽下发 160/161，服务端自动落到消耗品栏允许槽而不是拒绝。
    using var cargoRuleDb=new TestDatabase("cargo_material_withdraw");
    var cargoRuleHero=new CharRow(961,"cargorule",0,"cargoruler",100,0,
        JsonSerializer.Serialize(new{level=100,job=0,gold=0,inventory=new object[]{new object[]{121,3166,5}}}));
    cargoRuleDb.Seed(cargoRuleHero);
    using(var cargoRuleConn=new NpgsqlConnection(cargoRuleDb.Cfg.ConnectionString)){
        cargoRuleConn.Open();
        using var cargoRuleCmd=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES(@a,10002,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body",cargoRuleConn);
        cargoRuleCmd.Parameters.AddWithValue("a",cargoRuleHero.AccountId);
        cargoRuleCmd.Parameters.AddWithValue("b",System.Text.Encoding.UTF8.GetBytes("{\"Capacity\":8,\"Gold\":0,\"Items\":[[0,490710281,42],[1,490700411,1]]}"));
        cargoRuleCmd.ExecuteNonQuery();
    }
    var cargoRuleStore=cargoRuleDb.Open();
    var cargoRuleRow=cargoRuleStore.FindCharacter(961)!;
    foreach(var (cargoSlot,item,count,requestedSlot) in new (int,long,uint,ushort)[]{(0,490710281,42,160),(1,490700411,1,161)})
    {
        var moved=cargoRuleStore.MoveAccountCargo(cargoRuleRow,false,cargoSlot,requestedSlot,count,item);
        Check(moved.Row!=null&&moved.Slot is >=65 and <=120
            &&CharStore.GetInventory(moved.Row!).Any(i=>i.Slot==moved.Slot&&i.ItemId==item),
            "account cargo withdraws cash [material] item into consumable slot: "+item);
        cargoRuleRow=moved.Row!;
    }
    Check(cargoRuleStore.AccountCargoSnapshot(cargoRuleHero.AccountId)["Items"]!.AsArray().Count==0,
        "account cargo cash material withdrawal removes vault rows");
    (long Item,long Count) indepHit=(0,0);
    for(int seed=0;seed<200000 && indepHit.Item==0;seed++)
        indepHit=BossDropCatalog.RollIndependent(109010644,0,new Random(seed)).FirstOrDefault();
    Check(indepHit.Item>0 && EquipmentMetadata.Rarity(indepHit.Item)==6 && EquipmentMetadata.Level(indepHit.Item)>=100,
        "pain basement boss independent drop pool contains lv100 legendary equipment");
    (long Item,long Count) indepHit2=(0,0);
    for(int seed=0;seed<200000 && indepHit2.Item==0;seed++)
        indepHit2=BossDropCatalog.RollIndependent(109010778,0,new Random(seed)).FirstOrDefault();
    Check(indepHit2.Item>0 && EquipmentMetadata.Rarity(indepHit2.Item)==6 && EquipmentMetadata.Level(indepHit2.Item)>=100,
        "dark temple boss independent drop pool contains lv100 legendary equipment");
    uint smart100176=0,smart100177=0,smart100002=0;
    for(int seed=0;seed<5000 && smart100176==0;seed++) SpecialRewardCatalog.TryRollSmartDrop(100000176,-1,new Random(seed),out smart100176);
    for(int seed=0;seed<5000 && smart100177==0;seed++) SpecialRewardCatalog.TryRollSmartDrop(100000177,-1,new Random(seed),out smart100177);
    for(int seed=0;seed<5000 && smart100002==0;seed++) SpecialRewardCatalog.TryRollSmartDrop(100000002,-1,new Random(seed),out smart100002);
    Check(smart100176>0 && EquipmentMetadata.Rarity(smart100176)==6 && EquipmentMetadata.Level(smart100176)>=100
        && smart100177>0 && EquipmentMetadata.Rarity(smart100177)==6 && EquipmentMetadata.Level(smart100177)>=100
        && smart100002>0 && EquipmentMetadata.Rarity(smart100002)==3 && EquipmentMetadata.Level(smart100002)>=100,
        "dungeon smart drop pools contain lv100 legendary/unique equipment");
    bool srEpic=false,srMythic=false;
    for(int seed=0;seed<20000 && !(srEpic&&srMythic);seed++){
        var rolled=SpecialRewardCatalog.Roll(100000178,2,-1,new Random(seed));
        if(rolled.Any(x=>EquipmentMetadata.Rarity(x.Item)==4)) srEpic=true;
        if(rolled.Any(x=>EquipmentMetadata.Rarity(x.Item)==7)) srMythic=true;
    }
    Check(srEpic && srMythic, "pain basement special reward booster contains lv100 epic and mythic equipment");
    // 任务 3499 树精繁殖地：epic-quest-layouts 的 Rooms[0] 不是起始图 91644，首房坐标必须按 map id 解析。
    var layout3499=SirocoQuestChain.ForQuest(3499);
    Check(layout3499!=null && layout3499.First==91644 && layout3499.Rooms[0].Id==91641,
        "breeding quest 3499 layout keeps pvf start map 91644");
    var coordGame=new GameServer(matDb.Cfg,matStore,matDb.Log);
    var coordSession=new GameSession{Selected=matHero,Account="matacct",Authed=true,Phase="Dungeon",
        DungeonId=164,SirocoChainQuest=3499,MapId=91644,Room=0,Stream=new MemoryStream(),Roster=new List<CharRow>{matHero}};
    var coordMethod=typeof(GameServer).GetMethod("StartMapFor",BindingFlags.Instance|BindingFlags.NonPublic)!;
    var start29a=(byte[])coordMethod.Invoke(coordGame,new object[]{coordSession,(uint)91644,null!,(byte)0})!;
    coordSession.Room=5;
    var start29b=(byte[])coordMethod.Invoke(coordGame,new object[]{coordSession,(uint)91644,null!,(byte)0})!;
    coordSession.Room=0;
    var start29c=(byte[])coordMethod.Invoke(coordGame,new object[]{coordSession,(uint)91641,null!,(byte)0})!;
    Check(start29a.Length>=2 && start29a[0]==0 && start29a[1]==4
        && start29b[0]==0 && start29b[1]==4 && start29c[0]==0 && start29c[1]==1,
        "story layout start room coordinates resolve by map id");
    Console.WriteLine("PASS material tab classification/migration and special dungeon boss/smart drop pools");
}
// 玩家交易与 C136 好友申请：协议字段、N15 153B 预览行、双角色原子提交与旧存档回滚。
{
    Check(ContactBook.ReadFriendAddName(Convert.FromHexString("08000000B4E0C6A4C8E9D6ED64"))=="脆皮乳猪",
        "C136 friend add request name parse");
    var tradeHeroA=new CharRow(970,"tradea",0,"tradea",100,0,
        JsonSerializer.Serialize(new{level=100,job=0,gold=5000,inventory=new object[]{new object[]{10,100060745,1},new object[]{12,3166,20}}}));
    var tradeHeroB=new CharRow(971,"tradeb",0,"tradeb",100,0,
        JsonSerializer.Serialize(new{level=100,job=0,gold=3000,inventory=new object[]{new object[]{15,3714,5}}}));
    using var tradeDb=new TestDatabase("player_trade");
    tradeDb.Seed(tradeHeroA,tradeHeroB);
    var tradeStore=tradeDb.Open();
    var previewBytes=Packets.TradePreview153(tradeHeroA,12,3166,7,5);
    Check(previewBytes.Length==153 && BitConverter.ToUInt16(previewBytes,0)==5 && BitConverter.ToUInt32(previewBytes,2)==3166 && BitConverter.ToUInt32(previewBytes,6)==7,
        "player trade N15 preview row is a 153-byte core with trade slot");
    var tradeGold=Packets.TradeGold153(1234);
    var tradeRemoved=Packets.TradeRemove153(4);
    Check(tradeGold.Length==153 && BitConverter.ToUInt32(tradeGold,6)==1234
        && BitConverter.ToUInt16(tradeRemoved,0)==4 && BitConverter.ToUInt32(tradeRemoved,2)==uint.MaxValue,
        "player trade gold/remove preview cores");
    string nextA=CharStore.BuildPlayerTradeState(tradeHeroA,tradeHeroB,
        new List<(int,long,long)>{(3,3714,2),(12,3166,20)},4000,new[]{10},new[]{(15,3)});
    string nextB=CharStore.BuildPlayerTradeState(tradeHeroB,tradeHeroA,
        new List<(int,long,long)>{(3,100060745,1),(15,3714,3)},4000,new List<int>(),new[]{(10,3)});
    var committed=tradeStore.CommitPlayerTrade(tradeHeroA,nextA,tradeHeroB,nextB);
    Check(committed!=null,"player trade atomic commit succeeds");
    var savedA=tradeStore.FindCharacter(970)!;
    var savedB=tradeStore.FindCharacter(971)!;
    Check(CharStore.GetGold(savedA)==4000 && CharStore.GetGold(savedB)==4000
        && CharStore.GetInventory(savedA).Any(i=>i.Slot==3&&i.ItemId==3714&&i.Count==2)
        && CharStore.GetInventory(savedB).Any(i=>i.Slot==3&&i.ItemId==100060745&&i.Count==1)
        && CharStore.GetInventory(savedB).Any(i=>i.Slot==15&&i.ItemId==3714&&i.Count==3),
        "player trade persists item and gold exchange on both characters");
    Check(tradeStore.CommitPlayerTrade(tradeHeroA,nextA,tradeHeroB,nextB)==null,
        "stale player trade commit rolls back");
    Console.WriteLine("PASS C136 friend add and player trade state helpers");
}
// 冒险团好友刷新协议：C1676 应答的 N273/N1690/N1364/N1365 与 C1431/C1675 解析。
{
    static byte[] Cat(params byte[][] parts)
    {
        var all = new List<byte>();
        foreach (var p in parts) all.AddRange(p);
        return all.ToArray();
    }
    var groups = FriendPackets.AccountFriendGroups(AccountFriendBook.DefaultGroups());
    Check(groups.Length == 48 && groups[0] == 0 && BitConverter.ToUInt32(groups, 1) == 8
        && FriendPackets.DecodeText(groups.AsSpan(5, 8).ToArray()) == "我的好友",
        "N1690 four friend groups without count byte");
    var accInfo = FriendPackets.AccountFriendInfo(new[]
    {
        new AccountFriendInfoRow(0, 1, "宁小白", 66, 8, 0, 0, "宁小白", "好友", 0, false, 1, 0, 0)
    });
    Check(accInfo[0] == 1 && accInfo[1] == 0 && accInfo[2] == 0 && accInfo[3] == 1
        && BitConverter.ToUInt32(accInfo, 4) == 6,
        "N1364 account friend info row header");
    var accRequests = FriendPackets.AccountFriendRequests(new[]
    {
        new AccountFriendRequestRow(0, "脆皮乳猪", "hello", 2000000000u)
    });
    Check(accRequests[0] == 1 && accRequests[1] == 0 && BitConverter.ToUInt32(accRequests, 2) == 8,
        "N1365 account friend request snapshot");
    var accList = FriendPackets.FriendList(true, new[]
    {
        new FriendListRow(1, 2, "脆皮乳猪", 66, 8, 0, 1)
    });
    Check(BitConverter.ToUInt32(accList, 0) == 0 && BitConverter.ToUInt32(accList, 4) == 1
        && accList[8] == 1 && BitConverter.ToUInt16(accList, 9) == 2 && accList[11] == 8,
        "N273 character friend list full rows");
    var addBody = Cat(FriendPackets.Block("脆皮乳猪", 24), FriendPackets.Block("加个好友", 48),
        new byte[] { 1 }, FriendPackets.Block("备注", 48));
    var parsedAdd = FriendPackets.ReadAddRequest(addBody);
    Check(parsedAdd != null && parsedAdd.AdventureName == "脆皮乳猪" && parsedAdd.Message == "加个好友"
        && parsedAdd.GroupIndex == 1 && parsedAdd.Memo == "备注",
        "C1431 account friend add request parse");
    Check(FriendPackets.FriendAddReply(true).SequenceEqual(new byte[] { 1 })
        && FriendPackets.FriendAddReply(false, 18).SequenceEqual(new byte[] { 0, 18, 0 }),
        "account friend add reply layout");
    var groupReq = new byte[61];
    for (int i = 0; i < 4; i++)
    {
        groupReq[13 + i] = (byte)i;
        var nameBytes = FriendPackets.Block("组" + i, 10);
        Array.Copy(nameBytes, 4, groupReq, 17 + i * 11, nameBytes.Length - 4);
    }
    var parsedGroups = FriendPackets.ReadUpdateGroupsRequest(groupReq);
    Check(parsedGroups != null && parsedGroups.Length == 4 && parsedGroups[2].Icon == 2
        && parsedGroups[2].Name == "组2", "C1675 account friend group update parse");
    var defaultBook = AccountFriendBook.Normalize(null);
    Check(defaultBook.Groups.Length == 4 && defaultBook.Groups.All(g => g.Name.Length > 0),
        "account friend default groups are initialized");
    Console.WriteLine("PASS account friend refresh protocol builders and parsers");
}

// 无限疲劳活动：GM 活动开关写入 activities.json，统一扣减入口在开关开启时不扣疲劳，关闭后恢复扣减。
{
    using var ufDb=new TestDatabase("unlimited_fatigue");
    var ufHero=Hero(140,0,[[65,10312874,60]],0);
    ufDb.Seed(ufHero);
    var ufStore=ufDb.Open();
    var ufStateDir=Path.Combine(ufDb.Root,"state");
    var ufAct=new ActivityControl(ufStateDir);
    ufAct.OnUnlimitedFatigueChanged=on=>ufStore.SetUnlimitedFatigue(on);
    Check(!ufStore.UnlimitedFatigue&&!ufAct.Read().UnlimitedFatigue,"infinite fatigue defaults off");
    ufStore.SetFatigue(ufHero.AccountId,ufHero.Id,100);
    var ufRow=ufStore.FindCharacter(ufHero.Id)!;
    Check(CharStore.GetFatigue(ufRow)==100,"fatigue fixture set to 100");
    var ufNow=DateTimeOffset.UtcNow;
    using(var doc=JsonDocument.Parse("""{"revision":0,"masterEnabled":true,"unlimitedFatigue":true,"changes":[]}"""))
    {
        var updated=GmApplication.ApplyActivityUpdate(ufAct,doc.RootElement);
        Check(updated.UnlimitedFatigue&&ufStore.UnlimitedFatigue,"GM activity update enables infinite fatigue");
    }
    var ufCharged=ufStore.ChargeFatigue(ufHero.AccountId,ufHero.Id,8);
    Check(ufCharged.Remaining==100&&CharStore.GetFatigue(ufStore.FindCharacter(ufHero.Id)!)==100,
        "ChargeFatigue keeps balance while infinite fatigue is on");
    var ufWatcher=ufStore.SpendWatcherEntry(ufStore.FindCharacter(ufHero.Id)!);
    Check(ufWatcher!=null&&CharStore.GetFatigue(ufWatcher.Row)==100,
        "watcher entry unified deduction keeps balance while infinite fatigue is on");
    var ufWisdom=ufStore.SpendWisdomEntry(ufStore.FindCharacter(ufHero.Id)!,true,ufNow.ToUnixTimeSeconds());
    Check(ufWisdom.Row!=null&&CharStore.GetFatigue(ufWisdom.Row)==100,
        "wisdom entry unified deduction keeps balance while infinite fatigue is on");
    var ufExile=ufStore.StartExileParty(new[]{ufStore.FindCharacter(ufHero.Id)!},0,ufNow)?.SingleOrDefault();
    Check(ufExile!=null&&CharStore.GetFatigue(ufExile)==100,
        "exile entry unified deduction keeps balance while infinite fatigue is on");
    using(var doc=JsonDocument.Parse("""{"revision":1,"masterEnabled":true,"unlimitedFatigue":false,"changes":[]}"""))
    {
        var updated=GmApplication.ApplyActivityUpdate(ufAct,doc.RootElement);
        Check(!updated.UnlimitedFatigue&&!ufStore.UnlimitedFatigue,"GM activity update disables infinite fatigue");
    }
    var ufNormal=ufStore.ChargeFatigue(ufHero.AccountId,ufHero.Id,8);
    Check(ufNormal.Remaining==92&&CharStore.GetFatigue(ufStore.FindCharacter(ufHero.Id)!)==92,
        "ChargeFatigue deducts again after infinite fatigue is off");
    var ufReload=new ActivityControl(ufStateDir);
    Check(!ufReload.Read().UnlimitedFatigue,"infinite fatigue switch persisted in activities.json");
    Console.WriteLine("PASS infinite fatigue activity switch and unified deduction");
}

// 掉落管理：风暴航路金币/材料配置存 fresh_drops，掉落逻辑即时读取；目录元数据供 GM 页面自动渲染。
{
    using var drDb=new TestDatabase("drops");
    var drHero=Hero(142,0,[],0);
    drDb.Seed(drHero);
    var drStore=drDb.Open();
    var drAct=new DropControl(drStore,drDb.Log);
    var drDefault=drAct.Read();
    Check(drDefault.Revision==0&&drDefault.Value("storm","killBossGoldMin")==900&&drDefault.Value("storm","killBossGoldMax")==1500
        &&drDefault.Value("storm","killNormalGoldChance")==20&&drDefault.Value("storm","killNormalGoldMin")==180&&drDefault.Value("storm","killNormalGoldMax")==360
        &&drDefault.Value("storm","eliteOreCount")==1&&drDefault.Value("storm","hiddenBossOreCount")==1
        &&drDefault.Value("storm","stoneChance")==80&&drDefault.Value("storm","stoneCount")==1
        &&drDefault.Value("storm","clearRateMin")==170&&drDefault.Value("storm","clearRateMax")==230
        &&drDefault.Value("endguide","stoneMin")==7&&drDefault.Value("endguide","stoneMax")==11,"drop defaults");
    var drElite=StormMaterials.Roll(100000092,100000092,5000,1,_=>0,drDefault);
    Check(drElite.Count==1&&drElite[0].Item==10312876&&drElite[0].Count==1,"storm elite default ore");
    var drBoss=StormMaterials.Roll(100000092,100000092,109010261,3,_=>0,drDefault);
    Check(drBoss.Count==1&&drBoss[0].Item==10312874&&drBoss[0].Count==1,"storm boss default stone");
    Check(StormMaterials.Roll(100000092,100000092,109010261,3,_=>9000,drDefault).Count==0,"storm boss stone chance respected");
    Check(StormMaterials.Roll(100000001,100000001,1,0,_=>0,drDefault).Count==0,"storm material roll ignores non-storm dungeon");
    for(int i=0;i<100;i++){
        int drBossGold=StormMaterials.RollKillBossGold(drDefault), drNormalGold=StormMaterials.RollKillNormalGold(drDefault);
        uint drClear=StormMaterials.RollClearGold(drDefault,100);
        Check(drBossGold>=900&&drBossGold<=1500&&drClear>=17000&&drClear<=23000,"storm gold default range");
        Check(drNormalGold==0||(drNormalGold>=180&&drNormalGold<=360),"storm normal gold default range");
    }
    using(var doc=JsonDocument.Parse("""{"revision":0,"values":{"storm":{"killBossGoldMin":2000,"killBossGoldMax":2000,"killNormalGoldChance":100,"killNormalGoldMin":50,"killNormalGoldMax":50,"eliteOreCount":3,"hiddenBossOreCount":2,"stoneChance":100,"stoneCount":4,"clearRateMin":300,"clearRateMax":300}}}"""))
    {
        var updated=GmApplication.ApplyDropUpdate(drAct,doc.RootElement);
        Check(updated.Revision==1&&updated.Value("storm","eliteOreCount")==3&&updated.Value("storm","stoneCount")==4,"GM drops update applies");
        Check(StormMaterials.RollKillBossGold(updated)==2000&&StormMaterials.RollKillNormalGold(updated)==50&&StormMaterials.RollClearGold(updated,100)==30000,"storm gold follows drops settings");
        var drElite2=StormMaterials.Roll(100000092,100000092,5000,1,_=>0,updated);
        Check(drElite2.Count==1&&drElite2[0].Item==10312876&&drElite2[0].Count==3,"storm elite ore follows drops settings");
        var drHidden=StormMaterials.Roll(100000139,100000218,109010261,3,_=>0,updated);
        Check(drHidden.Any(x=>x.Item==10312876&&x.Count==2)&&drHidden.Any(x=>x.Item==10312874&&x.Count==4),"storm hidden boss ore and stone follow drops settings");
    }
    using(var doc=JsonDocument.Parse("""{"revision":1,"values":{"endguide":{"stoneMin":5,"stoneMax":9}}}"""))
    {
        var updated=GmApplication.ApplyDropUpdate(drAct,doc.RootElement);
        Check(updated.Revision==2&&updated.Value("endguide","stoneMin")==5&&updated.Value("endguide","stoneMax")==9,"GM end guide stone quantity update applies");
    }
    var drReload=new DropControl(drDb.Open(),drDb.Log);
    Check(drReload.Read().Revision==2&&drReload.Read().Value("storm","killBossGoldMax")==2000&&drReload.Read().Value("storm","clearRateMin")==300
        &&drReload.Read().Value("endguide","stoneMin")==5&&drReload.Read().Value("endguide","stoneMax")==9,"drop settings persisted in fresh_drops");
    bool drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":2,"values":{"storm":{"killBossGoldMin":5000,"killBossGoldMax":100}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected&&drReload.Read().Revision==2,"drop settings reject min above max");
    drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":2,"values":{"endguide":{"stoneMin":12,"stoneMax":4}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected&&drReload.Read().Revision==2,"end guide stone settings reject min above max");
    drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":2,"values":{"storm":{"stoneChance":101}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected,"drop settings reject out of range");
    drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":2,"values":{"endguide":{"stoneMax":10001}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected&&drReload.Read().Revision==2,"end guide stone settings reject out of range");
    drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":2,"values":{"unknown":{"x":1}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected,"drop settings reject unknown dungeon");
    drRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":1,"values":{"storm":{"stoneCount":2}}}""");
        GmApplication.ApplyDropUpdate(drReload,badDoc.RootElement);
    }catch(InvalidDataException){drRejected=true;}
    Check(drRejected,"drop settings reject stale revision");
    var drStatus=JsonSerializer.Serialize(DropControl.Status(drReload.Read()));
    Check(drStatus.Contains("\"Dungeons\"")&&drStatus.Contains("\"storm\"")&&drStatus.Contains("\"clearRateMax\"")
        &&drStatus.Contains("\"endguide\"")&&drStatus.Contains("\"stoneMin\"")&&drStatus.Contains("\"stoneMax\""),"drop status exposes catalog for GM page");
    Console.WriteLine("PASS storm route drops via GM drop management");
}

// 智慧的引导、裂缝注视者、终末的引导：GM 概率配置存 fresh_drops，万分比输入，服务端即时读取。
{
    using var wrDb=new TestDatabase("drops_rates");
    wrDb.Seed(Hero(142,0,[],0));
    var wrAct=new DropControl(wrDb.Open(),wrDb.Log);
    var wrDefault=wrAct.Read();
    Check(wrDefault.Revision==0
        &&wrDefault.Value("wisdom","epicWeight")==1300&&wrDefault.Value("wisdom","mythicWeight")==7
        &&wrDefault.Value("watcher","epicWeight")==1300&&wrDefault.Value("watcher","mythicWeight")==7
        &&wrDefault.Value("endguide","mythicWeight")==7,"wisdom/watcher/endguide rate defaults");
    byte WisdomRoll(long first,long second){
        int calls=0;
        return DungeonRewards.PrepareWisdom(0,bound=>{int n=calls++;return n==0?first:n==1?second:0L;},
            epicPerTenThousand:5000,mythicPerTenThousand:1000).NativeType;
    }
    Check(WisdomRoll(9999,0)==6&&WisdomRoll(10000,0)==3,"wisdom rate override mythic boundary 10%");
    byte EpicRoll(long second){
        int calls=0;
        return DungeonRewards.PrepareWisdom(0,bound=>{int n=calls++;return n==0?20000L:n==1?second:0L;},
            epicPerTenThousand:2000,mythicPerTenThousand:0).NativeType;
    }
    long normalEpic=20000L*100000L-10000L*100000L;
    Check(EpicRoll(normalEpic-1)==3&&EpicRoll(normalEpic)==0,"wisdom rate override epic boundary 20%");
    Check(DungeonRewards.RollEndGuideEquipment(7,_=>6).Count==2&&DungeonRewards.RollEndGuideEquipment(7,_=>7).Count==1
        &&DungeonRewards.RollEndGuideEquipment(0,_=>0).Count==1&&DungeonRewards.RollEndGuideEquipment(10000,_=>9999).Count==2,
        "endguide guaranteed epic plus mythic chance");
    using(var doc=JsonDocument.Parse("""{"revision":0,"values":{"wisdom":{"epicWeight":2500,"mythicWeight":100},"watcher":{"epicWeight":3000,"mythicWeight":200},"endguide":{"mythicWeight":123,"stoneMin":5,"stoneMax":9}}}"""))
    {
        var updated=GmApplication.ApplyDropUpdate(wrAct,doc.RootElement);
        Check(updated.Revision==1&&updated.Value("wisdom","epicWeight")==2500&&updated.Value("wisdom","mythicWeight")==100
            &&updated.Value("watcher","epicWeight")==3000&&updated.Value("watcher","mythicWeight")==200
            &&updated.Value("endguide","mythicWeight")==123&&updated.Value("endguide","stoneMin")==5&&updated.Value("endguide","stoneMax")==9,
            "GM drop rate update applies");
    }
    var wrReload=new DropControl(wrDb.Open(),wrDb.Log);
    Check(wrReload.Read().Revision==1&&wrReload.Read().Value("wisdom","epicWeight")==2500
        &&wrReload.Read().Value("watcher","mythicWeight")==200&&wrReload.Read().Value("endguide","mythicWeight")==123,
        "drop rate settings persisted in fresh_drops");
    bool wrRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":1,"values":{"wisdom":{"epicWeight":1000,"mythicWeight":7}}}""");
        GmApplication.ApplyDropUpdate(wrReload,badDoc.RootElement);
    }catch(InvalidDataException){wrRejected=true;}
    Check(wrRejected&&wrReload.Read().Revision==1,"drop rates reject invalid epic/mythic combination");
    wrRejected=false;
    try{
        using var badDoc=JsonDocument.Parse("""{"revision":1,"values":{"endguide":{"mythicWeight":10001}}}""");
        GmApplication.ApplyDropUpdate(wrReload,badDoc.RootElement);
    }catch(InvalidDataException){wrRejected=true;}
    Check(wrRejected&&wrReload.Read().Revision==1,"drop rates reject out of range mythic");
    var wrStatus=JsonSerializer.Serialize(DropControl.Status(wrReload.Read()));
    Check(wrStatus.Contains("\"wisdom\"")&&wrStatus.Contains("\"watcher\"")&&wrStatus.Contains("\"epicWeight\"")&&wrStatus.Contains("\"mythicWeight\""),
        "drop status exposes rate config for GM page");
    Console.WriteLine("PASS wisdom/watcher/endguide GM drop rate configuration");
}

// 魔界大战入场次数：剧情版5430-5435和挑战版100000225-230不占正式入场次数。
{
    using var fwDb=new TestDatabase("fiendwar_counts");
    var fwHero=Hero(150,0,[],0);
    fwDb.Seed(fwHero);
    var fwStore=fwDb.Open();
    var fwNow=new DateTimeOffset(2026,12,22,23,0,0,TimeSpan.FromHours(8));
    Check(CharStore.IsFiendWarDungeon(5416)&&CharStore.IsFiendWarDungeon(5427)&&CharStore.IsFiendWarDungeon(5436)
        &&CharStore.IsFiendWarDungeon(5441)&&CharStore.IsFiendWarDungeon(100002670)
        &&!CharStore.IsFiendWarDungeon(5430)&&!CharStore.IsFiendWarDungeon(5433)&&!CharStore.IsFiendWarDungeon(100000225),
        "fiend war count only covers real entry modes");
    var fwAfter=fwStore.RecordDungeonClear(fwHero,5433,fwNow);
    var fwCounts=CharStore.GetDungeonCounts(fwAfter,fwNow);
    Check(fwAfter!=null&&fwCounts.FiendDaily==0&&fwCounts.FiendWeekly==0,"scenario fiend war map does not consume counts");
    var fwReal=fwStore.RecordDungeonClear(fwAfter!,5416,fwNow);
    var fwRealCounts=CharStore.GetDungeonCounts(fwReal,fwNow);
    Check(fwRealCounts.FiendDaily==1&&fwRealCounts.FiendWeekly==1,"real fiend war clear increments entry counts");
    Console.WriteLine("PASS fiend war scenario maps do not consume weekly entry count");
}
// 符文镶嵌1651：兼容客户端字段顺序和目标槽编码。
{
    using var trDb=new TestDatabase("rune_equip");
    var trHero=new CharRow(151,"runeacct",0,"rune151",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{121,3166,1}},
        talisman_inventory=new object[]{
            new{Slot=80,Item=10608583u,Sockets=new byte[]{0,0,0}},
            new{Slot=81,Item=10608454u,Sockets=new byte[]{0,0,0}},
            new{Slot=82,Item=10608452u,Sockets=new byte[]{0,0,0}},
            new{Slot=83,Item=10608461u,Sockets=new byte[]{0,0,0}}},
        worn_talisman=new object[]{
            new{Slot=34,Item=100400804u,Sockets=new byte[]{1,2,3}},
            new{Slot=35,Item=100400132u,Sockets=new byte[]{5,1,2}},
            new{Slot=36,Item=100401230u,Sockets=new byte[]{3,5,1}}}}));
    trDb.Seed(trHero);
    var trStore=trDb.Open();
    var trGame=new GameServer(trDb.Cfg,trStore,trDb.Log);
    const BindingFlags trFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var trOnline=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",trFlags)!.GetValue(trGame)!;
    var trs=new GameSession{Authed=true,Selected=trHero,Account=trHero.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    trOnline[trHero.Id]=trs;
    async Task RuneOp(ushort a,ushort b,ushort c=0,ushort d=0){
        var body=new byte[8];BitConverter.GetBytes(a).CopyTo(body,0);BitConverter.GetBytes(b).CopyTo(body,2);
        BitConverter.GetBytes(c).CopyTo(body,4);BitConverter.GetBytes(d).CopyTo(body,6);
        await (Task)typeof(GameServer).GetMethod("DispatchAsync",trFlags)!.Invoke(trGame,[trs.Stream,trs,"local",(ushort)1651,body])!;
    }
    void RuneAt(int expected){
        var items=CharStore.GetTalismanItems(trStore.FindCharacter(151)!);
        Check(items.Any(x=>x.Slot==expected&&CharStore.IsRune(x.Item)),"rune equipped at "+expected);
    }
    await RuneOp(80,321); RuneAt(321);
    {
        var rr=((MemoryStream)trs.Stream).ToArray();
        var seq=new List<(byte Cls,ushort Op,int Off,int Len)>();
        for(int at=0;at+16<=rr.Length;){ushort rop=BitConverter.ToUInt16(rr,at+1);int total=BitConverter.ToInt32(rr,at+3);int rlen=total-16;if(total<16||at+total>rr.Length)break;seq.Add((rr[at],rop,at+16,rlen));at+=total;}
        int i13=seq.FindIndex(x=>x.Cls==0&&x.Op==13&&x.Len>=3&&rr[x.Off]==46);
        int i14=seq.FindIndex(x=>x.Cls==0&&x.Op==14&&x.Len==3+3*153&&rr[x.Off]==3&&BitConverter.ToUInt16(rr,x.Off+1)==3);
        int iack=seq.FindIndex(x=>x.Cls==1&&x.Op==1651);
        Check(i13>=0&&i14>i13&&iack>i14,"rune equip refreshes N13(46) then N14(3 slots) before ACK1651");
        Check(iack>=0&&seq[iack].Len==7&&rr[seq[iack].Off]==1&&BitConverter.ToUInt16(rr,seq[iack].Off+1)==321&&BitConverter.ToUInt32(rr,seq[iack].Off+3)==0u,
            "rune ACK1651 is 7 bytes with socket and zero reserved field");
    }
    await RuneOp(323,81,1);
    Check(CharStore.GetTalismanItems(trStore.FindCharacter(151)!).Any(x=>x.Slot==81&&x.Item==10608454u),"reject mismatched native rune ID");
    await RuneOp(323,81,(ushort)(10608454u & 65535),(ushort)(10608454u >> 16)); RuneAt(323);
    await RuneOp(82,35,2); RuneAt(325);
    await RuneOp(83,4); RuneAt(324);
    Check(!CharStore.GetTalismanItems(trStore.FindCharacter(151)!).Any(x=>x.Slot is 80 or 81 or 82 or 83),"runes removed from bag slots after equip");
    // 1652 取下符文：N13(46) -> N14(3 slots) -> ACK1652 [1][U16 socket]；符文回到 80..319 空槽。
    ((MemoryStream)trs.Stream).SetLength(0);((MemoryStream)trs.Stream).Position=0;
    var uneq=new byte[2];BitConverter.GetBytes((ushort)321).CopyTo(uneq,0);
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",trFlags)!.Invoke(trGame,[trs.Stream,trs,"local",(ushort)1652,uneq])!;
    {
        var rr=((MemoryStream)trs.Stream).ToArray();
        var seq=new List<(byte Cls,ushort Op,int Off,int Len)>();
        for(int at=0;at+16<=rr.Length;){ushort rop=BitConverter.ToUInt16(rr,at+1);int total=BitConverter.ToInt32(rr,at+3);int rlen=total-16;if(total<16||at+total>rr.Length)break;seq.Add((rr[at],rop,at+16,rlen));at+=total;}
        int i13=seq.FindIndex(x=>x.Cls==0&&x.Op==13&&x.Len>=3&&rr[x.Off]==46);
        int i14=seq.FindIndex(x=>x.Cls==0&&x.Op==14&&x.Len==3+3*153&&rr[x.Off]==3&&BitConverter.ToUInt16(rr,x.Off+1)==3);
        int iack=seq.FindIndex(x=>x.Cls==1&&x.Op==1652);
        Check(i13>=0&&i14>i13&&iack>i14&&seq[iack].Len==3&&rr[seq[iack].Off]==1&&BitConverter.ToUInt16(rr,seq[iack].Off+1)==321,
            "rune unequip 1652 sends N13->N14->ACK(3B socket)");
        var bagAfter=CharStore.GetTalismanItems(trStore.FindCharacter(151)!);
        Check(bagAfter.Any(x=>x.Slot==80&&x.Item==10608583u)&&!bagAfter.Any(x=>x.Slot==321),
            "rune unequip 1652 returns rune from socket 321 to bag 80");
    }
    // 46 列表内整理：80 -> 84 空槽，仅回 N13(46)，不误发 N14 穿戴删除行。
    ((MemoryStream)trs.Stream).SetLength(0);((MemoryStream)trs.Stream).Position=0;
    var mv=new byte[28];
    mv[0]=46;BitConverter.GetBytes((ushort)80).CopyTo(mv,1);BitConverter.GetBytes(10608583u).CopyTo(mv,3);BitConverter.GetBytes(1u).CopyTo(mv,7);
    mv[11]=46;BitConverter.GetBytes((ushort)84).CopyTo(mv,12);BitConverter.GetBytes(0u).CopyTo(mv,14);BitConverter.GetBytes(0u).CopyTo(mv,18);BitConverter.GetBytes(uint.MaxValue).CopyTo(mv,22);
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",trFlags)!.Invoke(trGame,[trs.Stream,trs,"local",(ushort)19,mv])!;
    {
        var bagAfter=CharStore.GetTalismanItems(trStore.FindCharacter(151)!);
        Check(bagAfter.Any(x=>x.Slot==84&&x.Item==10608583u)&&!bagAfter.Any(x=>x.Slot==80),
            "talisman bag internal move 46:80 -> 46:84");
        var rr=((MemoryStream)trs.Stream).ToArray();
        var seq=new List<(byte Cls,ushort Op,int Off,int Len)>();
        for(int at=0;at+16<=rr.Length;){ushort rop=BitConverter.ToUInt16(rr,at+1);int total=BitConverter.ToInt32(rr,at+3);int rlen=total-16;if(total<16||at+total>rr.Length)break;seq.Add((rr[at],rop,at+16,rlen));at+=total;}
        Check(seq.Any(x=>x.Cls==0&&x.Op==13&&rr[x.Off]==46)&&!seq.Any(x=>x.Cls==0&&x.Op==14),
            "talisman bag internal move refreshes N13(46) without spurious N14");
    }
    Console.WriteLine("PASS rune equip 1651 compatible layouts");
}
// 个人金库内部移动：list 2 -> 2 支持反向拖动（空位在 sourceSlot）、交换与耐久属性跟随。
{
    using var pcDb=new TestDatabase("personal_cargo_slots");
    var pcHero=new CharRow(153,"pcacct",0,"pc153",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,personal_cargo_expansion_stage=2,
        inventory=new object[]{new object[]{121,3166,1}},
        personal_cargo_items=new object[]{new object[]{6,106020671,1},new object[]{36,400330435,1}},
        durability=new Dictionary<string,int>{{"131108",50}}}));
    pcDb.Seed(pcHero);
    var pcStore=pcDb.Open();
    var pcRow=pcStore.FindCharacter(153)!;
    var pcMove=pcStore.MovePersonalCargoSlot(pcRow,7,36,0,0);
    Check(pcMove.Row!=null&&pcMove.Slot==7
        &&CharStore.GetPersonalCargo(pcMove.Row!).Any(i=>i.Slot==7&&i.ItemId==400330435)
        &&!CharStore.GetPersonalCargo(pcMove.Row!).Any(i=>i.Slot==36),
        "personal cargo reverse drag moves item 36 -> 7");
    Check(CharStore.GetDurability(pcMove.Row!).TryGetValue(131079,out int pcDur)&&pcDur==50
        &&!CharStore.GetDurability(pcMove.Row!).ContainsKey(131108),
        "personal cargo internal move carries durability attribute");
    var pcSwap=pcStore.MovePersonalCargoSlot(pcMove.Row!,6,7,0,0);
    Check(pcSwap.Row!=null
        &&CharStore.GetPersonalCargo(pcSwap.Row!).Any(i=>i.Slot==7&&i.ItemId==106020671)
        &&CharStore.GetPersonalCargo(pcSwap.Row!).Any(i=>i.Slot==6&&i.ItemId==400330435),
        "personal cargo internal swap exchanges slots 6 and 7");
    Check(CharStore.GetDurability(pcSwap.Row!).TryGetValue(131078,out int pcDur2)&&pcDur2==50,
        "personal cargo swap swaps durability attribute keys");
    Console.WriteLine("PASS personal cargo internal move/swap");
}
// 频道切换使用已认证设备的一次性凭据，不能只靠共用出口 IP 认领账号。
{
    var hd=new ChannelHandoff();
    hd.Grant("acct_h","00155d532481","192.0.2.11:16472");
    Check(!hd.TryTake("00155d532482","192.0.2.11:16473",out _),"unrelated MAC does not consume channel handoff ticket");
    Check(!hd.TryTake("","192.0.2.11:16473",out _),"remote IP alone cannot consume a channel handoff");
    Check(!hd.TryTake("00155d532482","192.0.2.12:17916",out _),"wrong device cannot claim a switch");
    Check(hd.TryTake("00155d532481","192.0.2.12:17916",out var hAcc)&&hAcc=="acct_h","channel handoff accepts changed gateway and port");
    Check(!hd.TryTake("00155d532481","192.0.2.11:17917",out _),"channel handoff ticket is single use");
    Console.WriteLine("PASS channel switch device-bound single-use handoff");
}

// 普利昂追击药水：使用后下发 VariousBuff 1330=5，入场裂缝注视者(单人)逐次扣减，普利昂概率翻倍。
{
    using var ppDb=new TestDatabase("prion_potion");
    var ppHero=new CharRow(152,"prionacct",0,"prion152",100,0,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{new object[]{107,490710356,9},new object[]{108,10312874,200}}}));
    ppDb.Seed(ppHero);
    var ppStore=ppDb.Open();
    var ppGame=new GameServer(ppDb.Cfg,ppStore,ppDb.Log);
    const BindingFlags ppFlags=BindingFlags.Instance|BindingFlags.NonPublic;
    var ppOnline=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",ppFlags)!.GetValue(ppGame)!;
    var pps=new GameSession{Authed=true,Selected=ppHero,Account=ppHero.AccountId,Phase="Town",Town=12,Area=0,Stream=new MemoryStream()};
    ppOnline[ppHero.Id]=pps;
    async Task PpSend(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",ppFlags)!.Invoke(ppGame,[pps.Stream,pps,"local",op,body])!;
    var ppNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var ppUse=new byte[15];BitConverter.GetBytes((ushort)107).CopyTo(ppUse,0);
    BitConverter.GetBytes(0u).CopyTo(ppUse,3);BitConverter.GetBytes(490710356u).CopyTo(ppUse,7);BitConverter.GetBytes(0u).CopyTo(ppUse,11);
    await PpSend(44,ppUse);
    var ppRaw=((MemoryStream)pps.Stream).ToArray();
    bool ppAck=false,ppBuff=false;
    for(int at=0;at+16<=ppRaw.Length;){
        ushort op=BitConverter.ToUInt16(ppRaw,at+1);int total=BitConverter.ToInt32(ppRaw,at+3);int len=total-16;
        if(len<0||at+total>ppRaw.Length)break;
        if(ppRaw[at]==1&&op==44&&len>=1&&ppRaw[at+16]==1)ppAck=true;
        if(ppRaw[at]==0&&op==473&&len>=9&&BitConverter.ToInt32(ppRaw,at+17)==1330&&BitConverter.ToInt32(ppRaw,at+21)==5)ppBuff=true;
        at+=total;
    }
    Check(ppAck&&ppBuff,"prion potion op44 ACK and 1330 buff value 5");
    Check(CharStore.PrionPotionRemaining(ppStore.FindCharacter(152)!,ppNow)==5
        &&CharStore.GetInventory(ppStore.FindCharacter(152)!).Single(i=>i.ItemId==490710356).Count==8,
        "prion potion consumes one and stores 5 entries");
    // 尚有剩余次数时再次使用应被拒绝且不扣道具
    pps.Stream.SetLength(0);pps.Stream.Position=0;
    await PpSend(44,ppUse);
    var ppRaw2=((MemoryStream)pps.Stream).ToArray();
    bool ppRejected=false;
    for(int at=0;at+16<=ppRaw2.Length;){ushort op=BitConverter.ToUInt16(ppRaw2,at+1);int total=BitConverter.ToInt32(ppRaw2,at+3);int len=total-16;
        if(len<0||at+total>ppRaw2.Length)break;if(ppRaw2[at]==1&&op==44&&len>=1&&ppRaw2[at+16]==0)ppRejected=true;at+=total;}
    Check(ppRejected&&CharStore.GetInventory(ppStore.FindCharacter(152)!).Single(i=>i.ItemId==490710356).Count==8,
        "prion potion rejects reuse while entries remain");
    // 单人进入裂缝注视者每次消耗 1 次；第 6 次不再触发
    var ppCharge=typeof(CharStore).GetMethod("ChargeGuide",BindingFlags.Instance|BindingFlags.NonPublic,null,
        new[]{typeof(CharRow),typeof(uint),typeof(bool),typeof(bool),typeof(long),typeof(int).MakeByRefType(),typeof(bool).MakeByRefType(),typeof(bool).MakeByRefType()},null)!;
    var ppRow=ppStore.FindCharacter(152)!;
    for(int run=0;run<5;run++){
        var ppArgs=new object?[]{ppRow,100002511u,false,true,ppNow,0,false,false};
        var ppPaid=ppCharge.Invoke(ppStore,ppArgs) as CharRow;
        Check(ppPaid!=null&&(bool)ppArgs[7]!=false&&CharStore.PrionPotionRemaining(ppPaid,ppNow)==4-run,
            "prion potion entry decrements on watcher run "+(run+1));
        ppRow=ppPaid!;
    }
    var ppArgs6=new object?[]{ppRow,100002511u,false,true,ppNow,0,false,false};
    var ppPaid6=ppCharge.Invoke(ppStore,ppArgs6) as CharRow;
    Check(ppPaid6!=null&&(bool)ppArgs6[7]==false&&CharStore.PrionPotionRemaining(ppPaid6,ppNow)==0,
        "prion potion no longer boosts after 5 runs");
    var visitor=typeof(SeasonRun).GetMethod("Visitor",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
    Check((uint)visitor.Invoke(null,new object[]{100002511u,0,149999,false,false})==109013261u
        &&(uint)visitor.Invoke(null,new object[]{100002511u,0,150000,false,false})==109013271u
        &&(uint)visitor.Invoke(null,new object[]{100002511u,0,299999,true,false})==109013261u
        &&(uint)visitor.Invoke(null,new object[]{100002511u,0,300000,true,false})==109013271u
        &&(uint)visitor.Invoke(null,new object[]{100002511u,0,999999,false,true})==109013261u,
        "prion potion doubles prion appearance chance and perfect potion guarantees prion");
    Console.WriteLine("PASS prion potion buff icon and 5-entry watcher boost");
}
// 完美普利昂药水(1次)与成长加速5000期限时间引导石：药水1次100%普利昂；期限时间引导石可用于注视者入场并按优先顺序消耗。
{
    using var pfDb=new TestDatabase("prion_perfect_timed");
    var pfHero=new CharRow(154,"prionp",0,"prion154",100,8,JsonSerializer.Serialize(new{
        level=100,job=0,gold=0,inventory=new object[]{
            new object[]{109,490025854,2},new object[]{110,490024545,30},new object[]{111,10312874,5}}}));
    pfDb.Seed(pfHero);
    var pfStore=pfDb.Open();
    var pfNow=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    var pfRow=pfStore.ActivatePrionPotion(pfStore.FindCharacter(154)!,109,pfNow,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),out var pfWhy);
    Check(pfRow!=null&&CharStore.PrionPotionRemaining(pfRow,pfNow)==1&&CharStore.PrionPotionPerfect(pfRow,pfNow),"perfect prion potion activates one perfect entry "+pfWhy);
    Check(CharStore.IsPerfectPrionPotion(490025854)&&CharStore.IsPerfectPrionPotion(490025472)&&CharStore.IsPerfectPrionPotion(490025772)&&CharStore.IsPerfectPrionPotion(490026086),"perfect prion potion ids");
    var pfCharge=typeof(CharStore).GetMethod("ChargeGuide",BindingFlags.Instance|BindingFlags.NonPublic,null,
        new[]{typeof(CharRow),typeof(uint),typeof(bool),typeof(bool),typeof(long),typeof(int).MakeByRefType(),typeof(bool).MakeByRefType(),typeof(bool).MakeByRefType()},null)!;
    var pfArgs=new object?[]{pfRow!,100002511u,false,true,pfNow,0,false,false};
    var pfPaid=pfCharge.Invoke(pfStore,pfArgs) as CharRow;
    Check(pfPaid!=null&&(bool)pfArgs[7]==true&&CharStore.PrionPotionRemaining(pfPaid,pfNow)==0
        &&CharStore.PrionPotionPerfect(pfPaid,pfNow),"perfect prion entry consumed");
    Check(CharStore.WisdomStoneCount(pfPaid!)==8
        &&CharStore.GetInventory(pfPaid!).Any(i=>i.ItemId==490024545&&i.Count==3)
        &&CharStore.GetInventory(pfPaid!).Any(i=>i.ItemId==10312874&&i.Count==5),
        "watcher entry consumes 27 from timed growth stones first and keeps permanent stones");
    Check((bool)pfArgs[7] && !(bool)pfArgs[6],"perfect prion boost is independent of the wisdom drop boost");
    Console.WriteLine("PASS perfect prion potion 100% and growth timed wisdom stones accepted");
}

// 角色栏位（选角排序/展示位）op295：保存顺序与展示位并在 N2 Roster 恢复。
{
    using var rlDb=new TestDatabase("roster_layout");
    var rlRows=new List<CharRow>();
    for(int i=0;i<4;i++)
        rlRows.Add(new CharRow(201+i,"rosteracct",i,"排序角色"+i,100,0,JsonSerializer.Serialize(new{level=100,job=0,gold=0})));
    rlDb.Seed(rlRows.ToArray());
    var rlStore=rlDb.Open();
    var rlGame=new GameServer(rlDb.Cfg,rlStore,rlDb.Log);
    var rls=new GameSession{Authed=true,Account="rosteracct",Selected=null,Phase="CharacterList",Roster=CharStore.OrderRoster(rlStore.ListCharacters("rosteracct")),Stream=new MemoryStream()};
    Check(rls.Roster.Select(r=>r.Id).SequenceEqual(new[]{201,202,203,204}),"roster layout legacy starts in slot order");
    async Task RosterOp(string hex){
        ((MemoryStream)rls.Stream).SetLength(0);((MemoryStream)rls.Stream).Position=0;
        await (Task)typeof(GameServer).GetMethod("DispatchAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(rlGame,[rls.Stream,rls,"local",(ushort)295,Convert.FromHexString(hex)])!;
    }
    byte[] LastRosterReply(){
        var rr=((MemoryStream)rls.Stream).ToArray();
        ushort rop=BitConverter.ToUInt16(rr,1);int total=BitConverter.ToInt32(rr,3);int len=total-16;
        Check(rop==295&&rr[0]==1,"roster layout dispatch replies op295");
        return rr.Skip(16).Take(len).ToArray();
    }
    await RosterOp("000100030000000001000000");
    Check(LastRosterReply().SequenceEqual(new byte[]{1}),"roster drag order accepted with ACK [1]");
    var rlOrdered=CharStore.OrderRoster(rlStore.ListCharacters("rosteracct"));
    Check(rlOrdered.Select(r=>r.Id).SequenceEqual(new[]{201,204,202,203}),"roster drag saves display order 201,204,202,203");
    Check(rls.Roster.Select(r=>r.Id).SequenceEqual(new[]{201,202,203,204}),"roster drag keeps live N2 row index mapping");
    await RosterOp("000000010000000102000000");
    Check(LastRosterReply().SequenceEqual(new byte[]{1}),"roster move to showcase accepted");
    var rlShowcase=CharStore.OrderRoster(rlStore.ListCharacters("rosteracct"));
    Check(CharStore.GetRosterShowcase(rlShowcase.Single(r=>r.Id==202))==2
        &&rlShowcase.Last().Id==202
        &&rlShowcase.Take(3).Select(r=>r.Id).SequenceEqual(new[]{201,204,203}),
        "roster showcase slot saved and sorted after ordinary rows");
    var rosterBytes=Packets.Roster(rlShowcase);
    int at=15; var packetOrder=new List<int>(); var packetShowcase=new List<byte>();
    for(int i=0;i<4;i++){
        int rowIndex=BitConverter.ToUInt16(rosterBytes,at);at+=2;
        int nameLen=BitConverter.ToInt32(rosterBytes,at);at+=4+nameLen;
        at+=7;
        int worn=rosterBytes[at++];at+=worn*25;
        packetOrder.Add(rowIndex);packetShowcase.Add(rosterBytes[at+65]);at+=68;
    }
    Check(packetOrder.SequenceEqual(new[]{0,1,2,3})&&packetShowcase.SequenceEqual(new byte[]{0,0,0,2}),
        "roster N2 sends saved order and showcase byte at tail[65]");
    await RosterOp("0100030000000102000000");
    Check(LastRosterReply().SequenceEqual(new byte[]{1}),"roster swap showcase accepted");
    var rlSwapped=CharStore.OrderRoster(rlStore.ListCharacters("rosteracct"));
    Check(CharStore.GetRosterShowcase(rlSwapped.Single(r=>r.Id==204))==2&&CharStore.GetRosterShowcase(rlSwapped.Single(r=>r.Id==202))==0,
        "roster mode1 swaps showcase with ordinary");
    await RosterOp("0100000000000000000000");
    Check(LastRosterReply().SequenceEqual(new byte[]{0,0,0}),"roster invalid swap rejected");
    Console.WriteLine("PASS roster layout save and roster N2 showcase");
}
