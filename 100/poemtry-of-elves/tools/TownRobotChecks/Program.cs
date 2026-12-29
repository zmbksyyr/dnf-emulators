using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using static System.BitConverter;

try
{
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var root=Directory.CreateTempSubdirectory("Fresh-TownRobot-").FullName;
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var log=new FileLog(root);
Directory.CreateDirectory(Path.Combine(root,"state"));
var state=Path.Combine(root,"state","store.json");
CharRow Row(int id)=>new(id,"sim"+id,0,"玩家"+id,100,3,CharStore.NewState(3,100,51));
File.WriteAllText(state,JsonSerializer.Serialize(new{Characters=new[]{Row(1),Row(2),Row(60000)}}));
var store=new CharStore(cfg,log,root);
var table=ChannelTable.Load(Path.GetFullPath("channel_info.etc"),log);
var server=new GameServer(cfg,store,log,table:table);
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(server);
object Invoke(string method,params object[] values)=>typeof(GameServer).GetMethod(method,flags).Invoke(server,values);
Task Call(string method,params object[] values)=>(Task)Invoke(method,values);
Task Sync(GameSession s,ushort op=36)=>Call("SyncTownPresenceAsync",s,op,Array.Empty<byte>(),false);
int total=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);++total;}
var before=File.ReadAllBytes(state);
GameSession Player(int id)=>new(){Authed=true,Selected=Row(id),Account="sim"+id,Stream=new MemoryStream(),
    Phase="Town",GamePort=table.Endpoints.First(e=>e.Def.Type==22).Port,Town=38,Area=0,X=780,Y=244,Dir=5,BackpackInitSent=true};
List<(ushort Op,byte[] Data)> Drain(GameSession s)
{
    var sink=(MemoryStream)s.Stream;var bytes=sink.ToArray();sink.SetLength(0);sink.Position=0;
    var frames=new List<(ushort,byte[])>();
    for(int i=0;i<bytes.Length;)
    {
        int len=ToInt32(bytes,i+3);Check(len>=16 && i+len<=bytes.Length,"bad frame");
        frames.Add((ToUInt16(bytes,i+1),bytes[(i+16)..(i+len)]));i+=len;
    }
    return frames;
}
var a=Player(1);var b=Player(2);online[1]=a;
await Sync(a);
Check(Drain(a).Count==0,"missing file defaults off");
var configFile=Path.Combine(root,"town-robots.json");
var config=new {
    Enabled=true, AllowFollow=true, ShoutSeconds=120,
    Names=Enumerable.Range(1,32).Select(i=>"路人"+i).ToArray(), Messages=new[]{"欢迎！"},
    Zones=new[]{(38,0,4),(39,0,7),(40,0,4),(80,0,5),(92,0,3),(54,1,2),(42,0,2)}
        .Select(z=>new{Town=z.Item1,Area=z.Item2,Count=z.Item3}).ToArray()
};
File.WriteAllText(configFile,JsonSerializer.Serialize(config));
Invoke("LoadTownRobots",root);
var app=new GmApplication(store,server,log);
async Task<JsonElement> Control(object change=null,string revision=null)=>JsonSerializer.SerializeToElement(
    await app.Dispatch(change==null?"town-robots-status":"town-robots-update",JsonSerializer.SerializeToElement(new {config=change,revision})));
var initial=await Control();
Check(initial.GetProperty("active").GetInt32()==0,"no allocation on idle streets");
await Sync(a);
Check((await Control()).GetProperty("active").GetInt32()==4,"only occupied street allocated");
var first=Drain(a);
Check(first.Count(x=>x.Op==2)==8 && first[^1].Op==24 && ToUInt16(first[^1].Data,5)==5,"actors then area snapshot");
var id=ToUInt16(first[^1].Data,16);
Check(id!=60000 && !server.IsOnline(id) && online.Count==1 && store.FindCharacter(id)==null,"unregistered distinct id");
online[2]=b;
await Sync(b);
Check(a.KnownTownActors.Keys.Order().SequenceEqual(b.KnownTownActors.Keys.Where(x=>x!=1).Append(2).Order()),"same scene");
Drain(a);Drain(b);
long time=Environment.TickCount64+15000;
await Call("TickTownRobotsAsync",time);
var moves=Drain(a);var copies=Drain(b);
Check(moves.Count==4 && moves.All(x=>x.Op==22 && x.Data.Length==9),"movement");
Check(moves.Zip(copies).All(x=>x.First.Data.SequenceEqual(x.Second.Data)) && moves.Count==copies.Count,"identical peer positions");
await Call("TickTownRobotsAsync",time+130000);
Check(Drain(a).Count(x=>x.Op==12)==1 && Drain(b).Count(x=>x.Op==12)==1,"one local speech per area");
await Call("TickTownRobotsAsync",time+131000);
Check(!Drain(a).Any(x=>x.Op==12),"speech cooldown");
byte[] invite=new byte[13];GetBytes(id).CopyTo(invite,0);
await Call("HandlePlayerInspectionAsync",a.Stream,a,new byte[]{invite[0],invite[1],3});
Check(Drain(a).Any(x=>x.Op==2 && x.Data[0]==3),"inspection");
await Call("HandlePlayerMenuAsync",a.Stream,a,invite);
Check(Drain(a).Any(x=>x.Op==488) && a.PartyId==0,"invite to follow, no party slots");
a.Town=39;await Sync(a);
Check(a.KnownTownActors.ContainsKey(id) && !b.KnownTownActors.ContainsKey(id),"follow across areas");
await Call("HandlePlayerMenuAsync",a.Stream,a,invite);await Sync(a);
Check(!a.KnownTownActors.ContainsKey(id) && b.KnownTownActors.ContainsKey(id),"stop following");
await Call("HandlePlayerMenuAsync",b.Stream,b,invite);
b.Area=1;await Sync(b);
Check(b.KnownTownActors.Count==0,"Seria excluded");
a.Phase="Dungeon";Drain(a);await Sync(a);await Call("TickTownRobotsAsync",time+280000);
Check(Drain(a).Count==0 && a.KnownTownActors.Count==0,"no dungeon broadcast or cached robots");
a.Phase="Town";a.GamePort=table.Endpoints.First(e=>e.Def.Type==23).Port;await Sync(a);
Check(Drain(a).Count==0,"no raid channel bots");
Check(File.ReadAllBytes(state).SequenceEqual(before),"unchanged roster");
var season=table.DirectoryEndpoints.Where(e=>e.Def.Group==10).ToArray();
Check(season.Length==2 && season.All(e=>e.Def.Type==23) && table.GroupOrder.Last()==10 && table.Endpoints.Select(e=>e.Port).Distinct().Count()==table.Endpoints.Count,"season directory");
Check(new ChannelTable(table.ScriptText).Channels.Count(x=>x.Group==10)==2,"season idempotent");
var packet=server.Activities.VisibilityPacket();
int n=ToUInt16(packet,0),tail=2+n*15;
Check(Enumerable.Range(0,n).Count(i=>ToUInt16(packet,2+i*15)==2519)==1 && packet[tail]==1 && ToUInt16(packet,tail+1)==2519,"season permanent");
Check(Enumerable.Range(0,12).Select(i=>ToInt32(packet,tail+3+i*4)).SequenceEqual(new[]{23,32,0,0,0,100,90,0,0,0,0,0}),"season levels");
await Call("PublishSeasonEventAsync",a.Stream,a);
var data=Drain(a);
Check(data.Count==2 && data[0].Op==1785 && data[0].Data.Length==78 && ToInt32(data[0].Data,42)>=0 &&
    data[1].Op==1198 && data[1].Data.Length==37 && ToInt32(data[1].Data)==4179,"season notifications");
Console.WriteLine("Season ports " + string.Join(",",season.Select(e=>e.Port)));
a.GamePort=table.Endpoints.First(e=>e.Def.Type==22).Port;
var manifest=JsonDocument.Parse(File.ReadAllText(configFile)).RootElement;
var actors=new HashSet<int>();
foreach(var zone in manifest.GetProperty("Zones").EnumerateArray())
{
    a.Town=zone.GetProperty("Town").GetUInt32();a.Area=zone.GetProperty("Area").GetUInt32();
    await Sync(a);
    var snapshot=Drain(a).Last(x=>x.Op==24).Data;
    int expected=zone.GetProperty("Count").GetInt32();
    Check(ToUInt16(snapshot,5)==expected+1 && a.KnownTownActors.Count==expected,"matching local population");
    foreach(var key in a.KnownTownActors.Keys)
    {
        Check(actors.Add(key) && !online.ContainsKey(key),"unique actor across all streets");
        await Call("HandlePlayerInspectionAsync",a.Stream,a,new byte[]{(byte)key,(byte)(key>>8),3});
        Check(Drain(a).Any(x=>x.Op==2 && x.Data[0]==3),"every robot inspectable");
    }
}
Check(actors.Count==27 && File.ReadAllBytes(state).SequenceEqual(before),"all profiles and unchanged real store");
a.Area=0;a.Town=38;await Sync(a);Drain(a);
var followId=(ushort)a.KnownTownActors.Keys.First();GetBytes(followId).CopyTo(invite,0);
await Call("HandlePlayerMenuAsync",a.Stream,a,invite);
a.Town=39;await Sync(a);
b.Town=38;b.Area=0;await Sync(b);
Check(!b.KnownTownActors.ContainsKey(followId),"following another viewer");
online.TryRemove(1,out _);a.Stream=null;
await Call("SyncTownPresenceAsync",a,(ushort)0,Array.Empty<byte>(),true);
Check(b.KnownTownActors.ContainsKey(followId),"returns home after owner disconnect");
Drain(b);
string rev=initial.GetProperty("revision").GetString();
var off=await Control(config with {Enabled=false},rev);
Check(!off.GetProperty("enabled").GetBoolean() && off.GetProperty("active").GetInt32()==0 &&
      b.KnownTownActors.Count==0 && Drain(b).Count(x=>x.Op==6)==4,"hot disable despawns and releases all");
Check(File.Exists(configFile+".bak"),"prior config backed up");
try{await Control(config,rev);throw new Exception("stale revision accepted");}catch(IOException){}
rev=off.GetProperty("revision").GetString();
var reduced=config with {AllowFollow=false,ShoutSeconds=0,Zones=config.Zones.Select(z=>z with {Count=z.Town==38?1:0}).ToArray()};
var on=await Control(reduced,rev);
Check(on.GetProperty("active").GetInt32()==1 && b.KnownTownActors.Count==1 && Drain(b).Any(x=>x.Op==24),"hot enable single actor");
var prior=File.ReadAllBytes(configFile);
try{await Control(config with{Names=new[]{"重复","重复"}},on.GetProperty("revision").GetString());throw new Exception("invalid accepted");}catch(InvalidDataException){}
Check(File.ReadAllBytes(configFile).SequenceEqual(prior),"invalid update atomic");
GetBytes((ushort)b.KnownTownActors.Keys.Single()).CopyTo(invite,0);
await Call("HandlePlayerMenuAsync",b.Stream,b,invite);
Check((await Control()).GetProperty("following").GetInt32()==0,"follow switch");
await Call("TickTownRobotsAsync",time+900000);await Call("TickTownRobotsAsync",time+990000);
Check(!Drain(b).Any(x=>x.Op==12),"chat switch");
b.Town=39;await Sync(b);
Check((await Control()).GetProperty("active").GetInt32()==0 && b.KnownTownActors.Count==0,"leaving last occupied street releases actor");
Check(File.ReadAllBytes(state).SequenceEqual(before),"real characters untouched after update");
Console.WriteLine($"PASS {total} town robot and season checks");
Directory.Delete(root,true);
}
catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
