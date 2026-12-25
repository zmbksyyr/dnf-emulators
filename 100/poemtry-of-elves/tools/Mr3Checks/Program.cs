using FreshRoot;
using System.Reflection;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

if(args.Length>0)
{
    Environment.SetEnvironmentVariable("PVF_PATH",Path.GetFullPath(args[0]));
    if(!PvfResources.Initialize(new AppConfig(),null,Directory.GetCurrentDirectory()))
        throw new FileNotFoundException("Cannot load the requested Script.pvf");
}
Mode1CraftChecks.Run();
var root = Directory.CreateTempSubdirectory("freshroot-check-").FullName;
Directory.CreateDirectory(root+"/state");
var cfg = new AppConfig();
cfg.Database.Port=1;
var log = new FileLog(root);
CharRow Row(int id,int cash)
{
    var j=JsonNode.Parse(CharStore.NewState(0,55))!.AsObject();
    j["cera"]=cash;
    // Buff registration now requires a learned skill.
    if(id==1)j["skills"]!.AsArray().Add(new JsonArray(42,1,20));
    return new CharRow(id,"mock",id-1,"test"+id,55,0,j.ToJsonString());
}
void Check(bool ok,string key){if(!ok)throw new Exception(key);}
var path=root+"/state/store.json";
File.WriteAllText(path,JsonSerializer.Serialize(new{Characters=new[]{Row(1,1000),Row(2,600)}}));
var store=new CharStore(cfg,log,root);
Check(!store.PostgresUp,"isolated file mode");
Check(store.AlignAccountCera()>0 && store.AlignAccountCera()==0,"one migration");
Check(Directory.GetFiles(root+"/state","*.bak").Length==1,"backup");
var wallet=store.GetAccountCera("mock");
Check(wallet==1000,"max");
var after=store.SetCera("mock",1,975,wallet);
Check(wallet-store.GetCera(after)==25 && store.GetCera(store.FindCharacter(2))==975,"spent and shared");
Check(store.SetCera("other",1,1)==null && store.SetCera("mock",1,0,wallet)==null,"ownership and stale balance");
after=store.BuySewingBasket(after,new uint[]{1999001});
Check(after!=null && store.GetCera(after)==675,"sewing");
store=new CharStore(cfg,log,root);
Check(store.AlignAccountCera()==0 && store.GetCera(store.FindCharacter(2))==675,"restart");
var server=new GameServer(cfg,store,log);
var s=new GameSession{Selected=after,Account="mock",Authed=true,Phase="Town"};
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
((ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(server)!)[1]=s;
{
    var id=490710140L;
    var add=store.AddInventoryItem("mock",1,id,2);
    s.Selected=add.Row;
    var b=new byte[19];
    BitConverter.GetBytes((ushort)add.Slot).CopyTo(b,0);
    b[7]=193;
    int seq=s.Seq;
    for(int i=0;i<2;i++)
        await (Task)typeof(GameServer).GetMethod("HandleUseTicketAsync",flags)!.Invoke(server,new object[]{new MemoryStream(),s,b})!;
    var r=store.FindCharacter(1);
    Check(CharStore.GetInventory(r).Single(x=>x.ItemId==id).Count==1,"consume once");
    Check(r.Level==95 && s.Seq-seq>=8,"level and projection");
}
Console.WriteLine("PASS wallet, backup, restart, capsule, duplicate, projection");

foreach(var retired in new long[]{490016725,490021624})
{
    var add=store.AddInventoryItem("mock",1,retired,1);
    s.Selected=add.Row;
    var body=new byte[19];
    BitConverter.GetBytes((ushort)add.Slot).CopyTo(body,0);
    body[7]=193;
    await (Task)typeof(GameServer).GetMethod("HandleUseTicketAsync",flags)!.Invoke(server,new object[]{new MemoryStream(),s,body})!;
    Check(store.FindCharacter(1)==add.Row,"retired item rejected without loss");
}
GiftCatalog.Plan Open(long item, bool package=false, int materials=0)
{
    var inv=new List<long[]>{new long[]{200,item,1}};
    if(materials>0)inv.Add(new long[]{201,490708133,materials});
    var row=Row(3,0) with{StateJson=JsonSerializer.Serialize(new{inventory=inv})};
    return GiftCatalog.Build(row,package?new byte[]{200,0,0}:new byte[]{200,0,1,0,0,0},(ushort)(package?510:511),0);
}
foreach(var (code,id,price) in new[]{(1999003u,490710469,39000),(1999004u,490708666,26800),(1999005u,490706700,22800),(1999006u,490709585,33800)})
{
    Check(CashShopCatalog.TryGet(code,out var offer)&&offer.Item==id&&offer.Cera==price&&offer.Count==1,"offer "+code);
    Check(Open(id,true).Rewards.Count>0,"open "+code);
}
foreach(var box in new[]{490016720,490021603})
{
    var rewards=Open(box).Rewards;
    Check(rewards.Count>0&&!rewards.Any(r=>r.Item is 490016725 or 490021624),"retired rewards");
}
// 490711078 是赛丽亚商店商品（[need material] 490708133x1 是购买价），开盒不再二次扣材料。
Check(Open(490711078).Rewards.Count>0,"shop gift opens without charging need material again");
Check(Open(490711078,false,2).Inventory.Single(i=>i.ItemId==490708133).Count==2,"shop gift keeps owned material on open");
// 梦想白金徽章礼盒 490710903 是森中仙灵商店商品（[need material] 490710872×8 是兑换价），开盒不得二次要求/扣除世界树果实。
Check(NpcShopCatalog.Current.IsShopGood(490710903),"dream emblem box is shop good");
{
    var box=Row(3,0) with{StateJson=JsonSerializer.Serialize(new{inventory=new List<long[]>{new long[]{200,490710903,1},new long[]{201,490710872,2}}})};
    byte[] req=[0xC8,0,1,0,0,0,6,1,..BitConverter.GetBytes(10095355u),0,0];
    var dream=GiftCatalog.Build(box,req,511,0);
    Check(dream.Rewards.Count==1 && dream.Rewards[0].Item==10095355,"dream emblem box opens without material");
    Check(dream.Inventory.Single(x=>x.ItemId==490710872).Count==2,"dream emblem box keeps world tree fruit");
}
foreach(var (box,cost,output) in new[]{(490711078,490708133,490711013),(490711079,490708134,490711014),(490711080,490708135,490711015)})
{
    var buyer=store.FindCharacter(2)!;
    Check(store.BuyNpcShop(buyer,2,15,box,1,DateTimeOffset.UtcNow)==null && buyer==store.FindCharacter(2),"reject unpaid box "+box);
    var funded=store.AddInventoryItem("mock",2,cost,1).Row!;
    var purchase=store.BuyNpcShop(funded,2,15,box,1,DateTimeOffset.UtcNow);
    Check(purchase!=null && !CharStore.GetInventory(purchase.Row).Any(x=>x.ItemId==cost),"pay once "+box);
    byte[] request=[..BitConverter.GetBytes((ushort)purchase!.Slot),1,0,0,0];
    var plan=GiftCatalog.Build(purchase.Row,request,511,0);
    Check(plan.Rewards.Where(x=>x.Item==output).Sum(x=>x.Count)==2,"two contents "+box);
    var opened=store.CommitGift(purchase.Row,plan);
    Check(opened!=null && !CharStore.GetInventory(opened).Any(x=>x.ItemId==box) && store.CommitGift(purchase.Row,plan)==null,"single open "+box);
}
if(!PvfResources.Available){
    Check(AccountCargoPolicy.Allows(490710470,false) && AccountCargoPolicy.Allows(490710473,false)
        && AccountCargoPolicy.Allows(490710858,false) && !AccountCargoPolicy.Allows(100110012,false),
        "embedded V34 account-only packages and untradeable equipment");
    var coins=store.SetGold("mock",2,10100);
    var clear=store.BuyNpcShop(coins,2,15,3037,1,DateTimeOffset.UtcNow);
    Check(clear!=null && CharStore.GetGold(clear.Row)==10000 &&
        CharStore.GetInventory(clear.Row).Single(i=>i.ItemId==3037).Slot==367,"embedded Seria clear cubes");
    var alias=store.BuyNpcShop(clear!.Row,2,15,10319281,1,DateTimeOffset.UtcNow);
    Check(alias!=null && CharStore.GetGold(alias.Row)==0 &&
        CharStore.GetInventory(alias.Row).Any(i=>i.ItemId==10312874) &&
        CharStore.GetInventory(alias.Row).All(i=>i.ItemId!=10319281),"embedded guide alias keeps 10312874");
}
Console.WriteLine("PASS four seasonal packages, costs, retired items and event boxes");

var title=store.AddInventoryItem("mock",1,100331161,1);
var bead=store.AddInventoryItem("mock",1,490710441,1);
var enchanted=store.EnchantTitle(bead.Row,(ushort)bead.Slot,0,(ushort)title.Slot,0,out var why);
Check(enchanted!=null,"title "+why);
var cards=CharStore.GetItemEnchant(enchanted);
Check(BitConverter.ToUInt32(Packets.UpdateItem14(title.Slot,100331161,1,null,null,cards),17)==490705381,"title card");
Check(BitConverter.ToUInt32(Packets.UpdateItem14(title.Slot+1,100331161,1,null,null,cards),17)==0,"different instance");
Check(!CharStore.GetInventory(enchanted).Any(x=>x.ItemId==490710441),"bead consumed");
Check(store.ApplySkillSwitch(enchanted,65534,38,49,65535,out why)==null,"reject unlearned buff");
var skill=store.ApplySkillSwitch(enchanted,42,38,49,65535,out why);
Check(skill!=null,"select learned buff "+why);
var equipped=store.ApplySkillSwitch(skill!,42,13,0,title.Slot,out why);
Check(equipped!=null,"buff "+why);
var again=new CharStore(cfg,log,root).FindCharacter(1);
var buff=CharStore.ProjectSkillSwitch(again);
Check(buff.Skill==42&&buff.Rows.Single().Item==100331161&&Packets.SkillSwitchAll(buff.Skill,buff.Rows).Length==8,"buff restore");
Check(CharStore.ProjectSkillSwitch(store.FindCharacter(2)).Rows.Count==0,"buff isolation");
Console.WriteLine("PASS title bead, duplicate isolation, buff persistence");
var ids=new uint[]{2747157,2747172,2747185};
s.Selected=store.CommitPets(equipped,ids.Select((id,i)=>new PetItem(160+i,id,0)).ToList());
void Move(byte src,ushort from,byte dst,ushort to) =>
    typeof(GameServer).GetMethod("MovePet",flags)!.Invoke(server,new object[]{s,src,from,dst,to,1u});
Move(7,160,3,28);
Check(PetInventory.Read(s.Selected).All(p=>p.Slot<272),"reject wrong color");
Move(7,160,3,27);
Move(3,27,7,160);
Check(PetInventory.Read(s.Selected).Single(p=>p.Slot==272).Item==ids[0],"reject displaced wrong color");
for(int i=1;i<3;i++)Move(7,160,3,(ushort)(27+i));
var bytes=PetInventory.ArtifactWorn13(PetInventory.Read(s.Selected));
for(int i=0;i<3;i++)Check(BitConverter.ToUInt32(bytes,5+153*i)==ids[i],"pet slot "+i);
for(int i=0;i<3;i++)Move(3,(ushort)(27+i),7,65535);
Check(PetInventory.Read(s.Selected).OrderBy(p=>p.Slot).Select(p=>p.Item).SequenceEqual(ids),"pet return");
Check(BitConverter.ToUInt32(PetInventory.Core(new PetItem(1000,1,2,EnchantCard:123)),14)==123,"pet enchant");
Console.WriteLine("PASS pet artifact wear and return, pet enchant");

{
    s.Selected=store.SetCera("mock",1,90000,store.GetAccountCera("mock"));
    var ticket=store.AddInventoryItem("mock",1,490710479,1);
    s.Selected=ticket.Row;
    async Task Cart(bool coupon)
    {
        var data=new byte[34];
        data[2]=2;
        BitConverter.GetBytes(106188u).CopyTo(data,7);
        BitConverter.GetBytes(108753u).CopyTo(data,22);
        if(coupon){
            data[3]=1;
            BitConverter.GetBytes(490710479u).CopyTo(data,28);
            BitConverter.GetBytes((ushort)ticket.Slot).CopyTo(data,32);
        }
        await (Task)typeof(GameServer).GetMethod("HandleCashShopCartAsync",flags)!.Invoke(server,new object[]{new MemoryStream(),s,data})!;
    }
    await Cart(false);
    Check(store.GetAccountCera("mock")==90000,"discount requires coupon");
    await Cart(true);
    var bag=CharStore.GetInventory(store.FindCharacter(1));
    Check(store.GetAccountCera("mock")==39080 && bag.Any(x=>x.ItemId==490710857 && x.Count==2) && !bag.Any(x=>x.ItemId==490710479),"multi-line cash cart");
    await Cart(true);
    Check(store.GetAccountCera("mock")==39080,"consumed coupon replay");
    var fixture=Row(3,0) with {StateJson="""{"inventory":[[65,490711013,1],[66,490711014,1]]}"""};
    var plan=CharStore.PlanDanjin(fixture,65,490711013,new Random(7));
    Check(plan.Single().ItemId==490711015,"notebook + key");
    Check(CharStore.PlanDanjin(fixture with {StateJson="""{"inventory":[[65,490711013,1]]}"""},65,490711013,new Random(7))==null,"missing key");
    var jar=fixture with {StateJson="""{"inventory":[[65,490711015,1]]}"""};
    Check(CharStore.PlanDanjin(jar,65,490711015,new Random(7)).Single().Count>0,"jar reward");
    Check(SkillQuestDiscounts.DiscountFor(0,238,1)==200 && SkillQuestDiscounts.DiscountFor(0,238,2)==100,"6413 SP");
    Check(PremiumContracts.Extend(new(),[new GiftCatalog.Reward(2681930,1,"premium")],100)[PremiumContracts.ServiceKey(5)]==604900,"service deadline");
    Console.WriteLine("PASS cart, coupons, Danjin, skill costs and contract service");
}
