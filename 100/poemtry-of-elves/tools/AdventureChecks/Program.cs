#nullable disable
using FreshRoot;
using Npgsql;
using System.Reflection;
using System.Text;
using System.Text.Json;
using TestSupport;
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var asm=args.Length==0?null:Assembly.LoadFrom(args[0]);
using var testDb=new TestDatabase("adventure");
var path=testDb.Root;
var cfg=testDb.Cfg;
var log=testDb.Log;
var a=new CharRow(1,"alpha",1,"剑帝",100,11,"{\"level\":100,\"job\":11,\"grow_type\":36}");
var b=a with {Id=2,Name="Other",AccountId="beta"};
var c=a with {Id=3,Slot=2,Name="Low",StateJson="{\"level\":100,\"job\":11,\"grow_type\":20}"};
testDb.Seed(a,b,c);
var seedStore=testDb.Open();
seedStore.SetAdventureGroup("alpha","123456");
seedStore.SetAdventureGroup("beta","测试团");
GameServer Server()=>new GameServer(cfg,testDb.Open(),log);
var server=Server();
var session=new GameSession{Selected=a,Account="alpha",Phase="Town"};
var method=typeof(GameServer).GetMethod("AdventureResponse",BindingFlags.NonPublic|BindingFlags.Instance);
void Check(bool ok){if(!ok)throw new Exception("assertion");}
int count=0;
byte[] Call(ushort op,byte[] request,bool ok=true){
var (reply,profile)=((byte[],byte[]))method.Invoke(server,new object[]{session,op,request});
Check(reply[0]==(ok?1:0));
void Validate(string name,int id,byte[] buf,byte cls){
if(asm==null)return;
var error=asm.GetType("Serve100.Network.Contracts.Adventure"+name+"Contract").GetMethod("Validate").Invoke(null,new object[]{id,buf,cls,false});
if(error!=null)throw new Exception(error.ToString());
}
if(op!=1331)Validate(op==1395?"Profile":"Representative",op,reply,1);
if(profile!=null)Validate("Profile",1331,profile,0);
count++;
return op==1331?profile:reply;
}
Check(Call(1331,[])[18+68]==2);
Check(Call(1395,[1,0])[1]==1);
Call(1395,[2,0],false);Call(1395,[],false);
Check(Call(1468,[11,36]).Length==56);
Check(Call(1468,[11,35]).Length==2);
Call(1469,[1,2,0,0,0,11,36],false);Call(1469,[1,3,0,0,0,11,36],false);
Call(1469,[1,1,0,0,0,11,36]);
server=Server();
Check(Call(1331,[])[18+72]==11);
session.Selected=b;session.Account="beta";
Check(Call(1331,[])[18+72]==11);
session.Selected=a;session.Account="alpha";
Call(1470,[11,36]);Check(Call(1331,[])[18+72]==0);
session.Phase="Dungeon";Call(1469,[1,1,0,0,0,11,36],false);
Console.WriteLine($"PASS {count} requests");
session.Phase="Town";
var send=typeof(GameServer).GetMethod("SendAdventureAsync",BindingFlags.NonPublic|BindingFlags.Instance);
async Task WireTest(ushort op,byte[] request,ushort[] expected){
var ms=new MemoryStream();
await (Task)send.Invoke(server,new object[]{ms,session,op,request});
var bytes=ms.ToArray();
int offset=0;
foreach(var id in expected){
 Check(bytes[offset]==(id==1331?0:1)&&BitConverter.ToUInt16(bytes,offset+1)==id);
 int size=BitConverter.ToInt32(bytes,offset+3);
 Check(size>=17&&size<=bytes.Length-offset);
 offset+=size;
}
Check(offset==bytes.Length);
}
await WireTest(1331,[],[1331]);
await WireTest(1395,[1,0],[1395]);
await WireTest(1468,[11,36],[1468]);
await WireTest(1469,[1,1,0,0,0,11,36],[1469,1331]);
await WireTest(1470,[11,36],[1470,1331]);
Console.WriteLine("PASS five wire sequences");
var town=typeof(GameServer).GetMethod("AdventureEconomyAsync",BindingFlags.NonPublic|BindingFlags.Instance);
var range=CharStore.CategoryRange(10316361);
var full=Enumerable.Range(range.Start,range.End-range.Start+1).Select(i=>new[]{i,3030,1}).ToArray();
CharRow Init(int id,int level,bool packed=false)=>new CharRow(id,"alpha",id,"Test"+id,level,11,JsonSerializer.Serialize(new{level,job=11,gold=200000,grow_type=36,exp=CharStore.TotalExpForLevel(level),inventory=packed?full:Array.Empty<int[]>()}));
var main=Init(1,100);var low=Init(2,55);var packed=Init(3,100,true);
using(var conn=new NpgsqlConnection(cfg.ConnectionString)){conn.Open();using var del=new NpgsqlCommand("DELETE FROM settings; DELETE FROM characters",conn);del.ExecuteNonQuery();}
testDb.Seed(main,low,packed);
testDb.Open().SetAdventureGroup("alpha","123456");
server=Server();session.Selected=main;
string Snapshot(){
 using var c=new NpgsqlConnection(cfg.ConnectionString);c.Open();
 var sb=new StringBuilder();
 using(var q=new NpgsqlCommand("SELECT account_id,kind,encode(body,'hex') FROM settings ORDER BY account_id,kind",c)){using var r=q.ExecuteReader();while(r.Read())sb.Append(r.GetString(0)).Append(':').Append(r.GetInt32(1)).Append(':').Append(r.GetString(2)).Append(';');}
 using(var q=new NpgsqlCommand("SELECT id,state_json FROM characters ORDER BY id",c)){using var r=q.ExecuteReader();while(r.Read())sb.Append(r.GetInt32(0)).Append(':').Append(r.GetString(1)).Append(';');}
 return sb.ToString();
}
JsonElement Ledger(){
 using var c=new NpgsqlConnection(cfg.ConnectionString);c.Open();
 using var q=new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-18830",c);q.Parameters.AddWithValue("a","alpha");
 var bytes=(byte[]?)q.ExecuteScalar()??throw new Exception("ledger missing");
 return JsonDocument.Parse(Encoding.UTF8.GetString(bytes)).RootElement;
}
int checks=0,guide=-1,regionsSeen=0;
async Task<byte[]> Try(ushort op,byte[] request,bool ok=true,long award=0){
 var ms=new MemoryStream();var before=Snapshot();
 await (Task)town.Invoke(server,new object[]{ms,session,op,request,award,true});
 var buffer=ms.ToArray();byte[] ack=null;
 for(int i=0;i<buffer.Length;){
  int id=BitConverter.ToUInt16(buffer,i+1),size=BitConverter.ToInt32(buffer,i+3);
  if(size<16)throw new Exception();
  var payload=buffer[(i+16)..(i+size)];
  if(buffer[i]==1&&id==op)ack=payload;
  var type=id switch{1406 or 1343=>"AdventureShop",1800 or 1801 or 1805 or 1881 or 1882 or 1883=>"AradMercenary",1491=>"AdventureRuntime",1331=>"AdventureProfile",_=>null};
  if(type!=null&&asm!=null){
   var error=asm.GetType("Serve100.Network.Contracts."+type+"Contract").GetMethod("Validate").Invoke(null,new object[]{id,payload,buffer[i],false});
   if(error!=null)throw new Exception(error.ToString());
  }
  if(id==1883)guide=payload[8];
  if(id==1881){
    Check(payload.Length==140);
    for(int r=0;r<8;r++){
     int pos=20+15*r;
     Check(payload[pos]==r+1&&payload.Skip(pos+12).Take(3).Distinct().Count()==3);
    }
    regionsSeen++;
  }
  if(id==1337)Check(payload.Length==50&&BitConverter.ToInt64(payload,22)>0);
  i+=size;
 }
 if(op!=1337)Check(ack!=null&&ack[0]==(ok?1:0));else Check(buffer.Length>0);
 if(!ok)Check(before==Snapshot());
 checks++;return ack;
}
byte[] Buy(int item,int n=1)=>[3,..BitConverter.GetBytes(item),..BitConverter.GetBytes(n)];
await Try(1800,[0]);Check(guide==0&&regionsSeen==1);await Try(1800,[1],false);
Check(BitConverter.ToInt32(await Try(1805,[]),1)==100);
session.Selected=packed;await Try(1406,Buy(10316361),false);
session.Selected=main;
await Try(1406,Buy(10316361,int.MaxValue),false);
await Try(1406,Buy(1),false);
await Try(1406,Buy(10316361));
Check(CharStore.GetInventory(session.Selected).Any(x=>x.ItemId==10316361&&x.Count==1));
await Try(1406,Buy(10316361),false);
await Try(1801,[0,0,0,0]);Check(guide==1);await Try(1801,[0,0,0,0],false);
await Try(1801,[1,0,0,0]);await Try(1801,[1,0,0,0],false);
await Try(1801,[2,0,0,0]);Check(CharStore.GetGold(session.Selected)==100000);
await Try(1801,[2,0,0,0],false);
server=Server();
Check(BitConverter.ToInt32(await Try(1805,[]),1)==0);
Check(guide==1);
guide=-1;await Try(1800,[0]);Check(guide==1&&regionsSeen>=3);
Console.WriteLine("PASS guide first use, summon, reload, tab reopen and eight region attribute triples");
await Try(1801,[2,0,0,0],false);
await Try(1337,[],true,15000000);
Check(Ledger().GetProperty("Experience").GetInt64()==4500000&&Ledger().GetProperty("Points")[0].GetInt32()==1);
await Try(1491,[],false);
session.Selected=low;await Try(1491,[]);
Check(CharStore.GetExp(session.Selected)==CharStore.GetExp(low)+1000000);
await Try(1491,[],false);
await Try(1337,[],true,2000000000);
Check(Ledger().GetProperty("Level").GetInt32()==2);
await Try(1406,[0,..BitConverter.GetBytes(10304122),1,0,0,0]);
Console.WriteLine($"PASS {checks} economy tests");
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
CharStore Store()=> (CharStore)typeof(GameServer).GetField("_store",flags).GetValue(server);
var action=typeof(CharStore).GetMethod("ConquestAction",flags);
var t=new DateTimeOffset(2020,12,18,7,0,0,TimeSpan.FromHours(8));
byte[] Req(int id,params int[] actors){
 var req=new byte[104];req[0]=(byte)(id>=30008?2:1);BitConverter.GetBytes(id).CopyTo(req,4);
 for(int i=0;i<actors.Length;i++){
 if(actors[i]<0){BitConverter.GetBytes(-actors[i]).CopyTo(req,8+i*12);continue;}
 if(actors[i]==0)continue;
 req[12+i*12]=1;BitConverter.GetBytes(actors[i]).CopyTo(req,16+i*12);}
 return req;
}
int ops=0;
byte[] Act(ushort op,byte[] req,bool ok=true,int who=1,int advance=0){
 var before=Snapshot();
 var res=(System.Runtime.CompilerServices.ITuple)action.Invoke(Store(),new object[]{Store().FindCharacter(who),op,req,t});
 if((res[0]!=null)!=ok)throw new Exception($"op {op} at {ops}");
 ops++;
 if(!ok){Check(before==Snapshot());return null;}
 return (byte[])res[1].GetType().GetMethod("Snapshot",flags).Invoke(res[1],new object[]{t.AddHours(advance).ToUnixTimeSeconds()});
}
var first=Req(30001,1);var key=first[..8];
Act(1833,key,false);Act(1833,Req(30015,1),false);Act(1833,Req(30003,1),false);
Act(1833,Req(30001,99),false);Act(1833,Req(30001,1,1),false);
Act(1833,Req(30001),false);Act(1833,Req(30001,1,0,0,0,2),false);
var snap=Act(1833,first);Check(snap.Length==8020&&snap[80]==1);
Act(1833,Req(30008,1),false);Act(1833,Req(30002,-1));Act(1833,Req(30009,-1),false);
Act(1835,key,false);var inv=CharStore.GetInventory(Store().FindCharacter(1));
Check(Act(1834,key)[80]==0);Check(inv.SequenceEqual(CharStore.GetInventory(Store().FindCharacter(1))));
Act(1834,key,false);Act(1834,Req(30002)[..8]);
for(int j=0;j<3;j++){
 for(int k=0;k<2;k++){
 int stage=30001+j*2+k;
 var ready=Act(1833,Req(stage,k+1),advance:12);
 Check(ready[80+(stage-30001)*200]==2);
 }
 if(j==0)server=Server();
 t=t.AddHours(12);
 if(j==0){Act(1834,key,false);Act(1835,key,false,3);}
 for(int k=0;k<2;k++){
 var q=Req(30001+j*2+k)[..8];
 Act(1835,q);Act(1835,q,false);
 }
}
Check(CharStore.GetInventory(Store().FindCharacter(1)).Any(x=>x.ItemId==10318825&&x.Count==2));
Act(1833,first,false);Act(1833,Req(30007,1),false);Act(1833,Req(30007,1,0,0,0,2));
t=t.AddHours(12);Act(1835,Req(30007)[..8],false);t=t.AddHours(12);Act(1835,Req(30007)[..8]);
Act(1833,Req(30008,1));t=t.AddDays(7);Act(1835,Req(30008)[..8]);Act(1833,Req(30003,2),false);
session.Selected=Store().FindCharacter(1);session.Authed=true;
((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(server))[1]=session;
async Task WireCon(ushort op,byte[] body,bool ok){
 var ms=new MemoryStream();
 await (Task)typeof(GameServer).GetMethod("HandleConquestAsync",flags).Invoke(server,new object[]{ms,session,op,body});
 var buf=ms.ToArray();
 int p=0;
 if(ok){Check(BitConverter.ToUInt16(buf,1)==1969&&BitConverter.ToInt32(buf,3)==8036);p=8036;}
 Check(BitConverter.ToUInt16(buf,p+1)==op&&buf[p+16]==(ok?1:0));
}
await WireCon(1833,first,true);await WireCon(1835,key,false);await WireCon(1834,key,true);
Console.WriteLine($"PASS {ops} conquest operations + 3 wire");
t=DateTimeOffset.UtcNow.AddHours(-13);
Act(1833,Req(30009,1));
session.Selected=Store().FindCharacter(1);
await WireCon(1835,Req(30009)[..8],true);
await WireCon(1835,Req(30009)[..8],false);
Check(CharStore.GetInventory(session.Selected).Any(x=>x.ItemId==10321117&&x.Count==2));
Console.WriteLine("PASS claim wire and replay");

var dayMethod=typeof(GameServer).Assembly.GetType("FreshRoot.AdventureLedger")!.GetMethod("Day",BindingFlags.Static|BindingFlags.NonPublic)!;
int Day(DateTimeOffset date)=>(int)dayMethod.Invoke(null,new object[]{date})!;
byte[] Regions(int day)=>(byte[])typeof(GameServer).GetMethod("AdventureRegions",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,new object[]{day})!;
var tick=new DateTimeOffset(2026,12,18,6,0,0,TimeSpan.FromHours(8));
Check(Day(tick)==Day(tick.AddTicks(-1))+1&&Day(tick)==Day(tick.AddHours(23)));
var ids=new HashSet<byte>();
for(int day=Day(tick);day<Day(tick)+60;day++){
 var packet=Regions(day);
 Check(packet.SequenceEqual(Regions(day))&&!packet.SequenceEqual(Regions(day+1)));
 for(int i=0;i<8;i++){
  var attrs=packet.Skip(32+15*i).Take(3).ToArray();
  Check(attrs.Distinct().Count()==3&&attrs.All(x=>x>=1&&x<=23));
  ids.UnionWith(attrs);
 }
}
Check(ids.Count==23);
Console.WriteLine("PASS 06:00 reset, stable daily draws, 480 regional rows and all 23 IDs");
