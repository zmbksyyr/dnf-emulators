using FreshRoot;
using TestSupport;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static System.BitConverter;

try {
if(args.Contains("--data")){
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    PvfResources.Initialize(new AppConfig(),null,Directory.GetCurrentDirectory());
    foreach(var n in new uint[]{401500254,401600047,401600058}){
        if(PvfResources.TryReadByListId("list/equipment.lst",n,out var path,out var value))
            File.WriteAllText(n+".pvf.txt",path+"\n"+value);
        Console.WriteLine($"weapon {n} slot={CharStore.AvatarWornSlot(n)} clone={EquipmentCatalog.IsCloneAvatar(n)}");
    }
}
using var storage = new StorageFixture(args.Contains("--postgres"),"feedback");
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
void Check(bool ok,string note) { if(!ok) throw new Exception(note); }
CharRow Hero(int id,object state,string? owner=null)
{
    var obj=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(state))!.AsObject();
    obj["level"]=100; obj["job"]=0;
    return new(id,owner??"user"+id,id-1,"hero"+id,100,0,obj.ToJsonString());
}
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
CharRow Enchanter(int id)
{
    if(!args.Contains("--ports"))return Hero(id,new{});
    var recipe=Professions.Catalog.Value.Recipes[10015129];
    var inventory=new List<int[]>{new[]{233,10089620,2},new[]{9,10000,1},new[]{68,10089619,3}};
    int slot=121;
    foreach(var material in recipe.Cost.Concat(recipe.Extra).Chunk(2))inventory.Add([slot++,material[0],material[1]]);
    return Hero(id,new{inventory,expert_recipes=new[]{10015129},expert_job_type=1,expert_job_level=11,
        expert_job_exp=1195,expert_job_durability=400});
}
var db=storage.Seed([
    Hero(36,new{inventory=new int[][]{[69,490018656,1]}}),
    Hero(37,new{inventory=Enumerable.Range(3,118).Select(i=>new[]{i,490710312,1}).ToArray()}),
    Enchanter(33),Enchanter(34),
    Hero(35,new{inventory=new int[][]{[65,2681590,1],[66,2681593,2]}}),
    Hero(29,new{inventory=new int[][]{[233,10089633,4],[234,10089711,1],[235,10012512,1]}}),
    Hero(30,new{inventory=new int[][]{[65,2600021,2],[66,10088631,1],[67,10163825,1],[68,490021205,4],[69,490021206,1],[70,490021207,1]}}),
    Hero(31,new{inventory=new int[][]{[65,490025830,2],[66,2682613,4]},fatigue=20,fatigue_day=CharStore.FatigueDay(DateTimeOffset.UtcNow)}),
    Hero(32,new{inventory=new int[][]{[233,10089633,2]},inventory_locks=new Dictionary<string,bool>{{"233",true}}}),
    Hero(1,new{equipment=new int[][]{[16,18400]},inventory=Array.Empty<int[]>()}),
    Hero(2,new{inventory=new int[][]{[93,490023683,2]},fatigue=70,fatigue_day=CharStore.FatigueDay(DateTimeOffset.UtcNow)}),
    Hero(3,new{inventory=new int[][]{[160,10312874,50],[161,490023038,2],[162,490025194,1]}}),
    Hero(4,new{inventory=new int[][]{[160,10312874,50],[161,490709243,2]}}),
    Hero(5,new{inventory=new int[][]{[160,10314853,2]}}),
    Hero(6,new{inventory=new int[][]{[84,490708546,1],[97,490023726,2],[87,490704493,5]}}),
    Hero(7,new{inventory=new int[][]{[65,490708180,1]}}),
    Hero(8,new{}),
    Hero(9,new{pet_inventory=new[]{new PetItem(1000,2660671,101,Satiety:65)}}),
    Hero(10,new{inventory=new int[][]{[90,24,2]},pet_inventory=new[]{new PetItem(1000,2660671,111,Satiety:99)}}),
    Hero(11,new{inventory=Enumerable.Range(3,118).Select(i=>new[]{i,490710312,1}).ToArray()}),
    Hero(12,new{}),
    Hero(14,new{medal_inventory=new[]{new CharStore.MedalItem(1,100380059,1,"0200000000000000")}}),
    Hero(15,new{}), Hero(16,new{}), Hero(17,new{}), Hero(18,new{}),
    Hero(19,new{inventory=new int[][]{[65,490022823,1],[121,490022806,10],[122,490022806,30]}}),
    Hero(20,new{inventory=new int[][]{[93,490023683,1]},fatigue=150,fatigue_day=CharStore.FatigueDay(DateTimeOffset.UtcNow)}),
    Hero(21,new{inventory=Enumerable.Range(3,117).Select(i=>new[]{i,490710312,1}).ToArray()}),
    Hero(23,new{inventory=new int[][]{[84,490710287,2],[85,490709682,1]}}),
    Hero(24,new{inventory=new int[][]{[84,68,1]}}),
    Hero(22,new{pet_inventory=new[]{new PetItem(272,400000011,1)}}),
    Hero(27,new{equipment=new int[][]{[10,401600047]},worn_avatars=new object[][]{[10,401600047,3,1700000000,0,""]},
        avatar_inventory=new object[][]{[2,401500254,3,1700000001,1,0,"010000000000"]}}),
    Hero(28,new{equipment=new int[][]{[10,401600058]},worn_avatars=new object[][]{[10,401600058,3,1700000002,0,"010000000000"]}}),
    Hero(25,new{}),
    Hero(26,new{inventory=new int[][]{[90,24,2]},pet_inventory=new[]{new PetItem(1000,2660671,112,Satiety:30)}}),
    Hero(13,new{inventory=new int[][]{[90,24,2]}}),
]);
var channels=ChannelTable.Load(Path.GetFullPath("channel_info.etc"),storage.Log);
GameServer server=new(storage.Cfg,db,storage.Log,table:channels);
GameSession Player(int id)
{
    var c=db.FindCharacter(id)!;
    var p=new GameSession{Account=c.AccountId,Authed=true,Selected=c,Phase="Town",Town=38,Area=1,GamePort=channels.Endpoints.First(e=>e.Def.Type==22).Port,Stream=new MemoryStream()};
    p.Roster.Add(c);
    return ((ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!)[id]=p;
}
async Task<byte[]> Command(GameSession p,ushort op,byte[] body)
{
    var stream=(MemoryStream)p.Stream;
    stream.SetLength(0);
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(server,[stream,p,"local",op,body])!;
    var data=stream.ToArray();
    for(int at=0;at<data.Length;)
    {
        int size=ToInt32(data,at+3);
        Check(size>=16 && at+size<=data.Length,"bad frame");
        if(data[at]==1 && ToUInt16(data,at+1)==op)return data[(at+16)..(at+size)];
        at+=size;
    }
    throw new Exception("no ack for "+op);
}
byte[] Move(byte src,ushort from,uint id,byte dst,ushort to,uint target=0)=>
    [src,..GetBytes(from),..GetBytes(id),..GetBytes(1u),dst,..GetBytes(to),..GetBytes(target),..new byte[10]];
byte[] Use(ushort slot,uint action)=>[..GetBytes(slot),..new byte[5],..GetBytes(action),..new byte[8]];
long Count(int id,long item)=>CharStore.GetInventory(db.FindCharacter(id)!).Where(t=>t.ItemId==item).Sum(t=>t.Count);
{
    var pc=Player(36);
    Check((await Command(pc,1542,[]))[0]==1 && Count(36,490007905)==1,"PC room login gift");
    Check((await Command(pc,1629,[])) is [1,0,0,0,0] && Count(36,490018656)==2,"rental box stack");
    // V34 samples the cached rental flag when it handles the success reply.
    var frames=Frames(pc);
    int ackAt=frames.FindIndex(f=>f.Cls==1 && f.Op==1629);
    Check(frames.Take(ackAt).LastOrDefault(f=>f.Cls==0 && f.Op==1627).Data is [1],
        "N1627 claimed flag must arrive before C1629 refresh");
    Check((await Command(Player(36),1629,[]))[0]==0 && Count(36,490018656)==2,"rental box relog replay");

    var packed=Player(37);
    Check((await Command(packed,1629,[]))[0]==0 && Count(37,490018656)==0 &&
        !Frames(packed).Any(f=>f.Op==1627 && f.Data is [1]),"full inventory must not mark claimed");
    var freed=db.RemoveInventoryItem(packed.Account,37,490710312,1);
    Check(freed.Ok && (await Command(Player(37),1629,[]))[0]==1 && Count(37,490018656)==1,"rental box retry");
    Console.WriteLine("PASS PC room rental N1627 before C1629, stacking, relog, full bag and retry");
}
if(args.Contains("--ports")){
    var cards=Player(29);
    byte[] Upgrade(ushort target,params ushort[] mats)=>[0,..GetBytes(target),(byte)mats.Length,..mats.SelectMany(x=>new byte[]{0,(byte)x,(byte)(x>>8)})];
    Check((await Command(cards,595,Upgrade(233,234)))[0]==0 && Count(29,10089711)==1,"card rarity");
    Check((await Command(cards,595,Upgrade(235,234)))[0]==0,"card max");
    Check((await Command(cards,595,Upgrade(233,233,233,233,233)))[0]==0 && Count(29,10089633)==4,"reserve target");
    Check((await Command(Player(32),604,Upgrade(233,233)))[0]==0 && Count(32,10089633)==2,"locked");
    var sequenceField=typeof(GameSession).GetField("EpicSequence",flags)!;
    sequenceField.SetValue(cards,(ushort)333);
    var ack=await Command(cards,595,Upgrade(233,233));
    Check(ack.Length==8 && ack[0]==1 && ack[1]==1 && ack[6]==1 && ack[7]==0,"card rank one");
    Check((await Command(cards,595,Upgrade(233,233)))[0]==0,"card replay");
    Check((await Command(cards,19,Move(0,236,10089633,0,233,10089633)))[0]==0,"prevent card merge");
    var savedCard=db.FindCharacter(29)!;
    var rank=CharStore.GetCraftState(savedCard).Single(c=>c.Value.EnchantStage==1);
    Check(rank.Key==236 && Count(29,10089633)==3,"remaining stack");
    var wire=Packets.UpdateItem14(236,10089633,1,null,null,CharStore.GetItemEnchant(savedCard));
    Check(wire[21]==1 && ToUInt32(wire,17)==0,"card stage wire");
    ack=await Command(Player(29),604,Upgrade(236,233));
    Check(ack[0]==1 && ack[6]==2 && ack[7]==1 && Count(29,10089633)==2,"rank persists on second upgrade");
    Console.WriteLine("PASS card stage slot split, shared stack, lock, rarity, cap and wire");
    foreach(int id in new[]{33,34})
    {
        Check((await Command(Player(id),595,Upgrade(233,233)))[0]==1,"stage source");
        var row=db.FindCharacter(id)!;
        if(id==34)
        {
            row=db.MakeBead(row,10015129,233)!;
            int bead=CharStore.GetInventory(row).Single(i=>i.ItemId==10089619 && i.Count==1).Slot;
            Check(bead!=68 && CharStore.GetCraftState(row)[bead].EnchantStage==1,"separate ranked bead");
            row=db.EnchantWithBead(row,bead,0,9,0,out _)!;
            Check(!CharStore.GetCraftState(row).ContainsKey(bead) && Count(id,10089619)==3,"bead consumed");
        }
        else row=db.EnchantEquipment(row,233,0,9,0,10015129)!;
        var craft=CharStore.GetCraftState(row);
        Check(craft[9].EnchantStage==1 && craft[9].EnchantCard==10089620 && !craft.ContainsKey(233),"rank on gear");
    }
    Check(EquipmentMetadata.WearLevel(100301120)==96 && EquipmentMetadata.Level(100301120)==100,"wear-only correction");
    db.SetCera("user35",35,100000);
    var shopper=Player(35);
    byte[] Hat(byte flag)=>[0,0,1,0,flag,0,3,..GetBytes(120002u),..new byte[8]];
    sequenceField.SetValue(shopper,(ushort)350);
    Check((await Command(shopper,64,Hat(1)))[0]==1 && (await Command(shopper,64,Hat(1)))[0]==0 &&
        Count(35,2681593)==1 && Count(35,2681590)==1 && db.GetCera(shopper.Selected)==100000,"voucher and replay");
    sequenceField.SetValue(shopper,(ushort)351);
    Check((await Command(shopper,64,Hat(0)))[0]==1 && db.GetCera(shopper.Selected)==95500 && Count(35,2681593)==1,"ordinary sale");
    Console.WriteLine("PASS direct enchant, crafted bead, wear correction, voucher and ordinary sale");
    var pots=Player(30);
    Check((await Command(pots,44,Stack(65,2600021)))[0]==0,"town potion");
    pots.Phase="Dungeon";pots.DungeonId=7125;pots.DungeonEnteredAt=DateTimeOffset.UtcNow;
    Check((await Command(pots,44,Stack(67,10163825)))[0]==0,"DPL only");
    Check((await Command(pots,44,Stack(65,2600021)))[0]==1 && Count(30,2600021)==1,"group 13 use");
    Check((await Command(pots,44,Stack(66,10088631)))[0]==0 && Count(30,10088631)==1,"shared cooldown");
    Console.WriteLine("PASS group 13 shared cooldown, restricted map and quantity");
    var sig=Player(30);
    Check((await Command(sig,507,Use(65,292)))[0]==0,"wrong mark");
    Check((await Command(sig,507,Use(68,193)))[0]==0,"wrong action");
    sequenceField.SetValue(sig,(ushort)334);
    Check((await Command(sig,507,Use(68,292)))[0]==1 && (await Command(sig,507,Use(68,292)))[0]==0 && Count(30,490021205)==3,"mark replay");
    for(int i=2;i<=4;i++)Check((await Command(Player(30),507,Use(68,292)))[0]==(i==4?0:1),"mark "+i);
    sig=Player(30);
    Check((await Command(sig,44,Stack(69,490021207)))[0]==0,"incorrect item");
    Check((await Command(sig,44,Stack(69,490021206)))[0]==1,"despair mark");
    Check((await Command(sig,507,Use(70,292)))[0]==1,"fear mark");
    Check(Frames(sig).Last(f=>f.Op==2070).Data.SequenceEqual(new byte[]{3,1,1}) && Count(30,490021205)==1,"stage packet");
    Console.WriteLine("PASS Ozma stages 3/1/1, wrong action/item, cap, relog, N2070");
    var raidTest=new OzmaRun(30,DateTimeOffset.UtcNow);
    foreach(int id in new[]{30,29})typeof(OzmaRun).GetMethod("ApplyDestructionStage",flags)!.Invoke(raidTest,[db.FindCharacter(id)!]);
    var snapshot=(byte[])typeof(OzmaRun).GetMethod("MeterSnapshot",flags)!.Invoke(raidTest,null)!;
    Check(ToUInt32(snapshot,0)==1 && ToUInt32(snapshot,4)==30 && ToUInt32(snapshot,8)==170 && ToUInt32(snapshot,12)==170,"per player sanity");
    Console.WriteLine("PASS replay and per-character sanity bonus");
    var daily=Player(31);
    Check((await Command(daily,507,Use(65,58)))[0]==1,"daily fatigue");
    var pkt=Frames(daily).Single(f=>f.Op==528).Data;
    Check(pkt.Length==8 && pkt[0]==1 && ToUInt32(pkt,1)==490025830 && pkt[5]==1,"daily projection");
    Check((await Command(Player(31),507,Use(65,58)))[0]==0 && Count(31,490025830)==1,"relog limit");
    daily=Player(31);
    sequenceField.SetValue(daily,(ushort)335);
    Check((await Command(daily,507,Use(66,58)))[0]==1 && (await Command(daily,507,Use(66,58)))[0]==0 && Count(31,2682613)==3,"daily replay");
    sequenceField.SetValue(daily,null);
    daily=Player(31);
    Check((await Command(daily,507,Use(66,58)))[0]==0 && Count(31,2682613)==3,"cooldown after relog");
    for(int i=2;i<=4;i++)
    {
        await Task.Delay(1050);
        Check((await Command(daily,507,Use(66,58)))[0]==(i==4?0:1),"daily three "+i);
    }
    Check(Count(31,2682613)==1 && CharStore.GetFatigue(daily.Selected)==53,"daily actual count");
    var rollover=db.GetSeason(daily.Account);
    var boundary=new DateTimeOffset(2026,12,27,6,0,0,TimeSpan.FromHours(8));
    string key="d/pass21/potion/31/490025830";
    rollover.Reset(boundary.AddMinutes(-1));
    rollover.Counts[key]=1;
    rollover.Reset(boundary.AddSeconds(-1));
    Check(!rollover.Take(key),"before rollover");
    rollover.Reset(boundary);
    Check(rollover.Take(key),"after rollover");
    Console.WriteLine("PASS potion daily one/three, relog, remaining, N528, 06:00");
    return;
}
var a=Player(1);
a.Phase="Dungeon";a.DungeonId=100002511;
Check((await Command(a,19,Move(0,10,0,3,17,18400)))[0]==1,"last unequip ack");
Check(CharStore.GetEquipment(db.FindCharacter(1)!).Count==0 && Count(1,18400)==1,"empty gear stays empty");
Check((await Command(a,19,Move(0,11,0,3,17,18400)))[0]==0,"no repeated unequip");
Check(!db.EnsureStarterEquipment(a.Account,1).Granted && CharStore.GetEquipment(storage.Open().FindCharacter(1)!).Count==0,"empty gear after relog");
Check(db.EnsureStarterEquipment("user8",8).Granted && CharStore.GetEquipment(db.FindCharacter(8)!).Count>0,"new player still receives gear");
var b=Player(2);
Check((await Command(b,507,Use(93,58)))[0]==1 && CharStore.GetFatigue(db.FindCharacter(2)!)==100 && Count(2,490023683)==1,"event fatigue +30");
Check((await Command(b,507,Use(93,58)))[0]==0 && Count(2,490023683)==1,"daily limit");
var charge=typeof(CharStore).GetMethods(flags).Single(m=>m.Name=="ChargeGuide"&&m.GetParameters().Length==5);
bool Pay(int id,uint dungeon)=>charge.Invoke(db,[db.FindCharacter(id),dungeon,false,true,0])!=null;
Check(Pay(3,100002511) && Count(3,490023038)==2 && Count(3,490025194)==1 && Count(3,10312874)==50,"unlimited first");
Check(!Pay(3,100002512)&&Count(3,10312874)==50,"gauge required");
Check(Pay(4,100002511) && Count(4,490709243)==1 && Count(4,10312874)==50,"one ticket first");
Check(GameServer.CanRetryWisdom(Player(5)) && Pay(5,100000151) && Count(5,10314853)==1,"wisdom ticket");
var activities=server.Activities;
activities.Update(activities.Read().Revision,true,[new(62008,"采矿",true),new(2484,"优享",true),new(62007,"探索",true),new(802,"通行证",true),new(426,"音乐",true)]);
byte[] Stack(ushort slot,uint item,byte list=0)=>[..GetBytes(slot),list,..new byte[4],..GetBytes(item),..new byte[4]];
byte[] Buy(uint commodity)=>[0,0,1,0,0,0,0,..GetBytes(commodity),..new byte[8]];
var c=Player(6);
byte[] Presets(CharRow row)=>(byte[])typeof(GameServer).Assembly.GetType("FreshRoot.AvatarPresets")!
    .GetMethod("Packet",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[row,-1])!;
Check(Presets(c.Selected).SequenceEqual(S100LogBytes.Select1585),"new preset default");
Check((await Command(c,44,Stack(87,490704493)))[0]==0 && Count(6,490704493)==5,"no quick ticket loss");
Check((await Command(c,507,Use(97,220)))[0]==0 && Count(6,490023726)==2,"preset wrong item");
for(int i=3;i<=6;i++)
    Check((await Command(c,507,Use(87,220))).SequenceEqual(new byte[]{1,87,0,0,220,0,0,0}) &&
        Presets(c.Selected)[1]==i && Count(6,490704493)==7-i,"expand preset "+i);
Check((await Command(c,507,Use(87,220)))[0]==0 && Count(6,490704493)==1,"preset max");
Check((await Command(c,1585,[5,1,0,0,0,65]))[0]==1 && (await Command(c,1587,[5,0]))[0]==1 &&
    Presets(storage.Open().FindCharacter(6)!)[0]==5 && Presets(c.Selected)[7]==65,"preset name and reorder");
Check((await Command(c,1586,[6]))[0]==0,"reject invalid index");
var outfit=Player(28);
Check((await Command(outfit,1586,[1]))[0]==1 && CharStore.GetWornAvatars(outfit.Selected).Count==0 &&
    CharStore.GetAvatarBagSockets(outfit.Selected).Values.Single()[0]==1,"empty preset deposits outfit");
Check((await Command(outfit,1586,[0]))[0]==1 && CharStore.GetAvatarInventory(outfit.Selected).Count==0 &&
    CharStore.GetWornAvatarSockets(outfit.Selected)[10][0]==1,"restore weapon and sockets");
await Command(outfit,1586,[1]);
var missing=db.ApplyItemMove(outfit.Account,28,null,null,[],null)!;
outfit.Selected=missing;
Check((await Command(outfit,1586,[0]))[0]==0 && db.FindCharacter(28)!.StateJson==missing.StateJson,"missing refs must not respawn");
if(args.Contains("--data")){
    var weapon=Player(27);
    Check((await Command(weapon,19,Move(1,2,401500254,3,10)))[0]==1,"wear socketed clone weapon");
    var reread=storage.Open().FindCharacter(27)!;
    Check(AvatarLooks.Resolve(reread).Single()==(10,401600047u) && ToUInt16(AvatarLooks.CloneSources(reread),32)==14 &&
        CharStore.GetWornAvatarSockets(reread)[10][0]==1 && CharStore.GetWornAvatars(reread).Single().ItemId==401500254,"linked weapon");
    Check((await Command(weapon,19,Move(1,2,401600047,3,10)))[0]==1 && !AvatarLooks.Resolve(weapon.Selected).Any() &&
          ToUInt16(AvatarLooks.CloneSources(weapon.Selected),32)==ushort.MaxValue,"unbind weapon");
    Console.WriteLine("PASS real PVF slot 10 weapon appearance, sockets, login and unbind");
}
Console.WriteLine("PASS C507 action 220 cap, name, swap, select, socket, missing item");
Check((await Command(c,507,Use(84,72)))[0]==1 && db.GetSeason(c.Account).Mileage==501 && Count(6,490708546)==0,"mileage 501");
Check((await Command(c,507,Use(97,72)))[0]==0 && Count(6,490023726)==2,"wrong coal action");
Check((await Command(c,507,Use(97,140)))[0]==1 && db.GetSeason(c.Account).Mines.Coal==3250 && Count(6,490023726)==1,"coal");
Check((await Command(c,44,Stack(97,490023726)))[0]==1 && db.GetSeason(c.Account).Mines.Coal==4500 && Count(6,490023726)==0,"coal quick");
var d=Player(7);
Check((await Command(d,44,Stack(65,490708180)))[0]==1 && Count(7,490708180)==0,"old privilege");
var e=Player(9);
db.SetCera(e.Account,9,100000);
await Command(e,64,Buy(9002484));
Check(db.GetCera(e.Selected)==95100 && Count(9,490708180)==0,"privilege buy");
var active=typeof(CharStore).GetMethod("OpenPrivilege",flags)!.Invoke(storage.Open(),[db.FindCharacter(9)])!;
Check(active!=null && (long)active.GetType().GetProperty("Until")!.GetValue(active)!-(long)active.GetType().GetProperty("Start")!.GetValue(active)! == 2592000,"30 days");
await Command(e,64,Buy(9002484));
Check(db.GetCera(e.Selected)==95100,"no repeat debit");
await Command(e,64,Buy(106199));
Check(db.GetCera(e.Selected)==92300 && Count(9,490711012)==10 && Count(9,490708135)==10,"10 relics");
await Command(e,64,Buy(106201));
Check(db.GetCera(e.Selected)==69300 && Count(9,490711012)==110 && Count(9,490708135)==110,"100 relics");
await Command(e,64,Buy(105004));
var feed=PetInventory.Read(e.Selected).Single(x=>x.Item==24);
Check(feed.Serial==1000 && Count(9,24)==0 && PetInventory.IsFoodSlot(feed.Slot),"pet bag");
Check((await Command(e,44,Stack((ushort)feed.Slot,24,7)))[0]==1 && PetInventory.Read(e.Selected).Single(x=>x.Slot==1000).Satiety==95 &&
      PetInventory.Read(e.Selected).Single(x=>x.Item==24).Serial==999,"pet fed");
var old=Player(10);
Check((await Command(old,44,Stack(90,24)))[0]==1 && Count(10,24)==1 && PetInventory.Read(old.Selected).Single().Satiety==100,"old feed");
Check((await Command(old,44,Stack(90,24)))[0]==0 && Count(10,24)==1,"full pet");
Check((await Command(Player(13),44,Stack(90,24)))[0]==0 && Count(13,24)==2,"no pet");
var full=Player(11);
db.SetCera(full.Account,11,5000);
await Command(full,64,Buy(106199));
Check(db.GetCera(full.Selected)==5000 && Count(11,490711012)==0 && Count(11,490708135)==0,"full bag");
List<(byte Cls,ushort Op,byte[] Data)> Frames(GameSession who)
{
    var data=((MemoryStream)who.Stream).ToArray();
    List<(byte,ushort,byte[])> result=[];
    for(int at=0; at<data.Length; )
    {
        int length=ToInt32(data,at+3);
        Check(length>=16 && at+length<=data.Length,"frame size");
        result.Add((data[at],ToUInt16(data,at+1),data[(at+16)..(at+length)]));
        at+=length;
    }
    return result;
}
Check((await Command(Player(20),507,Use(93,58)))[0]==0 && Count(20,490023683)==1,"fatigue cap");
var one=Player(21);db.SetCera(one.Account,21,5000);
await Command(one,64,Buy(106199));
Check(db.GetCera(one.Selected)==5000 && Count(21,490711012)==0 && Count(21,490708135)==0,"no partial gift");
var medal=Player(14);
await Command(medal,19,Move(38,1,100380059,3,32));
Check(CharStore.GetEquipment(medal.Selected).Any(x=>x.EquipSlot==32&&x.ItemId==100380059),"wear medal");
((MemoryStream)medal.Stream).SetLength(0);
await (Task)typeof(GameServer).GetMethod("SendPetsAsync",flags)!.Invoke(server,[medal.Stream,medal])!;
Check(Frames(medal).Any(x=>x.Op==14 && x.Data.Length==156 && x.Data[0]==3 && ToUInt16(x.Data,3)==32 &&
    ToUInt32(x.Data,5)==100380059 && x.Data[104]==2),"medal sockets after restore");
var normal=new byte[134+115];normal[133]=1;normal[134]=12;normal[236]=99;
var projected=PetInventory.Actor(normal,Player(22).Selected);
Check(projected[133]==2 && projected[249]==27 && projected[236]==99 && ToUInt32(projected,351)==0,"no option leaks to pet gear");
var mine=Player(12);
var state=db.GetSeason(mine.Account);state.Reset(DateTimeOffset.UtcNow);state.Counts["fest/xp"]=100000;
foreach(int lvl in new[]{5,10})state.Counts["fest/explore-ready/"+lvl]=1;
var seed=typeof(CharStore).GetMethod("SaveSeason",flags)!;
mine.Selected=(CharRow)seed.Invoke(db,[mine.Selected,state,CharStore.GetInventory(mine.Selected)])!;
byte[] claim=[..new byte[13],..GetBytes(7),..new byte[8]];
Check((await Command(mine,1873,claim))[0]==1 && Count(12,490024893)==200,"exploration pending coins");
await Command(mine,1873,claim);
Check(Count(12,490024893)==200,"no duplicate claim");
var passState=new CharStore.SeasonState{AccountId="user15"};
var pass=passState.BladePass;pass.Owner="user15";pass.Character=15;var owner=Player(15);
Check(pass.Level==1 && pass.Claim(owner.Selected,0,1,passState)==1 && pass.Claim(owner.Selected,0,1,passState)==0 &&
      pass.Claim(owner.Selected,1,1,passState)==0 && pass.Claim(owner.Selected,0,2,passState)==0,"blade pass level and ownership");
var blade=Player(16);
blade.DungeonId=100002463;blade.Phase="Dungeon";blade.MapId=100003182;blade.Room=2;
blade.LoadedStoryRooms.Add(blade.MapId);blade.FatigueRooms.Add(blade.MapId);var retiredSnowActor=(uint)Packets.BaseRoomMonsters(blade.MapId)[1].Item1;
blade.KilledByMap[blade.MapId]=[retiredSnowActor];
byte[] layer=new byte[100];layer[0]=2;layer[10]=1;
Check((await Command(blade,45,layer))[0]==1 && blade.MapId==100003179,"enter snowy layer");
var start=Frames(blade).Single(x=>x.Op==29).Data;
Check(start[2]==1 && start[18]==7 && start[31]==12 && ToUInt32(start,14)==100003179,"second map native team");
var stamina=CharStore.GetFatigue(blade.Selected);
await Command(blade,37,new byte[8]);
Check(stamina==CharStore.GetFatigue(blade.Selected),"no duplicate fatigue");
Check((await Command(blade,45,layer))[0]==1 && blade.MapId==100003182,"leave layer");
start=Frames(blade).Single(x=>x.Op==29).Data;
Check(start[2]==2 && start.Length==16 && start[13]==0 && blade.KilledByMap[100003182].SetEquals([retiredSnowActor]),"resume does not recreate actors");
await Command(blade,37,new byte[8]);
blade.DungeonId=100002469;blade.Room=3;blade.MapId=100003214;
blade.LoadedStoryRooms.Add(blade.MapId);blade.FatigueRooms.Add(blade.MapId);
layer[0]=3;
Check((await Command(blade,45,layer))[0]==1 && blade.MapId==100003216,"prison ending");
await Command(blade,37,new byte[8]);
var actors216=Packets.BaseRoomMonsters(blade.MapId);
Check(!blade.SettlementStarted && actors216[3].Item2==70216,"wait for prison objective");
async Task PrisonDeath(ushort actor){
    ((MemoryStream)blade.Stream).SetLength(0);
    await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(server,[blade.Stream,blade,"local",(ushort)39,(byte[])[..GetBytes((uint)actor),..new byte[12]]])!;
}
var beforeScene=blade.Kills;
await PrisonDeath(actors216[0].Item1);
Check(blade.Kills==beforeScene && !blade.SettlementStarted && blade.KilledByMap[100003216].Contains(actors216[0].Item1),"prison extra removed without credit");
await PrisonDeath(actors216[3].Item1);
Check(blade.SettlementStarted,"prison objective settles without extras");
var prisonKills=blade.Kills;
await PrisonDeath(actors216[3].Item1);
Check(blade.Kills==prisonKills && !Frames(blade).Any(x=>x.Op==31),"no duplicate prison clear");
var loot=Player(17);loot.Phase="Dungeon";loot.DungeonId=100000151;loot.MapId=100;loot.DungeonEnteredAt=DateTimeOffset.UtcNow;
foreach(var (key,item) in new (uint,int)[]{(1001,10312874),(1002,490022806)}){
    loot.GroundDrops[key]=new(key,(ushort)key,item,1,100);
    await Command(loot,43,GetBytes(key));var frames=Frames(loot);
    int remove=frames.FindIndex(x=>x.Op==39);
    Check(remove>=0 && (item==10312874 ? frames.FindIndex(x=>x.Op==14)>remove : frames.Any(x=>x.Op==13 && x.Data[0]==45)),"pickup order");
    await Command(loot,43,GetBytes(key));
    Check(Count(17,item)==1 && !Frames(loot).Any(x=>x.Op==39 || x.Op==14),"no duplicate pickup");
}
var notes=Player(19);
var common=Packets.CommonInventory45(notes.Selected);
Check(ToUInt16(common,1)==1 && ToUInt32(common,9)==40,"notes sum");
await Command(notes,160,[..GetBytes((ushort)65),..GetBytes(1)]);
Check(Count(19,490022821)==20 && Count(19,490022806)==40,"gold note grant");
activities.Update(activities.Read().Revision,true,[new(2520,"战令",true)]);
var week=Player(18);
var bst=db.GetBattlePass(week.Account);
typeof(GameServer).GetMethod("BattlePassRefresh",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[bst]);
bst.Weekly=new[]{32,33,35,78,85,38}.Select(id=>new CharStore.BattlePassMissionRow{Id=id}).ToList();
week.Selected=db.SaveBattlePass(week.Selected,bst)!;
week.SettlementPublished=true;week.Phase="Dungeon";
byte[] scores=[60,79,80,90,99,6];
int ix=0;
foreach(uint dungeon in new uint[]{100000151,100002511,100002512,100000003,100000176,100000734}){
    week.DungeonId=dungeon;
    await (Task)typeof(GameServer).GetMethod("BattlePassClearAsync",flags)!.Invoke(server,[week.Stream,week,scores[ix++]])!;
    Check(db.GetBattlePass(week.Account).Weekly[0].Count==Math.Clamp(ix-2,0,3),"S grade threshold "+scores[ix-1]);
}
Check(db.GetBattlePass(week.Account).Weekly.Select(m=>m.Count).SequenceEqual(new[]{3,3,1,1,1,0}) &&
      Frames(week).Count(x=>x.Op==1851)==6,"week progress and projection");
var vault=Player(23);
byte[] Box(ushort slot)=>[..GetBytes(slot),..GetBytes(1)];
Check((await Command(vault,160,Box(84)))[0]==1 && CharStore.GetCargoStage(vault.Selected)==4 && Count(23,68)==0,"gold vault 72");
Check((await Command(vault,160,Box(84)))[0]==0 && Count(23,490710287)==1,"gold vault duplicate");
Check((await Command(vault,160,Box(85)))[0]==1 && CharStore.GetCargoStage(vault.Selected)==6,"fancy vault 104");
var oldVault=Player(24);
oldVault.Selected=(CharRow)typeof(CharStore).GetMethod("NormalizeCargoTools",flags)!.Invoke(db,[oldVault.Selected])!;
Check(Count(24,10319251)==1 && Count(24,68)==0 && CharStore.GetCargoStage(oldVault.Selected)==0,"old vault recovery");
Check((await Command(oldVault,160,Box(84)))[0]==1 && CharStore.GetCargoStage(oldVault.Selected)==4,"old vault use");
var disjoint=typeof(GameServer).GetMethod("DisassemblyRewards",BindingFlags.Static|BindingFlags.NonPublic)!;
foreach(var (rarity,multiplier) in new[]{(0,112),(1,135),(4,180)}){
    var sample=EquipmentCatalog.Wear.Keys.First(id=>EquipmentMetadata.Rarity(id)==rarity && EquipmentMetadata.SellPrice(id)>2000);
    var result=(List<(uint Item,uint Qty)>)disjoint.Invoke(null,[(uint)sample,new Random(0),false])!;
    uint expected=(uint)((long)EquipmentMetadata.SellPrice(sample)*multiplier/15000);
    Check(result.Single(t=>t.Item==3037).Qty==expected && expected>10,"disjoint "+rarity);
    Console.WriteLine($"PASS rarity={rarity} template={sample} sell={EquipmentMetadata.SellPrice(sample)} cubes={expected}");
}
var material=typeof(StormMaterials).GetMethod("Material",BindingFlags.Static|BindingFlags.NonPublic)!;
long MapDrop(uint dungeon,long item)=>(long)material.Invoke(null,[dungeon,item])!;
Check(MapDrop(100000070,3330)==10312874 && MapDrop(100000046,3330)==10312874 &&
      MapDrop(100000070,3331)==3331 && MapDrop(100000151,3330)==3330,"storm material isolation");
var learner=Player(8);
var learned=CharStore.GetSkillTreeSnapshots(learner.Selected).First().Skills.First(t=>t.Level>0 &&
    SkillBranches.Get(learner.Selected.Job,t.Skill,CharStore.GetGrowType(learner.Selected))?.Active==true);
byte[] keys=[1,..GetBytes((ushort)learned.Skill),3,0,2,4];
var priorSkills=Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(learner.Selected));
Check((await Command(learner,331,keys))[0]==1,"command customize");
var skillReload=storage.Open().FindCharacter(8)!;
byte[] projectedCommands=Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(skillReload));
Check(projectedCommands.AsSpan().IndexOf(new byte[]{32,0,32,2,32,4})>=0 && projectedCommands.Length>priorSkills.Length,"command field 4 reload");
var normalSkills=(byte[])typeof(GameServer).GetMethod("SkillInfoFor",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[learner,true,null,null])!;
Check(normalSkills.AsSpan().IndexOf(new byte[]{32,0,32,2,32,4})>=0,"normal command projection");
Check((await Command(learner,331,[2,..keys[1..],..keys[1..]]))[0]==0 &&
      (await Command(learner,331,[..keys[..^1],7]))[0]==0 &&
      (await Command(learner,331,[..keys[..^1]]))[0]==0 &&
      db.FindCharacter(8)!.StateJson==skillReload.StateJson,"reject duplicate/truncated/invalid commands");
Check((await Command(learner,332,new byte[4]))[0]==1 &&
    Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(storage.Open().FindCharacter(8)!)).SequenceEqual(priorSkills),"command reset");
Console.WriteLine("PASS C331 C332 skill customization, relogin, malformed and reset");
var crow=Player(25);
crow.Town=85;crow.Area=1;crow.GamePort=channels.Endpoints.First(t=>t.Def.Group==107).Port;
var countdown=Command(crow,1851,[]);
await Task.Delay(100);
Check(!countdown.IsCompleted && crow.BlackCrow!=null,"crow countdown");
var otherPlayer=Player(26);
var startMs=Environment.TickCount64;
var other=Command(otherPlayer,44,Stack(90,24));
Check(await Task.WhenAny(other,Task.Delay(1800))==other && (await other)[0]==1 && !countdown.IsCompleted,"parallel during countdown");
long latency=Environment.TickCount64-startMs;
Check((await countdown)[0]==1 && crow.DungeonId==BlackCrowRun.Solo,"blackcrow entry");
Console.WriteLine($"PASS other session op44 during blackcrow countdown ms={latency}");
Console.WriteLine("PASS feedback replay");
} catch(Exception e) {Console.Error.WriteLine(e);Environment.ExitCode=1;}
