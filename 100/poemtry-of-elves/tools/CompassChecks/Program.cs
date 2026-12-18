using FreshRoot;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var channels=Path.GetFullPath("channel_info_s100.etc");
if(!File.Exists(channels))throw new FileNotFoundException(channels);
var tmp=Directory.CreateTempSubdirectory("RaidChecks-").FullName;
Directory.SetCurrentDirectory(tmp);
Console.WriteLine("AUDIT "+tmp);
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var dir=tmp;
Directory.CreateDirectory(Path.Combine(dir,"state"));
var row=new CharRow(1,"account1",0,"hero1",100,0,JsonSerializer.Serialize(new{level=100,job=0,gold=1000000,inventory=new long[][]{[65,490016662,2]}}));
File.WriteAllText(Path.Combine(dir,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{row}}));
var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);var table=ChannelTable.Load(channels,log);
var game=new GameServer(cfg,db,log,table:table);
var ms=new MemoryStream();
var s=new GameSession{Authed=true,Account=row.AccountId,Phase="Town",Selected=db.FindCharacter(1),Stream=ms,GamePort=table.Endpoints.First(e=>e.Def.Group==108).Port,Town=126};
foreach(int count in new[]{1,2}){
 int off=(int)ms.Length;
 await (Task)typeof(GameServer).GetMethod("OpenGiftAsync",flags).Invoke(game,new object[]{ms,s,new byte[]{65,0,1,0,0,0,0,0},(ushort)160});
 var b=ms.ToArray();
 var items=JadeInventory.ReadCompasses(db.FindCharacter(1));
 if(items.Count!=count||CharStore.GetInventory(s.Selected).Where(x=>x.ItemId==490016662).Sum(x=>x.Count)!=2-count)throw new Exception("store");
 if(BitConverter.ToUInt16(b,off+1)!=13||b[off+16]!=48||BitConverter.ToUInt16(b,off+17)!=count)throw new Exception("bag");
 off+=BitConverter.ToInt32(b,off+3);
 var id=items.Single(x=>x.Slot==count-1).ItemId;
 if(id is not (490015177 or 490015182 or 490015187 or 490015192)||BitConverter.ToUInt16(b,off+1)!=160||BitConverter.ToUInt32(b,off+34)!=id||BitConverter.ToUInt32(b,off+38)!=1||BitConverter.ToUInt16(b,off+42)!=0)throw new Exception("result");
 Console.WriteLine($"PASS box {count} compass {id}");
}

var now=DateTimeOffset.UtcNow;
for(int i=1;i<=6;i++){
 var bought=db.BuyMiangShop(s.Selected,400001122,400000109,490016662,1,now)??throw new Exception("buy "+i);
 s.Selected=bought.Row;
 if(CharStore.GetGold(s.Selected)!=1000000-75000*i)throw new Exception("gold");
}
if(db.BuyMiangShop(s.Selected,400001122,400000109,490016662,1,now)!=null)throw new Exception("limit");
var saved=db.FindCharacter(1);
if(CharStore.GetGold(saved)!=550000 || CharStore.GetInventory(saved).Single(x=>x.ItemId==490016662).Count!=6)throw new Exception("limit mutation");
var counts=(byte[])typeof(CharStore).GetMethod("MiangPurchaseCounts",flags).Invoke(db,new object[]{saved,now});
if(counts.Length!=25 || BitConverter.ToUInt32(counts,13)!=490016662 || BitConverter.ToUInt32(counts,17)!=6)throw new Exception("counts");
if(db.BuyMiangShop(saved,400001122,400000109,490016662,1,now.AddDays(1))==null)throw new Exception("reset");
Console.WriteLine("PASS 6 purchases, seventh rejected without charge, 707 usage, daily reset");
