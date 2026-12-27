using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreshRoot;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
int assertions=0;
void Check(bool value,string name){
    if(!value)throw new Exception(name);
    assertions++;
}
CharRow Fixture(long id,int job=0,int grow=49,int gold=100000000,int level=100,int count=1)
    =>new(1,"isolate",0,"trial",level,job,JsonSerializer.Serialize(new{
        inventory=new[]{new long[]{65,id,count}},job,grow_type=grow,level,gold}));
CharRow Modify(CharRow r,Action<JsonObject> mutate){
    var state=JsonNode.Parse(r.StateJson).AsObject();
    mutate(state);return r with {StateJson=state.ToJsonString()};
}
byte[] choice(params uint[] ids){
    var b=new byte[10+4*ids.Length];b[0]=65;b[2]=1;
    for(int i=0;i<ids.Length;i++)BitConverter.GetBytes(ids[i]).CopyTo(b,8+4*i);
    return b;
}
byte[] single=[65,0,1,0,0,0];
GiftCatalog.Plan Open(CharRow r,byte[] b=null)=>GiftCatalog.Build(r,b??single,160,now);
void Denied(CharRow r,string label,byte[] body=null){
    var initial=r.StateJson;
    try{Open(r,body);throw new Exception("Unexpected successful opening / "+label);}
    catch(InvalidDataException){Check(r.StateJson==initial,label);}
    catch(InvalidOperationException ex) when (ex.GetType().FullName=="FreshRoot.GiftCatalog+MissingMaterial")
    {Check(r.StateJson==initial,label);}
}
var boxRequest=choice(100050885);
boxRequest[2]=8;
var armor=Open(Fixture(CharStore.HighestArmorBoxCloth,count:8),boxRequest);
Check(armor.Craft.Count==8 && armor.Craft.All(x=>x.Value.Item==100050885 &&
    x.Value.Quality is >=999999893 and <=999999992 or 999999998 &&
    armor.Inventory.Contains((x.Key,100050885,1))),"boxed equipment carries one seed per slot");
Check(Open(Fixture(490708151)).Craft.Count==0,"stackable rewards keep their quantity");
Check(Open(Fixture(490022722,11,53)).Avatars.Single().ItemId==412600243,"Blade cosmetic");
Check(Open(Fixture(490025122,2,53)).Avatars.Single().ItemId==404600042,"assault cosmetic");
Check(Open(Fixture(490708151)).Rewards.Single().Count==5,"shop reward");
Check(Open(Fixture(490021841),choice(490019294)).Rewards.Single().Count==3,"material selection");
Check(Open(Fixture(490708144),choice(490708145,490708146,490708147)).Rewards.Count==3,"Hope set");
Denied(Fixture(490708144),"missing fixed selection",choice(490708147,490708148,490708149));
Denied(Fixture(490021841),"unlisted product",choice(490022722));
Denied(Fixture(490708144),"duplicate selection",choice(490708145,490708146,490708146));
Denied(Fixture(490021841),"no selection");
// The PVF [need material] prices apply at exchange time. An owned box is already paid for.
foreach(var (box,currency,price) in new[]{(1260,3312,1),(10309366,10309367,24)}){
    var owned=Fixture(box);
    var paid=Open(owned);
    Check(paid.Rewards.Count>0 && !paid.Inventory.Any(x=>x.ItemId==box),"open paid box without extra currency");
    var withCurrency=Open(Modify(owned,n=>n["inventory"].AsArray().Add(new JsonArray(121,currency,price))));
    Check(withCurrency.Inventory.Single(x=>x.Slot==121)==(121,currency,price),"do not charge the exchange price twice");
}
Denied(Fixture(8219,gold:999999),"jar fee");
Denied(Fixture(10313378),"jar class");
Denied(Fixture(490022711),"batch",new byte[]{65,0,2,0,0,0});
Denied(Modify(Fixture(490022711),n=>n["equipment_lock"]=new JsonObject{["65"]=1}),"locked jar");
Denied(Modify(Fixture(490022711),n=>{
    for(int i=9;i<=64;i++)n["inventory"].AsArray().Add(new JsonArray(i,101000860,1));
}),"equipment capacity");
Denied(Fixture(10001558,gold:int.MaxValue),"gold cap");
for(int i=0;i<50;i++)
    Check(Open(Fixture(490706240)).Rewards.Any(r=>r.Item==490706241),"wedding guaranteed reward");
Check(Open(Fixture(10002843,level:80)).Rewards.Count==8,"empty costume pools");
var d=Directory.CreateTempSubdirectory("item-regression-").FullName;
Directory.CreateDirectory(Path.Combine(d,"state"));
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(d);
CharStore Store(IEnumerable<CharRow> characters){
    File.WriteAllText(Path.Combine(d,"state/store.json"),JsonSerializer.Serialize(new {Characters=characters}));
    var store=new CharStore(cfg,log,d);
    Check(!store.PostgresUp,"isolated store");
    return store;
}
var h=Fixture(8219);
var original=new[]{10307159,10309136,10309139,10309141};
var large=original.Select((id,k)=>Fixture(id) with{Id=k+2}).ToArray();
var db=Store(large.Prepend(h));
var plan=Open(h);
var received=db.CommitGift(h,plan);
Check(received!=null&&CharStore.GetGold(received)==99000000&&CharStore.GetInventory(received).All(x=>x.ItemId!=8219),"single fee and grant");
Check(db.CommitGift(h,plan)==null&&CharStore.GetGold(db.FindCharacter(1))==99000000,"no repeated commit");
var deliver=typeof(CharStore).GetMethod("DeliverPendingBoxItems",BindingFlags.Instance|BindingFlags.NonPublic);
CharRow Delivery(CharStore store,CharRow r)=>(CharRow)deliver.Invoke(store,[r]);
var claims=new List<CharRow>();
var pendingById=new Dictionary<int,long[]>();
foreach(var r in large){
    var gift=Open(r);
    var next=db.CommitGift(r,gift);
    Check(next!=null&&gift.DeferredItems.Count>0,"pending recorded");
    Check(Delivery(db,next).StateJson==next.StateJson,"no space");
    Check(CharStore.GetInventory(next).Count+gift.DeferredItems.Count==gift.Rewards.Count,"complete inventory");
    pendingById[next.Id]=gift.DeferredItems.Order().ToArray();
    claims.Add(Modify(next,n=>n["inventory"]=new JsonArray()));
}
var reloaded=Store(claims);
foreach(var r in claims){
    var after=Delivery(reloaded,r);
    Check(after.StateJson!=r.StateJson,"first delivery");
    Check(Delivery(reloaded,after).StateJson==after.StateJson,"no repeated delivery");
    var all=CharStore.GetInventory(after).Select(x=>x.ItemId).ToList();
    if(JsonNode.Parse(after.StateJson)["pending_box_items"] is JsonArray remaining){
        Check(remaining.Count>0,"remaining items");
        var cleared=Modify(after,n=>n["inventory"]=new JsonArray());
        var fresh=Store([cleared]);
        var final=Delivery(fresh,cleared);
        Check(JsonNode.Parse(final.StateJson)["pending_box_items"]==null,"queue drained");
        all.AddRange(CharStore.GetInventory(final).Select(i=>i.ItemId));
    }
    Check(all.Order().SequenceEqual(pendingById[r.Id]),"all remaining rewards delivered exactly once");
}
Console.WriteLine($"PASS consumable checks: {assertions}");
