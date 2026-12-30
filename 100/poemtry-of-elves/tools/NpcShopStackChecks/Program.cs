using FreshRoot;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Collections.Concurrent;
using static System.BitConverter;

System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var channels=Path.GetFullPath("channel_info_s100.etc");

var tmp=Directory.CreateTempSubdirectory("NpcShopStackChecks-").FullName;
Directory.SetCurrentDirectory(tmp);
Directory.CreateDirectory("state");
var cfg=new AppConfig{CareerPvfOnly=args.Contains("--career")};
cfg.Database.Host="127.0.0.1";
cfg.Database.Port=1;
if((args.Contains("--pvf") || args.Contains("--career")) && !PvfResources.Initialize(cfg,null,tmp))throw new Exception("Set PVF_PATH");
void Check(bool ok,string k){if(!ok)throw new Exception("FAIL "+k);}
var now=DateTimeOffset.UtcNow;
var cat=NpcShopCatalog.Current;
var get=typeof(NpcShopCatalog).GetMethod("EnsurePayload",BindingFlags.NonPublic|BindingFlags.Static)!;
var payload=(NpcShopCatalog.CachePayload)get.Invoke(null,null)!;
bool Pet(long id)=>GiftCatalog.IsCreatureConsumable(id)||GiftCatalog.IsCreatureArtifact(id)||GiftCatalog.IsCreature(id);
var offers=payload.Offers.Select(e=>{
 var k=e.Key.Split(':');long id=long.Parse(k[2]);
 return (Npc:uint.Parse(k[0]),Shop:uint.Parse(k[1]),Item:id,Offer:e.Value,
 Tab:CharStore.CategoryRange(id).Start,Known:CharStore.IsKnownEquipment(id),Wear:EquipmentMetadata.WornSlot(id),
 Special:MedalDaphne.Dedicated(id)?"Medal":Pet(id)?"Pet":"Main");
}).ToArray();
Console.WriteLine($"Catalog={cat.Count} products={offers.Select(o=>o.Item).Distinct().Count()} shops={offers.Select(o=>o.Shop).Distinct().Count()} source={NpcShopCatalog.BuildReport}");
foreach(var g in offers.GroupBy(o=>(o.Offer.Stackable,o.Special,o.Tab,o.Known,Wear:o.Wear>=0)))
 Console.WriteLine($"{g.Key} {g.Count()} {string.Join(',',g.Select(o=>o.Item).Distinct().Take(4))}");
var csv=args.FirstOrDefault(a=>a.EndsWith(".csv"));
if(csv!=null)File.WriteAllLines(csv,new[]{"NPC,Shop,Item,Stackable,Tab,Known,Wear,Special,Price,Materials"}.Concat(offers.Select(o=>$"{o.Npc},{o.Shop},{o.Item},{o.Offer.Stackable},{o.Tab},{o.Known},{o.Wear},{o.Special},{o.Offer.Price},{string.Join('/',o.Offer.Materials)}")),System.Text.Encoding.UTF8);
CharRow Hero(int id,params long[][] items){
 var j=JsonNode.Parse(CharStore.NewState(0,100))!.AsObject();
 j["inventory"]=JsonSerializer.SerializeToNode(items);
 j["gold"]=100000000;
 j["inventory_expansion_stage"]=0;
 return new CharRow(id,"mock",id-1,"shop"+id,100,0,j.ToJsonString());
}
const long sword=401000104;
long[][] Filled(int n)=>Enumerable.Range(9,n).Select(i=>new long[]{i,27800,1}).ToArray();
CharRow Edit(CharRow r,Action<JsonObject> act){var j=JsonNode.Parse(r.StateJson)!.AsObject();act(j);return r with{StateJson=j.ToJsonString()};}
var initial=new List<CharRow>{
 Hero(1),Hero(2),Hero(3),Hero(4,Filled(23)),Hero(5,[370,10158124,92]),
 Edit(Hero(6,[9,sword,3]),j=>{j["durability"]=new JsonObject{["9"]=17};j["other"]="keep";}),
 Hero(7,Filled(23).Append(new long[]{32,sword,2}).ToArray()),
 Edit(Hero(8,[9,sword,2]),j=>j["sort_lock"]=new JsonObject{["9"]=1}),
 Hero(9),Hero(10,[121,3175,int.MaxValue]),Hero(11,Filled(24).Append(new long[]{374,10158124,92}).ToArray()),
 Edit(Hero(12,Filled(24)),j=>j["inventory_expansion_stage"]=1),
 Hero(13,[121,3175,2]),Hero(14,[121,490709560,24]),Hero(15,[121,490011648,2600]),Hero(16,[65,3175,3]),
 Hero(17,[121,10005327,20]),Hero(18)
};
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new {Characters=initial}));
var log=new FileLog(tmp);
var store=new CharStore(cfg,log,tmp);
Check(!store.PostgresUp,"must be isolated");
CharRow Buy(int id,uint npc,uint shop,long item,uint n=1){
 var old=store.FindCharacter(id)!;
 var result=store.BuyNpcShop(old,npc,shop,item,n,now)??throw new Exception($"buy {item} gold={CharStore.GetGold(old)}");
 Console.WriteLine($"bought {item} slot={result.Slot} ACK={result.Count} bag="+string.Join(",",CharStore.GetInventory(result.Row).Where(x=>x.ItemId==item)));
 return result.Row;
}

var one=Buy(1,1,2,sword,0);var two=Buy(1,1,2,sword);
void Gear(CharRow r,long item,int count){
 var a=CharStore.GetInventory(r).Where(x=>x.ItemId==item).ToArray();
 Check(a.Length==count&&a.All(x=>x.Count==1&&x.Slot is >=9 and <=64)&&a.Select(x=>x.Slot).Distinct().Count()==count,"gear "+item);
}
Gear(two,sword,2);
Check(CharStore.GetGold(two)==100000000-7000,"gold");
Check(store.BuyNpcShop(one,1,2,sword,1,now)==null && store.FindCharacter(1)==two,"stale purchase");
Gear(store.SortInventory(two,1,0)!,sword,2);
Buy(2,1,2,3175,2);
Check(CharStore.GetInventory(Buy(2,1,2,3175,3)).Single()==(121,3175,5),"stack");
Gear(Buy(3,1,2,sword,3),sword,3);
void Reject(int id,uint npc,uint shop,long item,uint qty){
 var old=store.FindCharacter(id)!;
 Check(store.BuyNpcShop(old,npc,shop,item,qty,now)==null && store.FindCharacter(id)==old,"no debit "+id);
}
Reject(4,1,2,sword,2);Buy(4,1,2,sword);Reject(4,1,2,sword,1);
Reject(10,1,2,3175,1);Reject(11,45,28,27130,1);
Reject(3,1,2,sword,uint.MaxValue);Reject(3,1,2,3175,0);
Reject(3,1,2,sword,57);Reject(3,1,2,9999999,1);
var ex=Buy(5,45,28,27130,2);Gear(ex,27130,2);
Check(!CharStore.GetInventory(ex).Any(i=>i.ItemId==10158124)&&CharStore.GetGold(ex)==100000000-237600,"exchange");
Gear(Buy(12,1,2,sword,2),sword,2);
Check(CharStore.GetInventory(Buy(16,1,2,3175)).Contains((121,3175,1)),"wrong tab");
Buy(14,2,15,490709559,1);
var limited=Buy(14,2,15,490709559,1);
Check(CharStore.GetInventory(limited).Single(i=>i.ItemId==490709559).Count==2 &&
    CharStore.GetInventory(limited).Single(i=>i.ItemId==490709560).Count==8,"weekly exchange");
Reject(14,2,15,490709559,1);
Buy(15,383,150,100380051);Buy(15,383,150,100380051);
Buy(15,383,150,90002);var guild=Buy(15,383,150,90002,2);
var medals=CharStore.GetMedals(guild);
Check(medals.Count(o=>o.Item==100380051&&o.Count==1)==2&&
    medals.Single(o=>o.Item==90002).Count==3&&!CharStore.GetInventory(guild).Any(),"medals and gem");
var creature=Buy(17,152,68,400990074);
Reject(17,152,68,400990074,1);
Check(PetInventory.Read(creature).Single().Item==400990074,"creature");
Buy(18,36,22,63502);var artifacts=Buy(18,36,22,63502);
var art=PetInventory.Read(artifacts);
Check(art.Count==2 && art.All(x=>x.Slot>=160 && x.Slot<=215 && x.Item==63502) &&
    !CharStore.GetInventory(artifacts).Any(),"artifacts");
var migrate=typeof(CharStore).GetMethod("NormalizeShopEquipment",BindingFlags.NonPublic|BindingFlags.Instance)!;
CharRow Fix(int id)=>(CharRow)migrate.Invoke(store,[store.FindCharacter(id)])!;
var split=Fix(6);Gear(split,sword,3);
Check(split==Fix(6)&&split.StateJson.Contains("keep")&&CharStore.GetDurability(split).Single().Key==9,"metadata and idempotence");
foreach(int id in new[]{7,8,13}) Check(store.FindCharacter(id)==Fix(id),"preserve locked, full or material");
var after=new CharStore(cfg,log,tmp);
Gear(after.FindCharacter(1)!,sword,2);Gear(after.FindCharacter(3)!,sword,3);Gear(after.FindCharacter(6)!,sword,3);
var flags=BindingFlags.NonPublic|BindingFlags.Static;
var plan=typeof(CharStore).GetMethod("TryPlaceShopGrant",flags)!;
var pet=typeof(CharStore).GetMethod("TryPlacePet",flags)!;
var blank=Hero(91) with { StateJson="{}" };
int total=0;
foreach(var x in offers){
 var id=x.Item;
 var stack=x.Offer.Stackable;
 if(x.Special=="Medal"){
  var list=new List<CharStore.MedalItem>();Check(CharStore.TryAddMedals(list,[(id,1L),(id,1L)])&&list.Count==(stack?1:2)&&list.Sum(o=>o.Count)==2,"medal "+id);
 } else if(x.Special=="Pet"){
  var pets=new List<PetItem>();
  for(int i=0;i<2;i++)Check((bool)pet.Invoke(null,[pets,id,1L,0])!,"pet "+id);
  Check(pets.Count==(stack?1:2) && pets.All(p=>p.Item==id),"pet tab "+id);
 } else {
  var bag=new List<(int Slot,long ItemId,long Count)>();
  for(int i=0;i<2;i++)Check((bool)plan.Invoke(null,[blank,bag,id,1L,stack,0])!,"plan "+id);
  Check(bag.Count==(stack?1:2)&&bag.Sum(a=>a.Count)==2&&bag.Select(a=>a.Slot).Distinct().Count()==bag.Count
    &&bag.All(a=>a.ItemId==id&&a.Count==(stack?2:1)),"slots "+id);
  if(!stack)Check(x.Tab==9,"gear tab "+id);
 }
 total++;
}
Console.WriteLine($"PASS placement for {total} offers. stackable={offers.Count(x=>x.Offer.Stackable)}, separate={offers.Count(x=>!x.Offer.Stackable)}");
var blade=typeof(CharStore).GetMethod("BladeSongGrant",flags)!;
var items=new List<(int Slot,long ItemId,long Count)>();
var updates=new List<(int Slot,long Item,long Count)>();
Check((bool)blade.Invoke(null,[items,sword,3L,updates,0])! && items.Count==3 && items.All(i=>i.Count==1)&&updates.Count==3,"event batch");
Check(!(bool)blade.Invoke(null,[items,sword,22L,updates,0])! && items.Count==3 && updates.Count==3,"event rollback");
var service=new GameServer(cfg,store,log,table:ChannelTable.Load(channels,log));
var priv=BindingFlags.Instance|BindingFlags.NonPublic;
var peers=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",priv)!.GetValue(service)!;
var dispatch=typeof(GameServer).GetMethod("DispatchAsync",priv)!;
var hero=store.FindCharacter(9)!;
var p=new GameSession{Account=hero.AccountId,Selected=hero,Stream=new MemoryStream(),Town=38,Area=1,Phase="Town",
 Authed=true,GamePort=20012,Roster=store.ListCharacters(hero.AccountId),BackpackInitSent=true};
peers[9]=p;
async Task Send(uint qty,params int[] slots){
 var wire=(MemoryStream)p.Stream;wire.SetLength(0);
 byte[] request=[..GetBytes((uint)sword),..GetBytes(qty),..GetBytes(2u),..GetBytes(1u),0];
 await (Task)dispatch.Invoke(service,[wire,p,"test",(ushort)21,request])!;
 var b=wire.ToArray();var rows=new List<int>();int ack=-1;
 for(int off=0;off<b.Length;){
  int size=ToInt32(b,off+3);Check(size>=16&&off+size<=b.Length,"packet");
  int op=ToUInt16(b,off+1);
  if(op==21&&b[off]==1&&b[off+16]==1){ack=ToUInt16(b,off+33);Check(ToUInt32(b,off+39)==1,"ACK single item");}
  if(op==14&&b[off]==0&&size==172&&ToUInt32(b,off+21)==sword){
   Check(ToUInt32(b,off+25)==1,"wire single item");
   rows.Add(ToUInt16(b,off+19));
  }
  off+=size;
 }
 Console.WriteLine($"C21 qty={qty} ack slot={ack} N14 slots={string.Join(',',rows)}");
 Check(ack==slots.First()&&rows.SequenceEqual(slots),"wire rows");
}
await Send(1,9);await Send(1,10);await Send(2,11,12);Gear(p.Selected,sword,4);
Console.WriteLine("PASS purchases, limits, material debit, full/expanded bag, sort, migration, reload and packet rows");
