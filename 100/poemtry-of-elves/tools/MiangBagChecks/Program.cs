using FreshRoot;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var channels=Path.GetFullPath("channel_info_s100.etc");
var dir=Directory.CreateTempSubdirectory("MiangBag-").FullName;
Directory.SetCurrentDirectory(dir);
Directory.CreateDirectory("state");
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
var state=JsonSerializer.Serialize(new{gold=20000000,inventory=new long[][]{[121,490015886,9000],[122,490015887,9000]}});
const int real=400410171,jade=400410000,ticket=490015182,drop=490016005;
foreach(int start in new[]{0,100})
 for(int i=0;i<7;i++){
  int id=start==0?real:jade;
  var raw=JadeInventory.Create(id);
  raw[13]=0;
  state=JadeInventory.Add(state,start+i,id,raw);
 }
for(int i=0;i<7;i++){
 int id=i==0?drop:ticket;
 state=JadeInventory.AddCompass(state,i,id,JadeInventory.CreateCompass(id));
}
var row=new CharRow(1,"bag",0,"bag",100,11,state);
File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=new[]{row}}));
var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);
var game=new GameServer(cfg,db,log,table:ChannelTable.Load(channels,log));
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
var ms=new MemoryStream();
var s=online[1]=new GameSession{Authed=true,Account=row.AccountId,Phase="Town",Selected=db.FindCharacter(1),Stream=ms,GamePort=20010,Town=126};
async Task<byte[]> Op(ushort op,byte[] body){
 ms.SetLength(0);
 await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags).Invoke(game,new object[]{ms,s,"fixture",op,body});
 var b=ms.ToArray();
 for(int i=0;i<b.Length;i+=ToInt32(b,i+3))
  if(b[i]==1 && ToUInt16(b,i+1)==op)return b[(i+16)..(i+ToInt32(b,i+3))];
 throw new Exception($"no ack {op}");
}
void Check(bool ok,string label){if(!ok)throw new Exception(label);}
List<JadeItem> Bag(int list)=>list==48?JadeInventory.ReadCompasses(db.FindCharacter(1)):JadeInventory.Read(db.FindCharacter(1));
JadeItem Item(int list,int slot)=>Bag(list).Single(i=>i.Slot==slot);
byte[] Move(byte list,int from,int id,int to,int other=0)=>[list,..GetBytes((ushort)from),..GetBytes(id),..GetBytes(0),list,..GetBytes((ushort)to),..GetBytes(other),..GetBytes(0),..GetBytes(-1),0,0];
byte[] Sort(byte list)=>[6,0,0,0,16,list,24,0,32,0];
var original=Item(48,0).Raw;
s.Phase="Dungeon";s.SettlementPublished=true;
foreach(int slot in new[]{40,52}){
 var request=Convert.FromHexString(slot==40?"3028000000000000000000300000050D351D00000000FFFFFFFF0000":"3034000000000000000000300000050D351D00000000FFFFFFFF0000");
 var ack=await Op(19,request);
 Check(ack[0]==1 && ToUInt16(ack,2)==0 && ToUInt16(ack,9)==slot && Item(48,slot).Raw[2..].SequenceEqual(original[2..]),"drag from clear screen");
 Check((await Op(19,request))[0]==0,"stale replay");
 Check((await Op(19,Move(48,slot,drop,0)))[0]==1,"return");
}
s.Phase="Town";s.SettlementPublished=false;
Check((await Op(19,Move(48,0,drop,1,ticket)))[0]==1 && Item(48,1).ItemId==drop && Item(48,0).ItemId==ticket,"swap");
Check((await Op(19,Move(48,1,drop,0,ticket)))[0]==1,"swap back");
s.MiangPlacedSlot=1;
Check((await Op(19,Move(48,1,ticket,91)))[0]==0 && (await Op(20,Sort(48)))[0]==0,"placed lock");
s.MiangPlacedSlot=-1;
Console.WriteLine("PASS ending screen C19 40/52, stale, swap, placed");
byte[] Native(params int[] fields)=>[..Enumerable.Repeat((byte)0x55,13),..fields.SelectMany(i=>GetBytes(i))];
async Task Craft(ushort op,byte[] body,bool ok=true){
 var before=db.FindCharacter(1).StateJson;
 var ack=await Op(op,body);
 Check(ack.Length==9 && (ToUInt32(ack,1)==0)==ok && (before!=db.FindCharacter(1).StateJson)==ok,"craft "+op+" "+ok);
}
foreach(var (slot,id,worn,mat) in new[]{(0,real,200,122),(100,jade,201,121)}){
 Check((await Op(19,Move(47,worn,0,slot,id)))[0]==1 && Item(47,worn).ItemId==id,"wear");
 Check((await Op(19,Move(47,worn,id,slot)))[0]==1,"unwear");
 await Craft(1784,Native(slot,id,mat));
 Check(Item(47,slot).Raw[13]==1,"seal");
 await Craft(1784,Native(slot,id,mat),false);
 byte[] Compound(int material)=>[..new byte[13],0,..Native(slot+1,id,slot+2,id,material)[13..]];
 await Craft(1783,Compound(99),false);
 await Craft(1783,Compound(mat));
 Check(Bag(47).All(i=>JadeInventory.CanOccupy(i.ItemId,i.Slot)),"result page");
 await Craft(1823,Native(5,ticket,slot+3));
 Check(Bag(47).All(i=>i.Slot!=slot+3),"fusion source");
}
await Craft(1822,Native(1,ticket,2,ticket,3,ticket,3,ticket),false);
await Craft(1822,Native(1,ticket,2,ticket,3,ticket,4,ticket));
Check(Bag(48).Count==4,"compass compound");
Console.WriteLine("PASS C1783 C1784 C1822 C1823 both jade pages");
byte[] disjoint=[47,255,255,..GetBytes(400001144),2,4,0,104,0];
Check((await Op(26,disjoint))[0]==1 && Bag(47).All(i=>i.Slot!=4 && i.Slot!=104),"disassemble");
Check((await Op(26,disjoint))[0]==0,"disassemble replay");
foreach(byte list in new byte[]{47,48}){
 string[] Raw()=>Bag(list).Select(i=>Convert.ToHexString(i.Raw[2..])).Order().ToArray();
 var before=Raw();
 Check((await Op(20,Sort(list)))[0]==1 && before.SequenceEqual(Raw()) && Bag(list).All(i=>ToUInt16(i.Raw)==i.Slot),"sort");
}
Console.WriteLine("PASS batch disassembly, replay, sorting and raw attributes");
