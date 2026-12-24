using FreshRoot;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Reflection;
using static System.BitConverter;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var channel=Path.GetFullPath("channel_info_s100.etc");
var root=Directory.CreateTempSubdirectory("CapsuleMail-").FullName;
Directory.SetCurrentDirectory(root);Directory.CreateDirectory("state");
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);
const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
var rows=Enumerable.Range(1,3).Select(i=>new CharRow(i,i==3?"other":"hero",i-1,"unit"+i,100,0,CharStore.NewState(0,100,49))).ToArray();
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=rows,NextCharId=4,AdventureGroups=new{hero="one",other="two"}}));
var store=new CharStore(cfg,log,root);
if(store.PostgresUp)throw new Exception();
var game=new GameServer(cfg,store,log,table:ChannelTable.Load(channel,log));
var auction=typeof(GameServer).GetField("_auctionState",flags);
var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
object Letter(int id,params long[] numbers)=>new{Id=id,ToCharId=1,ToAccount="hero",CreatedAt=now,ExpiresAt=now+86400,
 Items=numbers.Select(n=>new {ItemId=n>0?10317080:3033,Count=Math.Abs(n)})};
var seed=JsonSerializer.Serialize(new{Mails=new[]{Letter(701,5,7,-2),Letter(702,3),Letter(703,9985),Letter(704,1)}});
void ResetMail()=>auction.SetValue(game,JsonSerializer.Deserialize(seed,auction.FieldType));
ResetMail();
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
GameSession Login(int id){
 var r=store.FindCharacter(id);
 return online[id]=new(){Account=r.AccountId,Selected=r,Roster=[r],Stream=new MemoryStream(),Phase="Town",Authed=true,Town=38,Area=1,GamePort=20012};
}
var actor=Login(1);var peer=Login(2);var other=Login(3);
int Balance(CharStore db,string account="hero")=>JsonSerializer.SerializeToNode(typeof(CharStore).GetMethod("AdventureSnapshot",flags).Invoke(db,[account]))["Capsules"].GetValue<int>();
int count=0;
void Check(bool ok,string n){if(!ok)throw new Exception("FAILED "+n);count++;}
int? Last(GameSession p,ushort op){
 var bytes=((MemoryStream)p.Stream).ToArray();int? last=null;
 for(int i=0;i<bytes.Length;i+=ToInt32(bytes,i+3))if(ToUInt16(bytes,i+1)==op)last=ToInt32(bytes,i+16+(op==95?1:0));
 return last;
}
async Task Take(GameSession who,ulong id,int n,int balance){
 who.Stream.SetLength(0);who.Stream.Position=0;
 await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags).Invoke(game,[who.Stream,who,"mail", (ushort)95,new byte[]{1,0,0,0}.Concat(GetBytes(id)).ToArray()]);
 Check(Last(who,95)==n,"ack "+id);
 Check(Balance(store)==balance,"balance "+id);
 Check(CharStore.GetInventory(store.FindCharacter(1)).All(i=>i.ItemId!=10317080),"bag");
}
await Take(other,701,0,0);await Take(actor,701001,1,5);
Check(Last(actor,1883)==5&&Last(peer,1883)==5&&Last(other,1883)==null,"peer refresh");
await Take(actor,701001,0,5);await Take(actor,701,1,12);
Check(CharStore.GetInventory(store.FindCharacter(1)).Single(i=>i.ItemId==3033).Count==2,"normal attachment");
await Take(actor,701,0,12);await Take(actor,702,1,15);
Check(Balance(new CharStore(cfg,log,root))==15,"restart");
ResetMail();
await Take(actor,702001,1,15);
await Take(actor,703,1,10000);await Take(actor,704,0,10000);
Check(!JsonNode.Parse(File.ReadAllText("state/mails.json")).AsArray().Single(m=>m["Id"].GetValue<ulong>()==704)["Items"][0]["Claimed"].GetValue<bool>(),"over capacity");
Check(Balance(store,"other")==0,"other account");
CharRow Recover(CharRow row)=>(CharRow)typeof(CharStore).GetMethod("RecoverTrainingCapsules",flags).Invoke(store,[row]);
var legacy=store.AddInventoryItem("other",3,10317080,4);
var fresh=store.AddInventoryItem("other",3,3033,5).Row;
Check(Recover(legacy.Row)==null && Balance(store,"other")==0,"stale conversion");
var converted=Recover(fresh);
Check(converted!=null&&Balance(store,"other")==4,"legacy conversion");
Check(CharStore.GetInventory(converted).All(t=>t.ItemId!=10317080)&&CharStore.GetInventory(converted).Single(t=>t.ItemId==3033).Count==5,"selectivity");
Check(Recover(converted)==null && Balance(new CharStore(cfg,log,root),"other")==4,"conversion reload");
var more=store.AddInventoryItem("other",3,10317080,9999);
var limited=Recover(more.Row);
Check(limited!=null&&Balance(store,"other")==10000 && CharStore.GetInventory(limited).Single(t=>t.ItemId==10317080).Count==3,"partial legacy");
Check(Recover(limited)==null&&Balance(store,"other")==10000,"full conversion");
Console.WriteLine($"PASS {count} checks, whole and individual claims, mixed mail, replay, reload, capacity and peers");
