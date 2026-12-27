using FreshRoot;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
using System.Collections;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var channels=Path.GetFullPath("channel_info_s100.etc");
var dir=Directory.CreateTempSubdirectory("MiangAuction-").FullName;
Directory.SetCurrentDirectory(dir);
Directory.CreateDirectory("state");
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var cat=MiangCatalog.Current;
long[] ids=[400410000,400410174,cat.CompassesByItemId.Values.Last(c=>c.Trade).ItemId];
var state=JsonSerializer.Serialize(new{gold=20000000});
var buyer=new CharRow(2,"buyer",0,"buyer",100,11,JsonSerializer.Serialize(new{gold=1500000000}));
foreach(var id in ids)
for(int i=0;i<6;i++){
 int slot=(id==ids[0]?100:0)+i+Array.IndexOf(ids,id)*10;
 state=JadeInventory.IsCompass(id)?JadeInventory.AddCompass(state,slot,id,JadeInventory.CreateCompass(id))
     :JadeInventory.Add(state,slot,id,JadeInventory.Create(id));
}
var bound=cat.CompassesByItemId.Values.First(c=>!c.Trade).ItemId;
state=JadeInventory.AddCompass(state,50,bound,JadeInventory.CreateCompass(bound));
var raw=JadeInventory.Create(ids[0]);raw[13]=0;
state=JadeInventory.Add(state,150,ids[0],raw);
var worn=JadeInventory.Create(ids[1]);state=JadeInventory.Add(state,51,ids[1],worn);
var bag=JadeInventory.ReadState(state);bag[^1]=bag[^1] with {Slot=200};state=JadeInventory.WriteState(state,bag);
var seller=buyer with {Id=1,AccountId="seller",Name="seller",StateJson=state};
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=new[]{seller,buyer},AccountCera=new{buyer=5000}}));
var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);
var game=new GameServer(cfg,db,log,table:ChannelTable.Load(channels,log));
object Invoke(string name,params object[] args)=>typeof(GameServer).GetMethod(name,flags).Invoke(game,args);
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
foreach(var c in new[]{seller,buyer})online[c.Id]=new GameSession{Authed=true,Account=c.AccountId,Phase="Town",Selected=db.FindCharacter(c.Id),Stream=new MemoryStream(),GamePort=20000,Town=38};
async Task<byte[]> Op(int who,ushort op,byte[] body){
 var s=online[who];var ms=(MemoryStream)s.Stream;ms.SetLength(0);
 await (Task)Invoke("DispatchAsync",ms,s,"fixture",op,body);
 var bytes=ms.ToArray();
 for(int i=0;i<bytes.Length;i+=ToInt32(bytes,i+3))
 if(bytes[i]==1 && ToUInt16(bytes,i+1)==(op==187?186:op))return bytes[(i+16)..(i+ToInt32(bytes,i+3))];
 throw new Exception($"no response {op}");
}
void Check(bool ok,string label){if(!ok)throw new Exception(label);}
var legacyRaw=(byte[])raw.Clone();
var oldBag=new List<JadeItem>{new(0,ids[0],legacyRaw)};
var migrated=JadeInventory.Repartition(oldBag)!.Single();
Check(migrated.Slot==100 && ToUInt16(migrated.Raw)==100 && migrated.Raw.AsSpan(2).SequenceEqual(legacyRaw.AsSpan(2)),"migration");
var full=Enumerable.Range(100,100).Select(i=>migrated with {Slot=i}).ToList();
Check(JadeInventory.FreeSlot(full,ids[0])==-1 && JadeInventory.FreeSlot(full,ids[1])==0 && JadeInventory.Repartition([..full,..oldBag])==null,"full page");
byte[] Drag(ushort from,ushort to)=>[47,..GetBytes(to),..GetBytes(0),..GetBytes(0),47,..GetBytes(from),..GetBytes((int)ids[0]),..GetBytes(0),..GetBytes(-1),0,0];
foreach(var (from,to,ok) in new[]{(150,11,false),(150,200,false),(150,201,true),(201,150,true)}){
 Check(((await Op(1,19,Drag((ushort)from,(ushort)to)))[0]==1)==ok,"drag ack");
 Check(JadeInventory.Read(db.FindCharacter(1)).Any(i=>i.Slot==(ok?to:from)&&i.ItemId==ids[0]&&i.Raw.AsSpan(2).SequenceEqual(raw.AsSpan(2))),"drag state");
}
Console.WriteLine("PASS migration, capacity and drag");
if(args.Length>1){
 var legacy=JsonDocument.Parse(File.ReadAllBytes(args[1])).RootElement.GetProperty("Characters").EnumerateArray().Single(c=>c.GetProperty("Id").GetInt32()==1).Deserialize<CharRow>();
 Check(CharStore.GetEquipSlotStat(legacy)==19 && CharStore.CanUseOffHand(legacy,101040587),"earring and offhand");
 var temp=Directory.CreateTempSubdirectory("GearCheck-").FullName;
 Directory.CreateDirectory(Path.Combine(temp,"state"));
 File.WriteAllText(Path.Combine(temp,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{buyer}}));
 var shop=new CharStore(cfg,log,temp);
 foreach(int quantity in new[]{1,1,2})Check(shop.AddInventoryItem("buyer",2,101040587,quantity).Row!=null,"gear grant");
 Check(shop.AddInventoryItem("buyer",2,101040587,53).Row==null,"overflow");
 foreach(int quantity in new[]{1,2})shop.AddInventoryItem("buyer",2,1286,quantity);
 var pack=CharStore.GetInventory(shop.FindCharacter(2));
 Check(pack.Count(x=>x.ItemId==101040587&&x.Count==1)==4&&pack.Select(x=>x.Slot).Distinct().Count()==5&&pack.Single(x=>x.ItemId==1286).Count==3,"independent weapons");
 Console.WriteLine("PASS weapons, stackables, capacity, offhand, earring");
}
if(args.Length>1){
 var legacy=JsonDocument.Parse(File.ReadAllBytes(args[1])).RootElement.GetProperty("Characters").EnumerateArray().Single(c=>c.GetProperty("Id").GetInt32()==1).Deserialize<CharRow>();
 legacy=legacy with { StateJson=JadeInventory.WriteState(legacy.StateJson,oldBag) }; var old=JadeInventory.Read(legacy).Single();
 var copy=Directory.CreateTempSubdirectory("JadeLegacy-").FullName;
 Directory.CreateDirectory(Path.Combine(copy,"state"));
 File.WriteAllText(Path.Combine(copy,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{legacy}}));
 var tmp=new CharStore(cfg,log,copy);
 tmp.NormalizeJadeSlots(tmp.FindCharacter(1));
 var updated=JadeInventory.Read(tmp.FindCharacter(1)).Single();
 Check(updated.Slot==100&&ToUInt16(updated.Raw)==100&&updated.Raw.AsSpan(2).SequenceEqual(old.Raw.AsSpan(2)),"legacy copy");
 Console.WriteLine($"PASS legacy {updated.ItemId} {old.Slot}->{updated.Slot} options={Convert.ToHexString(updated.Raw.AsSpan(128,12))}");
}
// Compare fields consumed by the client, including compass room counts and jade power.
bool Preview(byte[] packet, int item, byte[] inventory) =>
 ToUInt32(packet,item+2)==ToUInt32(inventory,2) &&
 packet.AsSpan(item+92,16).SequenceEqual(JadeWire.ForClient(inventory).AsSpan(128,16)) &&
 ToUInt32(packet,item+112)==ToUInt32(inventory,144);
byte[] Request(long id,int slot)=>[0,JadeInventory.IsCompass(id)?(byte)48:(byte)47,..GetBytes((ushort)slot),..GetBytes((int)id),..GetBytes(1),..GetBytes(-1),..GetBytes(50000),..GetBytes(50000),..GetBytes(0)];
foreach(var pair in new[]{(ids[0],150),(ids[1],200),((long)bound,50),(ids[1],0)})
 Check((await Op(1,183,Request(pair.Item1,pair.Item2)))[0]==0,"bad item accepted");
Check(CharStore.GetGold(db.FindCharacter(1))==20000000,"fee on reject");
var field=typeof(GameServer).GetField("_auctionState",flags);
object St()=>field.GetValue(game);
JsonElement Snapshot()=>JsonSerializer.SerializeToElement(St());
List<JadeItem> Items(int who,long id)=>JadeInventory.IsCompass(id)?JadeInventory.ReadCompasses(db.FindCharacter(who)):JadeInventory.Read(db.FindCharacter(who));
foreach(var id in ids)for(int route=1;route<=5;route++){
 int slot=(id==ids[0]?100:0)+Array.IndexOf(ids,id)*10+route;
 var before=Items(1,id).Single(x=>x.Slot==slot).Raw;
 var quote=await Op(1,182,[0,..GetBytes((int)id),..new byte[5]]);
 Check(quote.Length==58 && quote[1]==0 && ToUInt32(quote,2)>0,"native quote");
 Check((await Op(1,183,Request(id,slot)))[0]==1,"register");
 Check(Items(1,id).All(i=>i.Slot!=slot),"wrong slot");
 field.SetValue(game,null);
 byte[] q=new byte[195];q[7]=1;GetBytes((int)id).CopyTo(q,10);
 var result=await Op(2,186,q);
 Check(result.Length==216 && Preview(result,33,before),"preview");
 var list=ToUInt64(result,8);
 var mine=await Op(1,188,[0]);
 Check(mine.Length==212 && Preview(mine,34,before),"my listings");
 if(route==1)await Op(2,334,[..GetBytes(50000),..GetBytes(1),..GetBytes(list),..GetBytes((int)id)]);
 if(route==2)await Op(1,184,[0,..GetBytes(list)]);
 if(route>=4)await Op(2,185,[0,..GetBytes(route==4?20000:50000),..GetBytes(list),..GetBytes((int)id)]);
 if(route==4){
  var bids=await Op(2,189,[0]);
  Check(bids.Length==196&&Preview(bids,21,before),"bid preview");
 }
 if(route==3||route==4)Invoke("ExpireAuctionListings",St(),DateTimeOffset.UtcNow.ToUnixTimeSeconds()+90000,new List<int>());
 int who=route==2||route==3?1:2;
 var m=Snapshot().GetProperty("Mails").EnumerateArray().Last(x=>x.GetProperty("ToCharId").GetInt32()==who&&x.GetProperty("Items").GetArrayLength()>0);
 Check(m.GetProperty("Items")[0].GetProperty("RawItem").GetBytesFromBase64().SequenceEqual(before),"mail");
 var qty=Items(who,id).Count;
 byte[] claim=[..GetBytes(1),..GetBytes(m.GetProperty("Id").GetUInt64())];
 await Op(who,95,claim);await Op(who,95,claim);
 var items=Items(who,id);
 Check(JadeInventory.IsCompass(id)||JadeInventory.CanOccupy(id,items.Last().Slot),"delivery page");
 Check(items.Count==qty+1&&items.Last().Raw.AsSpan(2).SequenceEqual(before.AsSpan(2)),"delivery or duplicate");
 Console.WriteLine($"PASS {id} route={route}");
}
byte[] Consign(byte dir,int gold)=>[..GetBytes(0),dir,..GetBytes(gold),..GetBytes(100)];
foreach(byte direction in new byte[]{0,1}){
 int who=direction+1;
 Check((await Op(who,183,Consign(direction,1000000)))[0]==0,"old rate");
 var reg=await Op(who,183,Consign(direction,500000));
 Check(reg[0]==1,"new rate");
 var deal=Snapshot().GetProperty("Listings").EnumerateArray().Single(l=>l.GetProperty("Id").GetUInt64()==ToUInt64(reg,1));
 Check(deal.GetProperty("GoldAmount").GetInt64()==500000&&deal.GetProperty("CeraAmount").GetInt64()==100,"ratio");
 int taker=3-who;
 var balance=CharStore.GetGold(db.FindCharacter(taker));
 var points=db.GetCera(db.FindCharacter(taker));
 Check((await Op(taker,334,[..GetBytes(100),..GetBytes(1),..reg[1..9],..GetBytes(0)]))[0]==1,"consign trade");
 Check(CharStore.GetGold(db.FindCharacter(taker))==balance+(direction==0?500000:-500000)&&db.GetCera(db.FindCharacter(taker))==points+(direction==0?-100:100),"trade settlement");
 Check(Snapshot().GetProperty("Mails").EnumerateArray().TakeLast(2).All(m=>m.GetProperty("Gold").GetInt64()==0&&m.GetProperty("Cera").GetInt64()==0),"receipt duplicated payment");
}
Console.WriteLine("PASS consign both directions");
var priceFn=typeof(GameServer).Assembly.GetType("FreshRoot.MiangAuction").GetMethod("Price",BindingFlags.Static|BindingFlags.NonPublic);
uint Price(long id,byte[] data)=>(uint)priceFn.Invoke(null,new object[]{id,data});
var affix=new byte[153];
Check(Price(400410171,affix)==200000&&Price(400410172,affix)==55000000&&Price(400410173,affix)==310000000&&Price(400410174,affix)==15000000,"base prices");
affix[128]=6;affix[132]=255;
Check(Price(400410172,affix)==55000000,"negative skill");
affix[132]=30;
Check(Price(400410172,affix)==320000000&&Price(400410174,affix)>100000000,"skill");
foreach(var c in cat.CompassesByItemId.Values.Where(c=>c.Trade&&c.Floor is 6 or 7 or 18)){
 var quote=Price(c.ItemId,new byte[153]);
 Check(quote==(c.Floor==6?2300000u:c.Floor==7?4800000u:280000000u),"compass price");
}
var party18=cat.CompassesByItemId.Values.First(c=>c.Trade&&c.Party&&c.Floor==18);
var mods=new byte[153];
for(int n=0;n<=4;n++){
 Check(Price(party18.ItemId,mods)==280000000u+Math.Min(n,3)*190000000u,"18 party options");
 mods[128+n]=(byte)(146+n);
}
Console.WriteLine("PASS prices");
Invoke("BotListTick",St(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
var seen=new HashSet<long>();
foreach(var row in (IEnumerable)St().GetType().GetProperty("Listings").GetValue(St())){
 var id=(long)row.GetType().GetProperty("ItemId").GetValue(row);
 if(!JadeInventory.IsJade(id)&&!JadeInventory.IsCompass(id))continue;
 var bytes=(byte[])row.GetType().GetProperty("RawItem").GetValue(row);
 Check(bytes.Length==153&&ToUInt32(bytes,2)==id&&bytes[128]!=0,"bot options "+id);
 Check(cat.FindCompass(id)?.Trade!=false,"bound bot");seen.Add(id);
}
Check(seen.Count==274,"template count "+seen.Count);
Console.WriteLine("PASS 274 templates");
// Replay an empty-name C187 against a complete catalog, including the last partial page.
if(args.Length>0){
 File.Copy(Path.GetFullPath(args[0]),Path.Combine(db.StateDir,"auction.json"),true);
 field.SetValue(game,null);
 await (Task)Invoke("EnsureAuctionStateAsync");
 Invoke("BotListTick",St(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
}
var listings=(IEnumerable)St().GetType().GetProperty("Listings").GetValue(St());
var expectedLists=new Dictionary<int,Dictionary<ulong,byte[]>>();
void Include(int category,ulong key,byte[] value){
 if(!expectedLists.TryGetValue(category,out var group))expectedLists[category]=group=new();
 group.Add(key,value);
}
long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
foreach(var offer in listings){
 var type=offer.GetType();
 var id=(long)type.GetProperty("ItemId").GetValue(offer);
 if(!JadeInventory.IsJade(id)&&!JadeInventory.IsCompass(id))continue;
 if((long)type.GetProperty("ExpiresAt").GetValue(offer)<=now)continue;
 var key=(ulong)type.GetProperty("Id").GetValue(offer);
 var rawItem=(byte[])type.GetProperty("RawItem").GetValue(offer);
 Include(50000,key,rawItem);
 if(cat.FindCompass(id) is {} compass){
  Include(50010,key,rawItem);Include(50010+compass.Floor,key,rawItem);
 }else Include(cat.FindOdd(id).Real?50001:50002,key,rawItem);
}
foreach(var (category,offers) in expectedLists){
 var found=new HashSet<ulong>();
 for(int offset=0;offset<offers.Count;offset+=60){
  var q=new byte[189];
  Convert.FromHexString("000000000051C308001F0000000000000000000803").CopyTo(q,0);
  GetBytes((ushort)category).CopyTo(q,5);GetBytes(offset).CopyTo(q,1);
  q[20]=(byte)(category==50001?3:category==50002?4:category>=50010?5:0);
  var page=await Op(2,187,q);
  int n=ToUInt16(page,6);
  Check(page[0]==1&&ToUInt32(page,2)==offers.Count&&n==Math.Min(60,offers.Count-offset)&&page.Length==8+n*208,"category page");
  for(int j=0;j<n;j++){
   int pos=8+208*j;var key=ToUInt64(page,pos);
   Check(found.Add(key)&&offers.ContainsKey(key)&&Preview(page,pos+25,offers[key]),"duplicate or mixed item");
  }
 }
 Check(found.Count==offers.Count,"missing item");
 Console.WriteLine($"PASS category={category} count={found.Count}");
}
if(args.Length>0)return;
// Keep one system offer per category for end-to-end purchase checks.
var stock=(IList)St().GetType().GetProperty("Listings").GetValue(St());
var kept=new HashSet<long>();
for(int i=stock.Count-1;i>=0;i--){
 var id=(long)stock[i].GetType().GetProperty("ItemId").GetValue(stock[i]);
 if(!ids.Contains(id)||!kept.Add(id))stock.RemoveAt(i);
}
foreach(var id in ids){
 byte[] q=new byte[195];q[7]=1;GetBytes((int)id).CopyTo(q,10);
 var page=await Op(2,186,q);
 var price=ToUInt32(page,24);
 var key=ToUInt64(page,8);
 var original=Snapshot().GetProperty("Listings").EnumerateArray().Single(l=>l.GetProperty("Id").GetUInt64()==key).GetProperty("RawItem").GetBytesFromBase64();
 Check(Preview(page,33,original),"bot preview");
 await Op(2,334,[..GetBytes(price),..GetBytes(1),..GetBytes(key),..GetBytes((int)id)]);
 var mail=Snapshot().GetProperty("Mails").EnumerateArray().Last();
 await Op(2,95,[..GetBytes(1),..GetBytes(mail.GetProperty("Id").GetUInt64())]);
 Check(Items(2,id).Last().Raw.AsSpan(2).SequenceEqual(original.AsSpan(2)),"bot delivery");
 Console.WriteLine("PASS system purchase "+id);
}
