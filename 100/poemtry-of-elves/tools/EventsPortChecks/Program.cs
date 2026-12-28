using FreshRoot;
using Npgsql;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;

try
{
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
string channel=Path.GetFullPath("channel_info.etc");
using var pg=args.Contains("--postgres")?new TestSupport.TestDatabase("events"):null;
string root=pg?.Root??Directory.CreateTempSubdirectory("freshroot-events-").FullName;
Directory.SetCurrentDirectory(root);
Directory.CreateDirectory("state");
var now=DateTimeOffset.UtcNow;
int day=(int)((now.ToUnixTimeSeconds()+7200)/86400),week=day/7;
int tests=0;
void Check(bool ok,string why)
{
    if(!ok)throw new InvalidOperationException("Failed: "+why);
    tests++;
}
var flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
object Get(object instance,string name)=>instance.GetType().GetField(name,flags).GetValue(instance);
void Set(object instance,string name,object value)=>instance.GetType().GetField(name,flags).SetValue(instance,value);
object Invoke(object instance,string name,params object[] args)=>instance.GetType().GetMethod(name,flags).Invoke(instance,args);
string Account(int id)=>"ac"+id;
CharRow Row(int id)
{
    int owner=id==25?1:id;
    var state=JsonNode.Parse(CharStore.NewState(3,100,51));
    state["dungeon_counts_day"]=CharStore.DungeonCountsDay(now);
    state["dungeon_counts_week"]=CharStore.DungeonCountsWeek(now);
    state["oculus_daily"]=1;
    state["oculus_reward_weekly"]=2;
    state["blackcrow_daily_522"]=1;
    state["legacy"]="keep";
    return new CharRow(id,Account(owner),id==25?1:0,"unit"+id,100,3,state.ToJsonString());
}
string Save(object entry)=>JsonSerializer.Serialize(entry);
var rows=Enumerable.Range(1,25).Select(Row).ToList();
var groups=Enumerable.Range(1,24).ToDictionary(Account,i=>"Group"+i);
var ledgers=new Dictionary<string,string>
{
    [Account(1)]=Save(new
    {
        Attendance2208=new{StartedWeek=week-3,Week=week,Completed=1,Clears=20},
        Flower2370=new{Day=day,Days=7},
        Points=new[]{0,0,0,9999}
    }),
    [Account(22)]=Save(new
    {
        Attendance2208=new{StartedWeek=week-6,Week=week,Completed=6},
        Flower2370=new{Day=day,Days=32},
        Points=new[]{0,0,0,9998},Capsules=2,
        Hires=new[]{new {Id=1,Grade=2,Job=3,Grow=3}}
    })
};
var cfg=pg?.Cfg??new AppConfig();
if(pg==null)
{
    File.WriteAllText("state/store.json",JsonSerializer.Serialize(new {Characters=rows,AdventureGroups=groups,AdventureLedgers=ledgers}));
    cfg.Database.Host="127.0.0.1";
    cfg.Database.Port=1;
}
else
{
    pg.Seed(rows.ToArray());
    using var sql=new NpgsqlConnection(cfg.ConnectionString);
    sql.Open();
    void Seed(string account,int kind,byte[] value)
    {
        using var command=new NpgsqlCommand("INSERT INTO settings(account_id,kind,body) VALUES (@a,@k,@b)",sql);
        command.Parameters.AddWithValue("a",account);
        command.Parameters.AddWithValue("k",kind);
        command.Parameters.AddWithValue("b",value);
        command.ExecuteNonQuery();
    }
    foreach(var (account,raw) in ledgers)Seed(account,-18830,Encoding.UTF8.GetBytes(raw));
    foreach(var (account,group) in groups)Seed(account,1,Encoding.GetEncoding(54936).GetBytes(group));
}
var log=pg?.Log??new FileLog(root);
var db=new CharStore(cfg,log,root);
Check(db.PostgresUp==(pg!=null),"isolated store");
var server=new GameServer(cfg,db,log,table:ChannelTable.Load(channel,log),handoff:new ChannelHandoff(log));
var online=(ConcurrentDictionary<int,GameSession>)Get(server,"_online");
GameSession Session(int id,bool register=true)
{
    var row=db.FindCharacter(id);
    var s=new GameSession{Selected=row,Account=row.AccountId,Stream=new MemoryStream(),Authed=true,Phase="Town",
        RemoteAddress="127.0.0.1",Mac="001122334455",GamePort=20012};
    if(register)online[id]=s;
    return s;
}
byte[] Frame(GameSession s,int op,byte kind=0)
{
    byte[] bytes=((MemoryStream)s.Stream).ToArray();
    byte[] result=[];
    for(int p=0;p<bytes.Length;)
    {
        int size=ToInt32(bytes,p+3);
        if(size<16 || size>bytes.Length-p)throw new InvalidDataException("Invalid frame size");
        if(bytes[p]==kind && ToUInt16(bytes,p+1)==op)result=bytes[(p+16)..(p+size)];
        p+=size;
    }
    return result;
}
async Task Op(GameSession s,ushort op,byte[] payload)
{
    var stream=(MemoryStream)s.Stream;
    stream.SetLength(0);
    await (Task)Invoke(server,"DispatchAsync",stream,s,"127.0.0.1:3000",op,payload);
}
bool Accepted(GameSession s,int op)=>Frame(s,op,1) is [1,..];
JsonNode Ledger(int id)=>JsonNode.Parse((string)Invoke(db,"AdventureRead",Account(id)));
JsonArray Mails()=>JsonNode.Parse(File.ReadAllText("state/mails.json")).AsArray();
int Quantity(int item)=>Mails().SelectMany(m=>m["Items"].AsArray()).Where(i=>i["ItemId"].GetValue<int>()==item).Sum(i=>i["Count"].GetValue<int>());
var control=server.Activities;
void Toggle(bool enabled,params ushort[] ids)
{
    var snapshot=control.Read();
    control.Update(snapshot.Revision,true,snapshot.Events.Where(e=>ids.Contains(e.Id)).Select(e=>e with {Enabled=enabled}).ToArray());
}
var player=Session(1);
Check(!control.Active(2208) && !control.Active(2370),"no default activation");
await Op(player,1107,new byte[13]);
Check(!Accepted(player,1107) && !File.Exists("state/mails.json"),"closed claim");
control.Update(control.Read().Revision,true,[new ActivityControl.Entry(802,"阿拉德探险记",true)]);
Toggle(true,2208,2370,802,2520);
var visibility=control.VisibilityPacket();
int tail=2+15*ToUInt16(visibility,0);
Check(visibility[tail]==4 && visibility.Length==tail+1+4*50,"N108 contains 802,2370,2519 and 2520");
int flower=Enumerable.Range(0,4).Select(i=>tail+1+i*50).Single(offset=>ToUInt16(visibility,offset)==2370);
Check(ToUInt16(visibility,flower)==2370 && ToInt32(visibility,flower+2)==2,"2370 double");
var date=DateTime.UnixEpoch.AddDays(day);
for(int i=0;i<10;i++)
{
    while(date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))date=date.AddDays(1);
    Check(ToInt32(visibility,flower+6+4*i)==date.Month*100+date.Day,"N108 weekend");
    date=date.AddDays(1);
}
Check(!control.Active(2615) && !control.Active(2107),"independent visibility");
await Op(player,0,[]);
Check(Frame(player,108).Length>0 && Frame(player,1084).Length==459 && Frame(player,1198).Length==37,"GM event activation live N108");
await Op(player,0,[]);
Check(Frame(player,108).Length==0 && Frame(player,1084).Length==0,"no repeated idle publication");
Set(player,"AttendanceShown",(1,day-1,true,true,true,(long)int.MaxValue));
Set(player,"PassCommunityRefresh",(1,(long)day-1,Environment.TickCount64));
await Op(player,0,[]);
Check(Frame(player,108).Length>0 && Frame(player,1863).Length==8 && Frame(player,1198).Length==37 &&
      Get(player,"PassCommunityRefresh")==null,"06:00 rollover updates weekend and pass without relog");
foreach(int id in new[]{426,802,2107,2520})
    Check(!await (Task<bool>)Invoke(server,"RouteAttendanceAsync",player.Stream,player,(ushort)681,GetBytes(id)),"C681 unrelated event "+id);
var clean=Session(21);
clean.Phase="Dungeon";
clean.DungeonId=100000177;
clean.DungeonEnteredAt=now.AddMinutes(-5);
clean.MapId=100000383;
await Op(clean,46,new byte[12]);
Check(!clean.SettlementPublished && Frame(clean,1084).Length==0,"unconfirmed C46 rejected");
clean.SettlementStarted=true;
await Op(clean,46,new byte[12]);
Check(clean.SettlementPublished && ToInt32(Frame(clean,1084),436)==1 && ToInt32(Frame(clean,1198),21)==1,
    "first C46 counts both while 2615 is closed");
await Op(clean,46,new byte[12]);
Check(Ledger(21)["Attendance2208"]["Clears"].GetValue<int>()==1 &&
    Ledger(21)["Flower2370"]["Clears"].GetValue<int>()==1,"C46 replay");
online.TryRemove(21,out _);
var attendanceType=typeof(CharStore).Assembly.GetType("FreshRoot.AttendanceAction");
object Attend(GameSession s,string action,DateTimeOffset clock,int index=-1)
{
    object[] args=[s,Enum.Parse(attendanceType,action),clock,true,true,null,index];
    var data=Invoke(db,"RecordAttendance",args);
    if(data!=null)s.Selected=(CharRow)args[5];
    return data;
}
player.Phase="Dungeon";
player.SettlementStarted=true;
player.SettlementPublished=true;
player.DungeonEnteredAt=now.AddMinutes(-30);
player.DungeonId=0;
Check(Attend(player,"Clear",now)==null,"invalid dungeon");
player.DungeonId=100000177;
for(int i=0;i<4;i++)
{
    player.DungeonEnteredAt=player.DungeonEnteredAt.AddMinutes(1);
    Check(Attend(player,"Clear",now)!=null && Attend(player,"Clear",now)==null,"clear credited once");
}
player.Phase="Town";
player.SettlementStarted=player.SettlementPublished=false;
player.DungeonId=0;
Set(player,"EpicSequence",(ushort)201);
await Op(player,1107,new byte[13]);
Check(Accepted(player,1107) && Quantity(490022653)==1,"normal week");
var n1084=Frame(player,1084);
Check(n1084.Length==459 && ToInt32(n1084,4)==2 && n1084[456]==1 && n1084[457]==1 && ToInt32(n1084,436)==20,"bonus view");
await Op(player,1107,new byte[13]);
Check(!Accepted(player,1107) && Mails().Count==1,"replayed request cannot spend bonus");
Set(player,"EpicSequence",(ushort)202);
await Op(player,1107,new byte[13]);
Check(Accepted(player,1107) && Quantity(490022654)==1 && Frame(player,1084)[458]==1,"make-up week");
await Op(player,681,[..GetBytes(2208),..new byte[11],1]);
Check(Mails().Count==2,"reject nonzero reserved data");
await Op(player,681,[..GetBytes(2208),..new byte[12]]);
Check(Quantity(490022662)==1 && ToInt32(Frame(player,1084),8)==8,"3-week bonus mask");
await Op(player,681,[..GetBytes(2370)]);
int steps=DateTime.UnixEpoch.AddDays(day).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 2 : 1;
var n1198=Frame(player,1198);
Check(n1198.Length==37 && ToInt32(n1198,5)==7+steps && ToInt32(n1198,9)==1 && ToInt32(n1198,29)==0,"N1198 day claim");
await Op(player,1288,[..new byte[13],..GetBytes(0)]);
Check(Accepted(player,1288) && Quantity(490025787)==1 && ToInt32(Frame(player,1198),9)==2,"flower 8 days");
var second=Session(25);
await Op(second,1288,new byte[17]);
await Op(second,681,GetBytes(2370));
await Op(second,681,[..GetBytes(2208),..new byte[12]]);
Check(Mails().Count==4+steps && !player.Selected.StateJson.Contains("pending_week_raid"),"account shares claims");
Check(JsonNode.Parse(player.Selected.StateJson)["legacy"].GetValue<string>()=="keep","character state preserved");
var veteran=Session(22);
await Op(veteran,681,[..GetBytes(2208),..new byte[12]]);
Check(Quantity(490022661)==2 && Quantity(490022662)==2,"6 week x2 and 3 week x1 together");
for(int i=0;i<4;i++)
{
    byte[] body=[..new byte[13],..GetBytes(i)];
    await Op(veteran,1288,body);
    Check(Accepted(veteran,1288) && Frame(veteran,1288,1)[5]==i,"milestone "+i);
    await Op(veteran,1288,body);
    Check(!Accepted(veteran,1288),"double milestone "+i);
}
var clocked=Session(23);
DateTimeOffset saturday=new(DateTime.UnixEpoch.AddDays(day+7).AddHours(6).Ticks,TimeSpan.FromHours(8));
while(saturday.DayOfWeek!=DayOfWeek.Saturday)saturday=saturday.AddDays(1);
clocked.SettlementStarted=clocked.SettlementPublished=true;
clocked.DungeonId=100000177;
for(int i=0;i<2;i++)
{
    clocked.DungeonEnteredAt=saturday.AddMinutes(-5+i);
    Check(Attend(clocked,"Clear",saturday)!=null,"mock Saturday clear");
}
Check(Attend(clocked,"Flower",saturday)!=null && Ledger(23)["Flower2370"]["Days"].GetValue<int>()==2,"weekend double credit");
Check(Attend(clocked,"Flower",saturday)==null,"no repeat daily");
Attend(clocked,"View",saturday.AddDays(1).AddSeconds(-1));
Check(Ledger(23)["Flower2370"]["Claimed"].GetValue<bool>(),"05:59 still prior day");
Attend(clocked,"View",saturday.AddDays(1));
Check(!Ledger(23)["Flower2370"]["Claimed"].GetValue<bool>() && Ledger(23)["Flower2370"]["Clears"].GetValue<int>()==0,"06:00 daily reset");
Check(Attend(clocked,"View",saturday)==null,"reject clock rollback");
var beforeMail=Mails().Count;
Directory.CreateDirectory("state/mails.json.tmp");
await (Task)Invoke(server,"DeliverFourthMailAsync",clocked);
Check(Mails().Count==beforeMail && db.FindCharacter(23).StateJson.Contains("pending_week_raid"),"blocked mailbox leaves durable queue");
Directory.Delete("state/mails.json.tmp");
clocked.Selected=db.FindCharacter(23);
await (Task)Invoke(server,"DeliverFourthMailAsync",clocked);
await (Task)Invoke(server,"DeliverFourthMailAsync",clocked);
Check(Mails().Count==beforeMail+2,"persisted pending mail delivered once");
online.TryRemove(23,out _);
Toggle(false,2208,2370,802);
await Op(player,0,[]);
Check(Frame(player,108).Length>0 && Frame(player,1084).Length==0 && Frame(player,1198).Length==0,"disable hides event panels while online");
Console.WriteLine("PASS attendance, activity switches, clock, mailbox, replay and layouts");

Check(db.PostgresUp==(pg!=null),"storage mode retained");
Console.WriteLine($"PASS {tests} checks ({(pg==null?"file":"PostgreSQL")})");
Directory.SetCurrentDirectory(Path.GetDirectoryName(channel));
if(pg==null)Directory.Delete(root,true);
}
catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
