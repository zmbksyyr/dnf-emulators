using FreshRoot;

using System.Text.Json;
using System.Collections.Concurrent;
using System.Reflection;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var pvf=Environment.GetEnvironmentVariable("PVF_PATH") ?? Path.GetFullPath("docker/deploy/pvf/Script.pvf");
if(!File.Exists(pvf))throw new FileNotFoundException(pvf);
if(!PvfResources.Load(pvf))throw new Exception("PVF unavailable: "+PvfResources.LastError);
var channels=Path.GetFullPath("channel_info_s100.etc");
if(!File.Exists(channels))throw new FileNotFoundException(channels);
var tmp=Directory.CreateTempSubdirectory("RaidChecks-").FullName;
Directory.SetCurrentDirectory(tmp);
Console.WriteLine("AUDIT "+tmp);
var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
bool edge=args.Contains("--edge");
bool hard=args.Contains("--hard");
var startedAt=DateTimeOffset.UtcNow;
// Exhaust the four purple-orb assignments for both raid variants.
int permutations=0;
foreach(uint first in new uint[]{100000231,100000343})
foreach(byte a in new byte[]{1,2,3,4})
foreach(byte b in new byte[]{1,2,3,4})
foreach(byte c in new byte[]{1,2,3,4}){
 if(a==b || b==c || a==c)continue;
 byte[] ranks=[a,b,c,(byte)(10-a-b-c)];
 var run=new SiroccoRun(1,startedAt);
 ranks.CopyTo((byte[])typeof(SiroccoRun).GetField("order",flags).GetValue(run),0);
 for(uint i=0;i<4;i++)run.Symbols[232+i]=ranks[i];
 typeof(SiroccoRun).GetMethod("ChooseGate",flags).Invoke(run,[first]);
 bool Signal(uint id,DateTimeOffset now)=>(bool)typeof(SiroccoRun).GetMethod("Signal",flags).Invoke(run,[id,now]);
 var order=Enumerable.Range(0,4).Select(i=>first+(uint)i).OrderBy(run.GateRank).ToArray();
 if(!Signal(order[0],startedAt)||Signal(order[0],startedAt)||Signal(order[2],startedAt)||
    run.GateProgress!=0||run.ResetCount!=1||run.Symbols[203+order[0]-first]!=0)throw new Exception("reset failed");
 for(int i=0;i<4;i++){
    if(run.CanEnter(first+4,startedAt)||run.NextGate!=order[i]||!Signal(order[i],startedAt))
        throw new Exception("door permutation");
 }
 if(run.Cleared.Count!=4 || !run.CanEnter(first+4,startedAt) || run.CanEnter(first,startedAt)||
    run.CanEnter(first==100000231?100000347u:100000235u,startedAt))throw new Exception("door family");
 permutations++;
}
if(permutations!=48)throw new Exception("matrix");
Console.WriteLine("PASS permutations "+permutations);
var trial=new SiroccoRun(1,startedAt){TrialMode=true};
if(!trial.TrialOpen(100000387u)||!trial.MarkCleared(100000387u,startedAt)||trial.TrialFloor!=1||!trial.TrialOpen(100000394u))throw new Exception("trial floor 1");
if(!trial.MarkCleared(100000394u,startedAt)||trial.TrialFloor!=2||!trial.TrialOpen(100000397u))throw new Exception("trial floor 2");
if(!trial.MarkCleared(100000397u,startedAt)||trial.TrialFloor!=3||!trial.TrialOpen(100000401u))throw new Exception("trial floor 3");
if(!trial.MarkCleared(100000401u,startedAt)||trial.Phase!=2||trial.TrialFloor!=4||!trial.TrialOpen(100000403u))throw new Exception("trial phase 2 entrance");
Console.WriteLine("PASS Sirocco trial phase1 -> phase2 map entrance");
if(args.Contains("--orders"))return;
foreach(uint target in new uint[]{100000269,100000270,100000271}){
 var run=new SiroccoRun(1,startedAt);
 if(run.CanEnter(100000235,startedAt)||run.MarkCleared(100000246,startedAt))
     throw new Exception("bypass gates");
 typeof(SiroccoRun).GetMethod("ChooseGate",flags).Invoke(run,[100000231u]);
 for(int rank=1;rank<=4;rank++)
     if(!(bool)typeof(SiroccoRun).GetMethod("Signal",flags).Invoke(run,[run.NextGate,startedAt]))throw new Exception("signal");
 foreach(uint d in new uint[]{100000238,100000239,100000240,100000246})
    if(!run.MarkCleared(d,startedAt)||run.InBreak)throw new Exception("early pursuit finish");
 if(!run.MarkCleared(100000245,startedAt))throw new Exception("other gate");
 if(!run.InBreak || run.Remaining(startedAt)!=300)throw new Exception("intermission");
 var next=startedAt.AddSeconds(300);run.Tick(next);
 if(run.Phase!=2 || run.Remaining(next)!=2400)throw new Exception("phase 2 clock");
 foreach(uint d in new uint[]{100000261,100000262,100000263,100000264,100000267,100000268,100000274})
    if(!run.MarkCleared(d,next))throw new Exception("phase 2 layer "+d);
 if(!run.MarkCleared(target,next) || !run.Finished || run.MarkCleared(target,next))throw new Exception("true coffin");
 if(new uint[]{100000269,100000270,100000271}.Any(id=>run.CanEnter(id,next)))throw new Exception("shared boss reopened");
}
var expiredAt=startedAt.AddHours(2);
if(new SiroccoRun(1,startedAt).MarkCleared(100000246,expiredAt)||
   new OzmaRun(1,startedAt).MarkCleared(100000592,expiredAt)||
   new PreyRun(1,startedAt).MarkCleared(400000046,1,expiredAt)||
   new CosmoFiendWarRun(1,startedAt).MarkCleared(400000001,expiredAt))throw new Exception("expired");
Console.WriteLine("PASS phase clock, expiry and three true coffins");
var anton=new AntonRaid{Id=42,CharacterId=42};
long clock=1800000000;
var rng=new Random(42);
foreach(int phase in new[]{0,1}){
 anton.Prepare(clock);clock=anton.Deadline;anton.Start(clock);
 foreach(int dungeon in phase==0 ? new[]{210,213,215} : new[]{218,219,220})
 for(int i=0;i<AntonRaidCatalog.RequiredClears[dungeon];i++){
  var token=anton.Enter(dungeon).Token;
  if(dungeon==218)anton.ChangeBarrier(0,0,clock);
  if(!anton.Clear(token,++clock,rng)||anton.Clear(token,clock,rng))throw new Exception("Anton visit replay");
 }
 if(anton.State!=AntonState.Reward || anton.RewardPlan.Count!=3)throw new Exception("Anton reward");
 anton.MovieDone();
 foreach(var (type,loot) in anton.RewardPlan){
  anton.RewardGranted(type,0,loot);
  anton.RewardGranted(type,0,loot);
 }
 anton.FinishRewards(clock);
 if(anton.State!=(phase==0?AntonState.Intermission:AntonState.Finished))throw new Exception("Anton return");
 clock=anton.Deadline;
}
Console.WriteLine("AUDIT PASS Anton two phases, barrier, rewards and replay");
if(args.Contains("--badges")){
 // Exercise the legacy single-visitor handler too. AntonRaid.Clear releases Visit.
 var dir=Path.Combine(tmp,"Anton");
 Directory.CreateDirectory(Path.Combine(dir,"state"));
 var log=new FileLog(dir);
 var db=new CharStore(cfg,log,dir);
 var table=ChannelTable.Load(channels,log);
 var port=table.Endpoints.First(e=>e.Def.Type==23 && e.Def.Group==10 && e.Def.Id==1).Port;
 var game=new GameServer(cfg,db,log,table:table);
 var sink=new MemoryStream();
 var member=new GameSession{Authed=true,Account="anton",Selected=new CharRow(42,"anton",0,"anton42",100,0,"{}"),
     Stream=sink,GamePort=port,Town=19,Area=2,Phase="Town"};
 ((ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game))[42]=member;
 Task Hook(string method,params object[] a)=>(Task)typeof(GameServer).GetMethod(method,flags).Invoke(game,a);
 await Hook("DispatchAsync",sink,member,"fixture",(ushort)656,new byte[9]);
 var raid=member.Anton??throw new Exception("Anton create");
 if(raid.Id!=0x0A01002A)throw new Exception("Anton channel id");
 long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
 raid.Prepare(now-10);raid.Start(now);
 foreach(var mode in new[]{"clear","abort","expire"}){
    member.Phase="Dungeon";member.DungeonId=210;
    member.AntonVisitToken=raid.Enter(210).Token;
    await Hook("AntonLoadedAsync",sink,member);
    await Hook("AntonLoadedAsync",sink,member);
    if(mode=="clear"){
       await Hook("HandleAntonClearAsync",sink,member);
       await Hook("HandleAntonClearAsync",sink,member);
    }else if(mode=="abort"){
       await Hook("AntonAbortVisitAsync",sink,member);
    }else{
       raid.Deadline=now-1;
       await Hook("AntonTickAsync",sink,member);
    }
    if(member.AntonVisitToken!=Guid.Empty||raid.Visit!=null)throw new Exception("stale Anton visit "+mode);
 }
 var wire=sink.ToArray();var marks=new List<byte>();bool roster=false;
 for(int i=0;i<wire.Length;i+=BitConverter.ToInt32(wire,i+3)){
    int pos=i+16;
    if(wire[i]!=0)continue;
    if(BitConverter.ToUInt16(wire,i+1)==578 && BitConverter.ToUInt32(wire,pos+4)==0)
       roster=BitConverter.ToUInt32(wire,pos)==raid.Id && BitConverter.ToUInt32(wire,pos+8)==raid.Id;
    if(BitConverter.ToUInt16(wire,i+1)!=571)continue;
    if(!roster || wire[pos]!=1 || BitConverter.ToInt32(wire,pos+1)!=210 || wire[pos+6]!=1 || BitConverter.ToUInt16(wire,pos+7)!=42)
       throw new Exception("Anton visit without roster");
    marks.Add(wire[pos+5]);
 }
 if(!marks.SequenceEqual(new byte[]{1,0,1,0,1,0}) || raid.PhaseClears!=1)throw new Exception("Anton marks "+string.Join(",",marks));
 Console.WriteLine("PASS Anton channel, enter, repeated load, clear, retreat and expiry");
}
var credit=new PreyRun(1,DateTimeOffset.UtcNow);
credit.MarkCleared(400000032,1,DateTimeOffset.UtcNow);
credit.MarkCleared(400000032,1,DateTimeOffset.UtcNow);
if(credit.ClearedP1ByChar[1]!=1)throw new Exception("Prey duplicate credit");
foreach(var (raid,max,ticket,baseRoute) in new (string,int,long,uint[])[]{
 ("Ozma",12,OzmaRun.EntryCostItem,[100000592,100000595,100000594,100000596,100000599,100000601,100000604,100000603,100000610,100000608,100000612]),
 ("Prey",12,PreyRun.EntryCostItem,[4995,4988,4991,4993,4996,4989,4997,4994,4992,4998,5003]),
 ("Sirocco",16,SiroccoDungeons.EntryCostItem,[100000231,100000232,100000233,100000234,100000246,100000274,100000269]),
 ("CosmoFiend",8,CosmoFiendWarRun.EntryCostItem,[291100340,291100341,291100364])
})
foreach(var n in new[]{args.Contains("--duo")?2:max}){
if(args.Any(x=>x.StartsWith("--only=")) && !args.Contains("--only="+raid))continue;
int groupSize=n==2?1:4;
int squads=n/groupSize;
var route=baseRoute;
if(edge && (n!=max || raid is not ("Prey" or "CosmoFiend")))continue;
try{
 var dir=Path.Combine(tmp,raid+n);
 Directory.CreateDirectory(Path.Combine(dir,"state"));
 var chars=Enumerable.Range(1,n).Select(i=>new CharRow(i,"account"+i,0,"hero"+i,100,0,JsonSerializer.Serialize(new{level=100,job=0,completed_quests=new[]{8672,8935,12312,12422},inventory=new long[][]{[65,ticket,2]}}))).ToArray();
 File.WriteAllText(Path.Combine(dir,"state/store.json"),JsonSerializer.Serialize(new{Characters=chars}));
 var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);var table=ChannelTable.Load(channels,log);
 var channelGroup=raid switch{"Ozma"=>109,"Prey"=>114,"Sirocco"=>113,_=>115};
 var port=table.Endpoints.First(e=>e.Def.Group==channelGroup).Port;
 var game=new GameServer(cfg,db,log,table:table);
 T Field<T>(string name)=>(T)typeof(GameServer).GetField(name,flags).GetValue(game);
 var online=Field<ConcurrentDictionary<int,GameSession>>("_online");
 var lobby=new AntonRaid{Id=1,CharacterId=1};
 // 1/0 is a private Seria room. Use its public exit for in-person raid recruitment.
 var players=chars.Select(c=>new GameSession{Authed=true,Account=c.AccountId,Phase="Town",Selected=db.FindCharacter(c.Id),Stream=new MemoryStream(),GamePort=port,Town=1,Area=1}).ToArray();
 foreach(var s in players)online[s.Selected.Id]=s;
 Task Call(string m,params object[] a)=>(Task)typeof(GameServer).GetMethod(m,flags).Invoke(game,a);
 Task Op(GameSession s,ushort op,params byte[] body)=>Call("DispatchAsync",s.Stream,s,"fixture",op,body);
 long Qty(CharRow r,long item)=>CharStore.GetInventory(r).Where(x=>x.ItemId==item).Sum(x=>x.Count);
 var leader=players[0];
 if(raid=="Prey"){
  var channelInfo=typeof(GameServer).GetMethod("ChannelOp1For",flags);
  byte[] GetInfo(int gamePort)=>(byte[])channelInfo.Invoke(game,new object[]{new GameSession{GamePort=gamePort}});
  var ordinary=table.Endpoints.First(e=>e.Def.Group==115).Port;
  var before=GetInfo(ordinary);
  foreach(var viewer in players.Take(2)){
   var start=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
   var info=GetInfo(viewer.GamePort);
   var end=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
   if(info.Length!=28 || BitConverter.ToUInt32(info,0)!=24 || info[7]!=114 || info[12]!=0x58)
    throw new Exception("Prey CHANNELINFO layout");
   using var reader=new BinaryReader(new MemoryStream(info,13,5));
   long stamp=reader.Read7BitEncodedInt64();
   if(stamp<start || stamp>end || reader.BaseStream.Position!=5 || !info.AsSpan(18).SequenceEqual(before.AsSpan(18)))
    throw new Exception("Prey stale or malformed channel clock");
  }
  if(!before.SequenceEqual(GetInfo(ordinary)))throw new Exception("Prey mutated another channel");
  Console.WriteLine("PASS Prey CHANNELINFO UTC time, payload and other channel isolation");
 }
 // The shared dungeon refresh must use each recipient's equipment and sockets.
 foreach(var member in players.Take(2)){
  uint item=(uint)(100400002+member.Selected.Id);
  var original=member.Selected;
  var json=System.Text.Json.Nodes.JsonNode.Parse(original.StateJson);
  json["worn_talisman"]=JsonSerializer.SerializeToNode(new[]{new CharStore.TalismanItem(34,item,[(byte)original.Id,2,3])});
  member.Selected=original with {StateJson=json.ToJsonString()};
  var gear=new MemoryStream();
  await Call("SendDungeonGearAsync",gear,member);
  var gearWire=gear.ToArray();
  var worn=Packets.WornSnapshot13(member.Selected);
  int bag=BitConverter.ToInt32(gearWire,3);
  int delta=bag+BitConverter.ToInt32(gearWire,bag+3);
  if(BitConverter.ToUInt16(gearWire,1)!=13 || !gearWire.AsSpan(16,bag-16).SequenceEqual(worn) ||
     gearWire[bag+16]!=46 || BitConverter.ToUInt16(gearWire,delta+1)!=14 ||
     BitConverter.ToUInt32(gearWire,delta+21)!=item || gearWire[delta+133]!=original.Id)
      throw new Exception("per-member worn gear and rune refresh");
  member.Selected=original;
 }
 byte raidType=raid switch{"Ozma"=>7,"Prey"=>3,"Sirocco"=>6,_=>2};
 async Task CheckLobby(GameSession viewer,int expected){
  var start=(int)viewer.Stream.Length;
  viewer.EntryQuestSyncPending=true;
  await Call("CompleteEntryQuestSyncAsync",viewer.Stream,viewer);
  var data=((MemoryStream)viewer.Stream).ToArray();
  var packets=new List<int>();
  bool emptyActive=false;
  for(int pos=start;pos<data.Length;pos+=BitConverter.ToInt32(data,pos+3)){
   var op=BitConverter.ToUInt16(data,pos+1);
   if(data[pos]==1 && op==34)throw new Exception("replayed quest turn-in at entry");
   if(data[pos]==0 && op==342){
    var flags342=Wire.ZlibDecompress(data[(pos+16)..(pos+BitConverter.ToInt32(data,pos+3))]);
    foreach(int id in new[]{8672,8935,12312,12422})if(flags342[4+id]!=1)throw new Exception("lost raid gate");
    packets.Add(op);
   }
   if(data[pos]==0 && op==561)
    emptyActive=BitConverter.ToInt32(data,pos+3)==20 && BitConverter.ToInt32(data,pos+16)==0;
   if(data[pos]!=0 || op is not (561 or 1220 or 577 or 579))continue;
   packets.Add(op);
   if(op==577 && BitConverter.ToInt32(data,pos+16)!=expected)throw new Exception("raid directory count");
  }
  // V34 clears its unlocks on an empty N561. Verify the immediate N342 restoration too.
  var order=emptyActive ? new[]{342,561,342,1220,577,579} : new[]{342,561,1220,577,579};
  if(!packets.SequenceEqual(order))throw new Exception("raid entry lists: "+string.Join(",",packets));
 }
 await CheckLobby(leader,0);
 await CheckLobby(leader,0);
 await Op(leader,659,0,raidType);
 if(!leader.RaidWaiting)throw new Exception("waiting");
 await Op(leader,659,1,raidType);
 if(leader.RaidWaiting)throw new Exception("cancel waiting");
 await Op(leader,656,raidType,3,0,0,0,49,50,51,0,(byte)(hard?1:0),0,7);
 lobby=leader.Anton??throw new Exception("create raid");
 if(leader.PartyId==0||lobby.RaidType!=raidType)throw new Exception("leader squad");
 if(!table.TryGetChannelByPort(port,out var groupNo,out var channelNo) ||
    (lobby.Id >> 24)!=groupNo || (byte)(lobby.Id >> 16)!=channelNo || (ushort)lobby.Id!=leader.Selected.Id)
    throw new Exception("raid directory channel lookup");
 var wire=((MemoryStream)leader.Stream).ToArray();
 bool gotParty=false;
 await CheckLobby(players[1],1);
 async Task Search(GameSession viewer,string term,int expected,int offset=0){
  var query=new List<byte>{0};
  Wire.PutU32(query,(uint)offset);query.AddRange(new byte[8]);AntonPackets.PutStr(query,term);
  var start=(int)viewer.Stream.Length;
  await Op(viewer,825,query.ToArray());
  var data=((MemoryStream)viewer.Stream).ToArray();
  if(data[start]!=0||BitConverter.ToUInt16(data,start+1)!=743||
      BitConverter.ToUInt32(data,start+24)!=expected)throw new Exception("raid search count");
  if(expected==1&&(BitConverter.ToUInt32(data,start+28)!=lobby.Id ||
      data[^6]!=1 || BitConverter.ToUInt32(data,data.Length-4)!=leader.Selected.Id))
      throw new Exception("raid search object");
  if(raid=="Sirocco" && expected==1){
    var len=BitConverter.ToInt32(data,start+32);
    var caption=System.Text.Encoding.GetEncoding(54936).GetString(data,start+36,len);
    if(caption!=lobby.Title || data[start+36+len+1]!=(byte)AntonState.Recruiting || lobby.Title!="123" ||
       data[start+36+len+8]!=(hard?1:0))throw new Exception("mode or status");
  }
 }
 await Search(leader,"",1);
 await Search(players[1],"123",1);
 await Search(players[1],"hero1",1);
 await Search(players[1],"missing",0);
 await Search(players[1],"",0,33);
 await Op(players[1],825,1);
 if(BitConverter.ToUInt16(((MemoryStream)players[1].Stream).ToArray(),(int)players[1].Stream.Length-19)!=742)
    throw new Exception("other channel waiting");
 foreach(byte enabled in new byte[]{1,0}){
  await Op(players[1],659,(byte)(1-enabled),raidType);
  int offset=(int)leader.Stream.Length;
  await Op(leader,825,1);
  var list=((MemoryStream)leader.Stream).ToArray();
  if(BitConverter.ToUInt16(list,offset+1)!=579||BitConverter.ToUInt16(list,offset+16)!=enabled||
     enabled==1&&BitConverter.ToUInt16(list,offset+18)!=players[1].Selected.Id)
   throw new Exception("local waiting refresh");
 }
 int created=-1,waiting=-1;
 for(int pos=0;pos<wire.Length;pos+=BitConverter.ToInt32(wire,pos+3)){
  var opcode=BitConverter.ToUInt16(wire,pos+1);
  if(wire[pos]==1 && opcode==656)created=pos;
  if(wire[pos]==0 && opcode==579)waiting=pos;
 }
 if(created<0||waiting<=created)throw new Exception("waiting list after create");
 for(int off=0;off<wire.Length;off+=BitConverter.ToInt32(wire,off+3))
    if(wire[off]==0&&BitConverter.ToUInt16(wire,off+1)==9&&BitConverter.ToUInt16(wire,off+18)==leader.PartyId)gotParty=true;
 if(!gotParty)throw new Exception("leader squad not published");
 async Task Move(int squad){
   var body=new byte[12];
   body[0]=(byte)(raid=="Prey"?2:0);body[4]=1;body[8]=(byte)(raid=="Prey"?10*squad+1:squad);
   await Op(leader,661,body);
   if(leader.PartyId==0||((Dictionary<uint,byte>)typeof(AntonRaid).GetField("SquadNumbers",flags).GetValue(lobby))[leader.PartyId]!=squad)throw new Exception("move raid squad");
 }
 await Move(2);await Move(1);
 async Task CheckCosts(int expected){
   var ms=(MemoryStream)leader.Stream;int offset=(int)ms.Length;
   await Op(leader,650,0);
   var data=ms.ToArray();
   offset+=BitConverter.ToInt32(data,offset+3);
   if(BitConverter.ToUInt16(data,offset+1)!=585||BitConverter.ToInt32(data,offset+16)!=expected)throw new Exception("cost count");
   for(int i=0;i<expected;i++){
    int pos=offset+20+5*i;
    if(BitConverter.ToUInt16(data,pos)!=i+1||data[pos+2]!=1||BitConverter.ToUInt16(data,pos+3)!=2)throw new Exception("cost detail");
   }
 }
 await CheckCosts(1);
 async Task CheckInfo(GameSession viewer,byte kind,int expected){
    var ms=(MemoryStream)viewer.Stream;
    int offset=(int)ms.Length;
    await Op(viewer,1353,[kind,..BitConverter.GetBytes(lobby.Id)]);
    var reply=ms.ToArray()[(offset+16)..];
    if(reply[0]!=1||reply[1]!=kind||BitConverter.ToUInt32(reply,2)!=lobby.Id)throw new Exception("raid-info header");
    int pos=6;
    void Member(int id){
        if(BitConverter.ToUInt16(reply,pos)!=id)throw new Exception("raid-info id");
        int len=BitConverter.ToInt32(reply,pos+3);
        if(System.Text.Encoding.ASCII.GetString(reply,pos+7,len)!="hero"+id||reply[pos+17+len]!=(raid is "Prey" or "CosmoFiend"?0:100))throw new Exception("raid-info name/level");
        if(reply[pos+2]!=channelNo || reply[pos+15+len]!=groupNo || reply[pos+16+len]!=100 || reply[pos+9+len]!=1+(id-1)/groupSize || reply[pos+10+len]!=(id-1)%groupSize)
            throw new Exception($"raid-info level/squad/seat for {id}");
        if(reply[pos+33+len]!=(raid=="Prey"?10*(1+(id-1)/groupSize)+(id-1)%groupSize+1:0))throw new Exception("prey seat");
        pos+=70+len;
    }
    if(kind!=1){if(BitConverter.ToUInt32(reply,pos)!=lobby.Id)throw new Exception("object");pos+=29;Member(1);}
    if(kind!=0){if(reply[pos++]!=expected)throw new Exception("count");for(int j=1;j<=expected;j++)Member(j);}
    if(pos!=reply.Length)throw new Exception("trailing data");
 }
 await CheckInfo(leader,0,1);await CheckInfo(leader,1,1);await CheckInfo(leader,2,1);
 var applicant=players[1];
 foreach(var (viewer,target,context) in new[]{(leader,applicant,uint.MaxValue),(applicant,leader,lobby.Id)}){
  var menu=new byte[13];menu[0]=(byte)target.Selected.Id;menu[2]=15;
  var offset=(int)viewer.Stream.Length;
  await Op(viewer,10,menu);
  var data=((MemoryStream)viewer.Stream).ToArray();
  if(data.Length<offset+25 || BitConverter.ToUInt16(data,offset+1)!=578 ||
     BitConverter.ToUInt16(data,data.Length-24)!=7 || data[^7]!=15 || BitConverter.ToUInt32(data,data.Length-6)!=context ||
     applicant.Anton!=null)throw new Exception("raid menu context or premature join");
 }
 await CheckInfo(applicant,1,1);
 await Op(applicant,650,0);
 var application=Convert.FromHexString("01710100010108000000472700");
 application[0]=1;application[1]=(byte)channelNo;
 application[4]=application[5]=(byte)groupNo;
 foreach(int i in new[]{0,1,4,5}){
    byte[] wrong=(byte[])application.Clone();wrong[i]++;
    long sent=leader.Stream.Length;
    await Op(applicant,814,wrong);
    if(leader.Stream.Length!=sent)throw new Exception("incorrect application channel");
 }
 var bad=(byte[])application.Clone();bad[2]++;
 var prior=leader.Stream.Length;
 await Op(applicant,814,bad);
 if(leader.Stream.Length!=prior)throw new Exception("wrong raid application");
 await Op(applicant,814,application);
 var prompt=((MemoryStream)leader.Stream).ToArray();
 if(prompt.Length<=prior||applicant.Anton!=null)throw new Exception("missing application or joined early");
 int at=(int)prior;
 while(at<prompt.Length && BitConverter.ToUInt16(prompt,at+1)!=7)at+=BitConverter.ToInt32(prompt,at+3);
 if(at>=prompt.Length||BitConverter.ToUInt16(prompt,at+16)!=2||prompt[at+18]!=10)throw new Exception("no application popup");
 await Op(leader,11,2,0,10,1,0,0,0);
 if(applicant.Anton!=null)throw new Exception("declined joined");
 await Op(applicant,814,application);
 int joinedAt=(int)applicant.Stream.Length;
 await Op(leader,11,2,0,10,0,0,0,0);
 var joined=((MemoryStream)applicant.Stream).ToArray();
 bool selected=false;
 for(int i=joinedAt;i<joined.Length;i+=BitConverter.ToInt32(joined,i+3))
  if(joined[i]==1 && BitConverter.ToUInt16(joined,i+1)==656 && joined[i+16]==1 && BitConverter.ToUInt32(joined,i+17)==lobby.Id)selected=true;
 if(!selected)throw new Exception("applicant not bound to raid");
 if(n==2){
   byte[] body=new byte[12];
   body[0]=(byte)(raid=="Prey"?2:0);
   body[4]=(byte)applicant.Selected.Id;
   body[8]=(byte)(raid=="Prey"?21:2);
   await Op(leader,661,body);
   if(applicant.PartyId==0 || applicant.PartyId==leader.PartyId)throw new Exception("no second squad");
 }
 if(applicant.Anton!=lobby||applicant.PartyId==0)throw new Exception("application approval");
 Console.WriteLine($"PASS C814 {raid} {Convert.ToHexString(application)} preview, reject and approve");
 foreach(var target in players.Skip(2)){
  byte[] invite=new byte[13];invite[0]=(byte)target.Selected.Id;invite[2]=10;
  await Call("HandleRaidInviteAsync",leader,invite);
  await Call("HandleRaidReplyAsync",target.Stream,target,new byte[]{1,0,10,0,0,0,0});
  if(target.Anton!=lobby||target.PartyId==0)throw new Exception($"Invite {target.Selected.Id}");
 }
 await CheckCosts(n);await CheckInfo(players.Last(),1,n);await CheckInfo(leader,2,n);
 Console.WriteLine($"PASS raid roster {raid} {n}");
 Console.WriteLine($"AUDIT {raid} {n} squads={string.Join(",",players.GroupBy(s=>s.PartyId).Select(g=>g.Count()))}");
 Task Start()=>Call("Start"+raid+(raid=="CosmoFiend"?"War":"Raid")+"Async",leader.Stream,leader,Array.Empty<byte>(),(ushort)667);
 var last=players.Last();
 if(raid=="Prey"){
   await Op(leader,658);
   if(players.Any(p=>p.Prey!=null || Qty(db.FindCharacter(p.Selected.Id),ticket)!=2))throw new Exception("Prey charge outside waiting room");
   foreach(var p in players){p.Town=59;p.Area=2;}
 }
 // Stale last member still passes the inventory precheck. No earlier debit may survive.
 var stale=db.ApplyItemMove(last.Account,last.Selected.Id,null,[],null,null)!;
 await Start();
 if(players.Any(p=>p.SpecialRunKind!=0||Qty(db.FindCharacter(p.Selected.Id),ticket)!=(p==last?0:2)))throw new Exception("stale partial debit");
 last.Selected=stale;
 await Start();
 if(players.Any(p=>p.SpecialRunKind!=0||Qty(db.FindCharacter(p.Selected.Id),ticket)!=(p==last?0:2)))throw new Exception("partial charge");
 last.Selected=db.AddInventoryItem(last.Account,last.Selected.Id,ticket,2).Row!;
 var beforeStart=players.ToDictionary(p=>p,p=>(int)p.Stream.Length);
 await Op(leader,658);
 if(raid=="Prey"){
   if(players.Any(p=>p.Town!=59||p.Area!=2||p.Prey==null))throw new Exception("forced deck before C36");
   foreach(var player in players.Take(n-1))
     await Op(player,36,[..BitConverter.GetBytes(59u),3,140,4,176,0,5,..BitConverter.GetBytes(59u),2,0,0,0,0,0,0]);
   await Call("TickPreyFlightAsync",players[^1],leader.Prey,leader.Prey.StartedAt.AddSeconds(4));
   if(players.Any(p=>p.Town!=59||p.Area!=3||p.Prey==null))throw new Exception("not aboard");
   await Op(leader,16,[..BitConverter.GetBytes(4995u),0]);
   if(leader.Phase!="Town")throw new Exception("manual select bypassed flight");
   Console.WriteLine("PASS Prey waiting-room debit guard, all on deck, no direct C16");
 }
 foreach(var p in players){
  var data=((MemoryStream)p.Stream).ToArray();
  int state=-1,timer=-1,remain=-1,full=-1,bound=-1,afterMap=-1,symbols=-1,preySnapshot=-1,deck=-1;
  for(int i=beforeStart[p];i<data.Length;i+=BitConverter.ToInt32(data,i+3)){
   if(data[i]!=0)continue;
   switch(BitConverter.ToUInt16(data,i+1)){
    case 578:
      if(BitConverter.ToInt32(data,i+20)==3){
          if(data[i+24]!=n || BitConverter.ToUInt32(data,i+16)!=lobby.Id)throw new Exception("bind roster");
          if(remain<0)bound=i;
          else {
            afterMap=i;
            int seatOffset=i+25;
            for(int j=0;j<n;j++){
              int len=BitConverter.ToInt32(data,seatOffset+3);
              if(BitConverter.ToUInt16(data,seatOffset)!=players[j].Selected.Id ||
                 data[seatOffset+9+len]!=1+j/groupSize || data[seatOffset+10+len]!=j%groupSize)
                throw new Exception("missing raid member on map");
              seatOffset+=70+len;
            }
          }
          break;
      }
      full=i;
      if(BitConverter.ToInt32(data,i+20)!=0 || data[i+24+29+70+5]!=n)throw new Exception("start roster");
      state=timer=remain=-1;break;
    case 570:symbols=i;break;
    case 572:preySnapshot=i;break;
    case 23:if(raid=="Prey" && BitConverter.ToUInt32(data,i+18)==59 && data[i+22]==3)deck=i;break;
    case 574:state=i;break;
    case 583:timer=i;break;
    case 584:remain=i;break;
   }
  }
  if(raid=="Prey" && (symbols<0 || preySnapshot<0 || deck<=symbols || deck<=preySnapshot || deck<=afterMap))
     throw new Exception($"deck before radar symbols={symbols} states={preySnapshot} roster={afterMap} area={deck}");
  if(afterMap<=remain)throw new Exception("no map roster after clock");
  if(!(full>=0 && bound>full && state>bound))throw new Exception("bind order");
  if(state<0||timer<=state||remain<=timer||data[state+16]!=2||BitConverter.ToUInt32(data,remain+17)==0||
     BitConverter.ToUInt32(data,remain+17)!=BitConverter.ToUInt32(data,timer+25))throw new Exception($"clock start {p.Selected.Id}");
 }
 foreach(var group in players.Chunk(groupSize)){
    var p=group[0];var ms=(MemoryStream)p.Stream;
    int offset=(int)ms.Length;
    var req=Convert.FromHexString("0000090000005061727479203A203104FFFFFFFF0500000000000007");
    req[14]=(byte)('1'+Array.IndexOf(players,p)/groupSize);
    var party=p.PartyId;
    await Op(p,12,req);
    if(ms.ToArray()[offset+16]!=1 || party!=p.PartyId)throw new Exception("raid party acknowledgement");
 }
 if(raidType is 3 or 6 or 7){
   foreach(byte action in new byte[]{0,1}){
     byte[] cmd=[action,0,0,0,(byte)(raidType==3?1:7),0,0,0,..BitConverter.GetBytes(raidType==3?301:2)];
     var offsets=players.ToDictionary(x=>x,x=>(int)x.Stream.Length);
     await Op(leader,1634,cmd);
     foreach(var x in players){
       byte[] bytes=((MemoryStream)x.Stream).ToArray();
       int noticeAt=offsets[x];
       if(x==leader)noticeAt+=BitConverter.ToInt32(bytes,noticeAt+3);
       byte[] notice=[raidType,1,0,0,0,..cmd];
       if(bytes[noticeAt]!=0 || BitConverter.ToUInt16(bytes,noticeAt+1)!=1786 ||
          !bytes.Skip(noticeAt+16).Take(17).SequenceEqual(notice))throw new Exception("marker notice");
       if(raidType==3){
          int cue=noticeAt+BitConverter.ToInt32(bytes,noticeAt+3);
          if(bytes[cue]!=0 || BitConverter.ToUInt16(bytes,cue+1)!=12 || bytes[cue+16]!=57 ||
             BitConverter.ToUInt16(bytes,cue+17)!=0 || BitConverter.ToInt32(bytes,cue+20)<=0)
             throw new Exception("Prey ping must use non-modal raid feed");
       }
     }
   }
   if(raidType==3){
     var prev=players[1].Stream.Length;
     foreach(var area in new[]{0,3,300,317,320,321}){
       await Op(leader,1634,[0,0,0,0,1,0,0,0,..BitConverter.GetBytes(area)]);
     }
     if(players[1].Stream.Length!=prev)throw new Exception("Prey invalid phase one marker");
   }
   var end=leader.Stream.Length;
   await Op(players[1],1634,new byte[12]);
   if(leader.Stream.Length!=end)throw new Exception("unauthorized marker");
   Console.WriteLine($"PASS marker {raid} players={n}");
 }
 Console.WriteLine($"PASS clock {raid} players={n}");
 if(raid=="Prey" && n>groupSize){
    // Let a different squad leave the deck, then rejoin without a logout.
    var other=players[groupSize];
    await Call("RefreshTownViewsLockedAsync",leader,(ushort)0);
    int cursor=(int)leader.Stream.Length;
    var home=other.Area;
    other.Area=4;
    await Call("RefreshTownViewsLockedAsync",other,(ushort)36);
    other.Area=home;
    await Call("RefreshTownViewsLockedAsync",other,(ushort)36);
    var data=((MemoryStream)leader.Stream).ToArray();
    int updates=0;
    for(int off=cursor;off<data.Length;off+=BitConverter.ToInt32(data,off+3)){
       if(data[off]!=0)continue;
       int message=BitConverter.ToUInt16(data,off+1);
       if(message==6 && BitConverter.ToUInt16(data,off+16)==other.Selected.Id)
          throw new Exception("Prey N6 for live raider");
       if(message==24)updates++;
    }
    if(updates<2)throw new Exception("Prey missing changed town visibility");
    Console.WriteLine("PASS Prey other squad leaves deck and returns with N24, no N6");
 }
 if(args.Contains("--badges")){
   // Camp area changes must not tear down an online squad or replay its UDP handshake.
   if(groupSize>1){
     var group=players.Take(groupSize).ToArray();
     await Call("RefreshTownViewsLockedAsync",leader,(ushort)0);
     var start=group.ToDictionary(p=>p,p=>(int)p.Stream.Length);
     var origin=leader.Area;
     for(int turn=0;turn<2;turn++){
        leader.Area=origin+1;
        await Call("RefreshTownViewsLockedAsync",leader,(ushort)36);
        leader.Area=origin;
        await Call("RefreshTownViewsLockedAsync",leader,(ushort)36);
     }
     foreach(var p in group){
        var bytes=((MemoryStream)p.Stream).ToArray();
        int seen=0;
        for(int i=start[p];i<bytes.Length;i+=BitConverter.ToInt32(bytes,i+3)){
           if(bytes[i]!=0)continue;
           int op=BitConverter.ToUInt16(bytes,i+1);
           if(op is 9 or 11 or 26 || (op==6 && BitConverter.ToUInt16(bytes,i+16)<=groupSize))
              throw new Exception("camp reset squad or relay "+op);
           if(op==2 && bytes[i+16]==0 && BitConverter.ToInt32(bytes,i+3)>=163 && BitConverter.ToUInt16(bytes,i+16+145)==(p==leader?2:1))seen++;
        }
        if(seen<2)throw new Exception("no peer identity on reunion");
     }
     Console.WriteLine($"PASS camp {raid} two round trips without disconnect");
   }
   // Use the actual channel key and each viewer's N578 snapshot, not the server party IDs.
   var visits=raid switch{
     "Ozma"=>new uint[]{100000595,100000592,100000604},
     "Sirocco"=>Enumerable.Range(hard?100000343:100000231,4).Select(i=>(uint)i).ToArray(),
     "Prey"=>new uint[]{400000032,400000033,400000034},
     _=>new uint[]{291100340,291100341}
   };
   if(raid=="Sirocco")typeof(SiroccoRun).GetMethod("ChooseGate",flags).Invoke(leader.Sirocco,[visits[0]]);
   var offsets=players.ToDictionary(p=>p,p=>(int)p.Stream.Length);
   void CheckRows(bool entered){
     foreach(var viewer in players){
        var bytes=((MemoryStream)viewer.Stream).ToArray();
        var seats=new Dictionary<int,int>();
        int rows=0;
        var found=new HashSet<int>();
        for(int i=beforeStart[viewer];i<bytes.Length;i+=BitConverter.ToInt32(bytes,i+3)){
           if(bytes[i]!=0)continue;
           int op=BitConverter.ToUInt16(bytes,i+1),atBody=i+16;
           if(op==578 && bytes[atBody+2]==channelNo && bytes[atBody+3]==groupNo && BitConverter.ToUInt32(bytes,atBody+4)==3){
              seats.Clear();
              int seat=atBody+9;
              for(int k=0;k<bytes[atBody+8];k++){
                int len=BitConverter.ToInt32(bytes,seat+3);
                seats.Add(BitConverter.ToUInt16(bytes,seat),bytes[seat+9+len]);
                seat+=70+len;
              }
           }
           if(i<offsets[viewer] || op!=571)continue;
           if(bytes[atBody]!=1 || bytes[atBody+5]!=(entered?1:0) || bytes[atBody+6]!=groupSize)
              throw new Exception("incomplete squad notification");
           int who=BitConverter.ToUInt16(bytes,atBody+7);
           int number=seats.GetValueOrDefault(who);
           if(number<1 || number>squads || BitConverter.ToUInt32(bytes,atBody+1)!=visits[number-1])
              throw new Exception("single badge fallback or wrong map");
           for(int j=0;j<groupSize;j++){
              int id=BitConverter.ToUInt16(bytes,atBody+7+2*j);
              if(seats.GetValueOrDefault(id)!=number || !found.Add(id))throw new Exception("wrong or repeated member");
           }
           rows++;
        }
        if(rows!=squads || found.Count!=n)throw new Exception($"badge row count {rows} {found.Count}");
        offsets[viewer]=bytes.Length;
     }
   }
   foreach(var p in players){p.DungeonId=visits[(p.Selected.Id-1)/groupSize]; p.Phase="Dungeon";}
   await Call("BroadcastRaidMarksAsync",leader);
   await Call("BroadcastRaidMarksAsync",leader);
   foreach(var p in players)await Call("SendRaidClockAsync",p,DateTimeOffset.UtcNow,true,true);
   CheckRows(true);
   foreach(var p in players){p.Phase="Town";p.DungeonId=0;}
   await Call("BroadcastRaidMarksAsync",leader);
   await Call("BroadcastRaidMarksAsync",leader);
   CheckRows(false);
   if(raid=="Ozma"){
     var now=DateTimeOffset.UtcNow;
     var z=new OzmaRun(1,now){Phase=2};
     int Gate(){
        var packet=new AntonRaid();
        typeof(OzmaRun).GetMethod("ProjectThrone",flags).Invoke(z,[packet,1]);
        return packet.Symbols[216];
     }
     var update=typeof(OzmaRun).GetMethod("UpdateThrone",flags);
     update.Invoke(z,[1,now]);
     if(Gate()!=1)throw new Exception("throne gate closed");
     update.Invoke(z,[1,now.AddSeconds(61)]);
     if(Gate()!=0)throw new Exception("throne gate during pattern");
     update.Invoke(z,[1,now.AddSeconds(102)]);
     if(Gate()!=1)throw new Exception("throne gate did not reopen");
     z.Cleared.Add(100000608);z.Unlocked.Add(100000610);
     if(!z.MarkCleared(100000610,now)||!z.Finished||Gate()!=0)throw new Exception("gate after throne clear");
     Console.WriteLine("PASS throne entry 1 -> 0 -> 1 -> 0");
   }
   Console.WriteLine($"PASS badges {raid} id={lobby.Id:X8} viewers={n} squads={squads} enter/refresh/exit");
   continue;
 }
 await Start();
 await Start();
 Console.WriteLine($"AUDIT {raid} {n} started={players.Count(s=>s.SpecialRunKind!=0)} paid={players.Count(s=>Qty(s.Selected,ticket)==1)}");
 if(players.Any(s=>s.SpecialRunKind==0||Qty(s.Selected,ticket)!=1))throw new Exception("start/cost");
 // Discard the old session entirely. Wrong instance/channel must leave the seat available.
 var squadId=last.PartyId;
 uint instance=last.Ozma?.Id??last.Prey?.Id??last.Sirocco?.Id??last.CosmoFiend.Id;
 var snapshot=db.FindCharacter(last.Selected.Id);
 last.Stream=null;
 await Call("ClearPartyOnDisconnectAsync",last);
 var fresh=new GameSession{Authed=true,Account=last.Account,Selected=snapshot,Phase="Town",Stream=new MemoryStream(),GamePort=port+1,Town=1,Area=1};
 online[snapshot.Id]=fresh;
 await Op(fresh,669,BitConverter.GetBytes(instance));
 if(fresh.PartyId!=0)throw new Exception("cross-channel rejoin");
 fresh.GamePort=port;
 fresh.Account="other";
 fresh.Selected=snapshot with {AccountId=fresh.Account};
 await Op(fresh,669,BitConverter.GetBytes(instance));
 if(fresh.PartyId!=0)throw new Exception("cross-account rejoin");
 fresh.Account=last.Account;
 fresh.Selected=snapshot;
 await Op(fresh,669,BitConverter.GetBytes(instance+1));
 if(fresh.PartyId!=0)throw new Exception("wrong instance");
 if(raid is "Ozma" or "Prey")await Op(fresh,660,BitConverter.GetBytes(lobby.Id));
 else await Op(fresh,669,BitConverter.GetBytes(instance));
 if(fresh.PartyId!=squadId)throw new Exception("initial rejoin");
 await Op(fresh,669,BitConverter.GetBytes(instance));
 if(fresh.PartyId!=squadId || fresh.SpecialRunMembers!=groupSize || fresh.Anton!=lobby ||
    fresh.Ozma!=leader.Ozma || fresh.Prey!=leader.Prey || fresh.Sirocco!=leader.Sirocco ||
    fresh.CosmoFiend!=leader.CosmoFiend || db.FindCharacter(snapshot.Id).StateJson!=snapshot.StateJson)
     throw new Exception("reconnect state or duplicate charge");
 players[^1]=fresh;
 if(raid=="Prey" && (fresh.Town!=59||fresh.Area!=3))throw new Exception("Prey rejoined wrong map");
 async Task Fly(GameSession[] squad,uint dungeon){
   var run=leader.Prey;
   var flight=typeof(PreyRun).GetField("Flight",flags)!.GetValue(run)!;
   byte area=dungeon is 4988 or 4989 or 4990 or 5003?(byte)5:(byte)4;
   foreach(var p in squad){
     if(p.Town!=59||p.Area!=3)throw new Exception($"not on bird {p.Town}/{p.Area}");
     await Op(p,36,[..BitConverter.GetBytes(59u),area,..BitConverter.GetBytes((ushort)(area==4?910:1420)),170,0,5]);
     if(p.Area!=area)throw new Exception("denied valid bird gate");
   }
   for(int hop=0;hop<16 && squad[0].Phase=="Town";hop++){
     var due=(DateTimeOffset)flight.GetType().GetField("Arrival",flags)!.GetValue(flight)!;
     await Call("TickPreyFlightAsync",leader,run,due);
   }
   if(squad.Any(p=>p.Phase!="DungeonSelect" || p.DungeonId!=dungeon))throw new Exception($"failed landing {dungeon}: {squad[0].DungeonId} {squad[0].Phase}");
   Console.WriteLine($"PASS Prey landing area={area} dungeon={dungeon} squad={squad.Length}");
 }
 Console.WriteLine($"PASS stale entry rollback and fresh session rejoin {raid}");
 if(n==2){
   if(raid=="Prey"){
     // Keep the normal landing / dungeon-ready handlers, step only the server nestClock.
     var run=leader.Prey;
     var bird=typeof(PreyRun).GetField("Flight",flags)!.GetValue(run)!;
     object Invoke(string name,params object[] a)=>bird.GetType().GetMethod(name,flags)!.Invoke(bird,a)!;
     var firstStop=(DateTimeOffset)bird.GetType().GetField("Arrival",flags)!.GetValue(bird)!;
     await Fly([leader],4995);
     await Op(leader,37);
     if((int)Invoke("DungeonSeconds",leader.PartyId,4995u,firstStop.AddSeconds(19))!=281 ||
        (int)Invoke("DungeonSeconds",leader.PartyId,4995u,firstStop.AddSeconds(301))!=0 ||
        Invoke("DungeonSeconds",fresh.PartyId,4995u,firstStop)!=null ||
        Invoke("DungeonSeconds",leader.PartyId,4996u,firstStop)!=null)
         throw new Exception("Prey N773 deadline, clamp or scope");
     Console.WriteLine("PASS Prey N773 landing +19=281, expiration=0, no other party or dungeon");
     await Op(leader,40,new byte[6]);
     if(!leader.PlayerDead)throw new Exception("death missing");
     await Call("TickPreyFlightAsync",leader,run,firstStop.AddSeconds(1));
     await Call("TickPreyFlightAsync",leader,run,firstStop.AddSeconds(10));
     if(leader.Phase!="Dungeon")throw new Exception("no revive window");
     await Call("TickPreyFlightAsync",leader,run,firstStop.AddSeconds(11));
     if(leader.Phase!="Town"||leader.Area!=3||leader.PlayerDead||leader.Prey!=run||
        run.ClearsByChar.Count!=0 || Qty(db.FindCharacter(leader.Selected.Id),ticket)!=1)
          throw new Exception("wipe return or debit");
     Console.WriteLine("PASS Prey wipe grace -> deck, no clear, no second charge");
     Invoke("Revive",leader.PartyId);
     if((int)Invoke("Used",fresh.PartyId)!=0 || (int)Invoke("Used",leader.PartyId)!=1)throw new Exception("shared Prey revive cap");
     foreach(uint id in PreyRun.Sanctuaries)run.MarkCleared(id,1,firstStop);
     if(run.Phase!=2 || run.CanEnter(4999,firstStop) || run.CanEnter(5001,firstStop))throw new Exception("support open before nest");
     run.MarkCleared(5002,2,firstStop);
     Invoke("RefreshTimedState",run,firstStop.AddSeconds(329));
     if(run.CanEnter(5002,firstStop.AddSeconds(329)))throw new Exception("garden early");
     Invoke("RefreshTimedState",run,firstStop.AddSeconds(330));
     if(!run.CanEnter(5002,firstStop.AddSeconds(330)) || (bool)Invoke("Drain",firstStop.AddSeconds(360)) ||
        !(bool)Invoke("Drain",firstStop.AddSeconds(361)))throw new Exception("garden cooldown or shield");
     var nestClock=firstStop.AddSeconds(365);
     Invoke("EnterNest",nestClock);
     run.NestEntered=true;
     var forced=(HashSet<uint>)bird.GetType().GetField("PendingSupportExit",flags)!.GetValue(bird)!;
     Invoke("RefreshTimedState",run,nestClock.AddSeconds(419));
     if(forced.Count>0)throw new Exception("nest early timeout");
     Invoke("RefreshTimedState",run,nestClock.AddSeconds(420));
     if(!forced.Remove(5003))throw new Exception("nest timeout missing");
     Invoke("Leave",new[]{leader},5003u,run,nestClock,true);
     if(run.NestEntered || !forced.SetEquals([4999u,5001u]) ||
        (bool)Invoke("ReadyForNest",new[]{leader},nestClock.AddSeconds(89)) ||
        !(bool)Invoke("ReadyForNest",new[]{leader},nestClock.AddSeconds(90)) ||
        !(bool)Invoke("ReadyForNest",new[]{fresh},nestClock))throw new Exception("nest support/retry scope");
     forced.Clear();
     run.NestEntered=true;run.MarkCleared(5001,2,nestClock);run.MarkCleared(4999,2,nestClock);
     Invoke("RefreshTimedState",run,nestClock.AddSeconds(29));
     if(forced.Count!=0)throw new Exception("groggy too short");
     Invoke("RefreshTimedState",run,nestClock.AddSeconds(30));
     if(!forced.Contains(5003))throw new Exception("groggy did not close");
     Console.WriteLine("PASS Prey garden 330/360, tower 30, nest 420/retry 90, squad revive and support exit");
   }
   Console.WriteLine($"PASS duo {raid} team2 captain");
   if(raid!="Ozma")continue;
 }
 async Task ConfirmTown(){
   foreach(var p in players.Where(p=>p.Phase=="Town"))
     await Call("CompleteInitialTownAppearanceAsync",p.Stream,p,(ushort)35,new byte[7]);
 }
 async Task CheckTeamTiming(object draw,int stage,int[] cursors){
   await ConfirmTown();
   var field=typeof(GameSession).GetField("RaidDraw",flags)!;
   var before=players.ToDictionary(p=>p,p=>(Gold:CharStore.GetGold(p.Selected),Loot:CharStore.GetInventory(p.Selected).ToArray()));
   var watch=System.Diagnostics.Stopwatch.StartNew();
   var start=DateTimeOffset.UtcNow;
   int cursor=cursors[1];
   for(int tick=1;tick<=24 && (tick==1 || players.Any(p=>field.GetValue(p)!=null));tick++){
     DateTimeOffset now=start.AddMilliseconds(500*tick);
     if(args.Contains("--realtime")){
       await Task.Delay(500);
       now=DateTimeOffset.UtcNow;
       foreach(var peer in players)await Call("MaybeAutomaticCardAsync",peer.Stream,peer,now);
     }else await Call("AdvanceRaidDrawAsync",draw,now);
     var bytes=((MemoryStream)players[1].Stream).ToArray();
     for(;cursor<bytes.Length;cursor+=BitConverter.ToInt32(bytes,cursor+3)){
       int code=BitConverter.ToUInt16(bytes,cursor+1);
       if(bytes[cursor]!=0 || code is not (587 or 574))continue;
       Console.WriteLine($"TIMING stage={stage} elapsed={(now-start).TotalSeconds:F3} sec op={code} type={bytes[cursor+16]}");
     }
   }
   for(int i=0;i<players.Length;i++){
     var p=players[i];
     var bytes=((MemoryStream)p.Stream).ToArray();
     var notices=new List<int>();
     for(int pos=cursors[i];pos<bytes.Length;pos+=BitConverter.ToInt32(bytes,pos+3)){
       if(bytes[pos]!=0)continue;
       int code=BitConverter.ToUInt16(bytes,pos+1);
       if(code is 2068 or 2069 or 588)notices.Add(code);
       if(code==574 && bytes[pos+16]==4)notices.Add(574);
       if(raid=="Sirocco" && stage==2 && (code is 583 or 584 || code==574 && bytes[pos+16] is 1 or 3))
          throw new Exception("battle clock replayed after success");
       if((raid is "Sirocco" or "CosmoFiend" or "Prey") && code==588 && bytes[pos+17]!=stage-1)throw new Exception("stage index");
       if(code==587){
         if(bytes[pos+17]!=(raid=="Prey" && edge?8:players.Length))throw new Exception($"missing team card rows {bytes[pos+17]}");
         notices.Add(bytes[pos+16]);
       }
     }
     int[] expectedNotices=raid is "CosmoFiend" or "Prey"?[574,588,1,3]:stage==1?[574,588,3]:raid=="Sirocco"&&!hard?[574,588,1,3]:[2068,2069,574,588,1,3];
     if(!notices.SequenceEqual(expectedNotices))throw new Exception($"{raid} stage={stage} char={p.Selected.Id} results={string.Join(",",notices)}");
     if(field.GetValue(p)!=null || before[p].Gold!=CharStore.GetGold(p.Selected) || !before[p].Loot.SequenceEqual(CharStore.GetInventory(p.Selected)))
       throw new Exception("pending draw or duplicate team award");
   }
   Console.WriteLine($"PASS {raid} timing stage={stage} viewers={players.Length} realMs={watch.ElapsedMilliseconds} rewards unchanged");
   if(stage==2 && raid!="Prey" && (raid!="Sirocco" || hard)){
     var sales=Field<System.Collections.IList>("_sales");
     if(sales.Count!=1)throw new Exception("missing or duplicate team auction");
     var sale=sales[0];
     var preview=(DateTimeOffset)sale.GetType().GetField("PreviewAfter",flags).GetValue(sale);
     bool State(string name)=>(bool)sale.GetType().GetField(name,flags).GetValue(sale);
     await Call("AdvanceRaidSaleAsync",sale,preview.AddMilliseconds(-1));
     if(State("Started"))throw new Exception("auction over cards");
     await Call("AdvanceRaidSaleAsync",sale,preview);
     if(!State("Started") || State("Open"))throw new Exception("missing preview");
     await Call("AdvanceRaidSaleAsync",sale,preview.AddSeconds(10));
     if(!State("Open"))throw new Exception("first lot did not open");
     Console.WriteLine("PASS team auction list, preview and first lot without bidding");
   }
 }

 var expected=players.ToDictionary(s=>s,s=>new Dictionary<uint,long>());
 async Task FlipAll(GameSession[] group){
   foreach(var p in group)await Op(p,651,1);
   foreach(var p in group)await Op(p,652,1,(byte)((p.Selected.Id-1)%4));
 }

  void CheckMarks(Dictionary<int,uint> expected){
    foreach(var viewer in players){
      var bytes=((MemoryStream)viewer.Stream).ToArray();
      var marks=new Dictionary<int,uint>();
      for(int off=0;off<bytes.Length;off+=BitConverter.ToInt32(bytes,off+3)){
        if(bytes[off]!=0 || BitConverter.ToUInt16(bytes,off+1)!=571)continue;
        for(int j=0;j<bytes[off+22];j++){
          int who=BitConverter.ToUInt16(bytes,off+23+2*j);
          if(bytes[off+21]!=0)marks[who]=BitConverter.ToUInt32(bytes,off+17);
          else marks.Remove(who);
        }
      }
      if(marks.Count!=expected.Count || expected.Any(kv=>marks.GetValueOrDefault(kv.Key)!=kv.Value))
        throw new Exception($"N571 viewer={viewer.Selected.Id} expected={string.Join(",",expected)} got={string.Join(",",marks)}");
    }
  }

 if(raid=="Sirocco"){
   var r=leader.Sirocco;
   uint first=hard?100000343u:100000231u;
   async Task Select(GameSession p,uint d)=>await Op(p,16,[..BitConverter.GetBytes(d),0]);
   foreach(uint id in new uint[]{100000235,100000246,100000347,100000358,100000402,100000462,100000269}){
       await Select(leader,id);
       if(leader.Phase!="Town"||r.Cleared.Count!=0)throw new Exception("early "+id);
   }
   var active=players;
   var leads=active.Chunk(groupSize).Select(g=>g[0]).ToArray();
   foreach(var group in active.Chunk(groupSize)){
       int i=Array.IndexOf(leads,group[0]);
       if(i==1){
           await Select(group[0],first);
           if(group[0].Phase!="Town")throw new Exception("duplicate gate");
       }
       await Select(group[0],first+(uint)i);
       foreach(var p in group)await Op(p,37);
       CheckMarks(active.Take((i+1)*groupSize).ToDictionary(p=>p.Selected.Id,p=>p.DungeonId));
       int loadStart=(int)group[0].Stream.Length;
       await Op(group[0],45,2,1);
       foreach(var p in group)await Op(p,37);
       {
          var roomWire=((MemoryStream)group[0].Stream).ToArray();
          for(int packetAt=loadStart;packetAt<roomWire.Length;packetAt+=BitConverter.ToInt32(roomWire,packetAt+3))
            if(roomWire[packetAt]==0 && BitConverter.ToUInt16(roomWire,packetAt+1)==574)throw new Exception("repeat raid popup");
          await Op(group[0],45,3,1);
          foreach(var p in group)await Op(p,37);
       }
       var dl=SiroccoDungeons.Find(group[0].DungeonId);
       var boss=dl.Rooms.First(a=>a.Id==dl.Boss);
       await Op(group[0],45,(byte)boss.X,(byte)boss.Y);
       foreach(var p in group)await Op(p,37);
       if(group.Any(p=>p.MapId!=dl.Boss || p.SettlementStarted))throw new Exception("boss load");
   }
   Task Signal(GameSession p)=>Op(p,654,[..BitConverter.GetBytes(203u+p.DungeonId-first),1,0,0,0,0]);
   var sorted=leads.OrderBy(p=>r.GateRank(p.DungeonId)).ToArray();
   if(sorted.Length>1){
     await Signal(sorted.Last());
     if(r.ResetCount!=1||r.GatesOpen||players.Any(p=>p.SettlementStarted))throw new Exception("wrong order");
   }
   if(r.GateProgress!=0)throw new Exception("unexpected auto door");
   for(int step=0;step<4;step++){
       var p=sorted.FirstOrDefault(x=>x.DungeonId==r.NextGate);
       await Signal(p);
       if(r.GateProgress!=step+1 || (step<3 && players.Any(x=>x.SettlementStarted)))throw new Exception("manual progress");
   }
   foreach(var recipient in players){
       var all=((MemoryStream)recipient.Stream).ToArray();
       bool floorSent=false, layerSent=false;
       for(int ix=0;ix<all.Length;ix+=BitConverter.ToInt32(all,ix+3)){
           if(all[ix]!=0)continue;
           int code=BitConverter.ToUInt16(all,ix+1);
           if(code==570 && all[ix+16]>=1 && BitConverter.ToInt32(all,ix+17)==201 &&
              BitConverter.ToInt32(all,ix+21)==1)floorSent=true;
           if(code==572 && floorSent && all[ix+17]==(hard?17:16)){
              for(int k=0;k<16;k++){
                 if(BitConverter.ToUInt32(all,ix+18+k*5)!=first+k || all[ix+22+k*5]!=(k>=4&&k<8?0:2))
                    throw new Exception("floor 1 open doors");
              }
              layerSent=true;
           }
       }
       if(!layerSent)throw new Exception("missing floor snapshot");
   }
   if(r.Floor!=1 || !r.Symbols.ContainsKey(203))throw new Exception("floor after doors");
   if(r.Cleared.Count!=4||!r.GatesOpen||active.Any(p=>!p.SettlementStarted)||players.Except(active).Any(x=>x.SettlementStarted)||!r.CanEnter(first+4,DateTimeOffset.UtcNow))throw new Exception("gates not complete");
   foreach(var p in active)await Op(p,46);
   foreach(var p in leads)await Op(p,42);
   CheckMarks(new());
   if(players.Any(p=>p.Phase!="Town"))throw new Exception("gate return");
   Console.WriteLine($"PASS manual gates hard={hard} squads={leads.Length}");
   route=hard ? [100000350,100000353,100000354,100000358,100000357,100000374,100000359,100000360,100000361,100000362,100000365,100000366,100000372,100000369] : [100000238,100000239,100000240,100000245,100000246,100000261,100000262,100000263,100000264,100000267,100000268,100000274,100000269];
 }
 if(raid=="CosmoFiend"){
    await Op(leader,16,[..BitConverter.GetBytes(291100364u),0]);
    if(leader.Phase!="Town")throw new Exception("early Cosmo");
    var war=leader.CosmoFiend;
    if(players.Any(p=>p.Town!=57 || p.Area!=2))throw new Exception("Fiend War base");
    var field=typeof(CosmoFiendWarRun).GetField("Field",flags)!.GetValue(war)!;
    var hasFight=field.GetType().GetMethod("HasFight",flags)!;
    Task Step(GameSession p,byte area)=>Op(p,36,[..BitConverter.GetBytes(57u),area,130,1,44,1,5]);
    await Step(leader,27);
    if(leader.Area!=2)throw new Exception("Fiend War sector skip");
    async Task Advance(GameSession[] team,byte[] path){
      var captain=team[0];
      foreach(byte area in path){
        foreach(var p in team)await Step(p,area);
        if(team.Any(p=>p.Town!=57||p.Area!=area))throw new Exception($"Fiend War step to {area} from {captain.Area}");
        if(!(bool)hasFight.Invoke(field,[(int)area])!)continue;
        uint dungeon=291100334u+area;
        await Op(captain,16,[..BitConverter.GetBytes(dungeon),0]);
        foreach(var p in team)await Op(p,37);
        if(!Packets.IsBossRoom(captain.MapId) && Packets.TryGetBossRoomCoords(dungeon,out var x,out var y)){
          await Op(captain,45,x,y);
          foreach(var p in team)await Op(p,37);
        }
        if(team.Any(p=>p.DungeonId!=dungeon || p.MapId!=captain.MapId || p.Phase!="Dungeon"))
          throw new Exception($"Fiend War room {area}");
        foreach(var mob in Packets.BaseRoomMonsters(captain.MapId))await Op(captain,39,BitConverter.GetBytes((uint)mob.Item1));
        if(!war.Cleared.Contains(dungeon))throw new Exception($"Fiend War clear {area} map={captain.MapId}");
        foreach(var p in team)await Op(p,46);
        if(team.Any(p=>p.Phase!="Town" || p.Town!=57 || p.Area!=area))
          throw new Exception($"Fiend War return to {area}");
        foreach(var p in team)await Call("CompleteInitialTownAppearanceAsync",p.Stream,p,(ushort)35,new byte[7]);
      }
    }
    await Advance(players.Skip(groupSize).ToArray(),[3,6,10,9,14,15,14,19,20,24,27]);
    await Advance(players.Take(groupSize).ToArray(),[5,8,12,13,18,17,18,23,22,26,29,26,22,21,25,28]);
    if(!war.BasesOpen || war.Finished)throw new Exception("Fiend War centers");
    Console.WriteLine("PASS Fiend War adjacent movement, radar, turret, outposts, three centers and return");
    route=[291100339,291100364];
 }
 if(raid=="Prey"){
   var bird=typeof(PreyRun).GetField("Flight",flags)!.GetValue(leader.Prey)!;
   var stops=(Dictionary<int,uint>)bird.GetType().GetField("Stops",flags)!.GetValue(bird)!;
   if(!new[]{301,305,309,313}.All(i=>PreyRun.IsSanctuary(stops[i])) || stops.Count!=14 ||
      stops.Values.Distinct().Count()!=14)throw new Exception("invalid Prey circuit");
   foreach(var viewer in players){
     byte[] radarWire=((MemoryStream)viewer.Stream).ToArray();
     var radar=new Dictionary<int,int>();
     for(int i=0;i<radarWire.Length;i+=BitConverter.ToInt32(radarWire,i+3)){
       if(radarWire[i]!=0 || BitConverter.ToUInt16(radarWire,i+1)!=570)continue;
       for(int j=0;j<radarWire[i+16];j++)radar[BitConverter.ToInt32(radarWire,i+17+8*j)]=BitConverter.ToInt32(radarWire,i+21+8*j);
     }
     foreach(int station in Enumerable.Range(301,16)){
       int type=stops.GetValueOrDefault(station) switch{4993 or 4994=>1,4991 or 4992=>2,4988 or 4989 or 4990=>3,>=4995 and <=4998=>4,_=>0};
       if(radar.GetValueOrDefault(station+100,-1)!=type)throw new Exception($"Prey missing type at {station}");
     }
   }
   Console.WriteLine("PASS Prey all 16 radar types including empty and squad ping");
   foreach(var member in players){
     member.Peer=10000+member.Selected.Id;
     member.UdpEndpoint=new PartyUdp.UdpEndpoint(5,0x0100007f,0x0100007f,(ushort)(8000+member.Selected.Id),512);
   }
   route=stops.Where(e=>e.Key<=313).OrderBy(e=>e.Key).Select(e=>e.Value).Append(5003u).ToArray();
 }
 foreach(uint d in route){
  if(raid=="Prey" && d==5003){
    foreach(var viewer in players){
      byte[] bytes=((MemoryStream)viewer.Stream).ToArray();
      int snapshots=0,previous=-1;
      bool awaitingDungeons=false;
      var symbols=new Dictionary<int,int>();
      for(int i=0;i<bytes.Length;i+=BitConverter.ToInt32(bytes,i+3)){
        if(bytes[i]!=0)continue;
        int code=BitConverter.ToUInt16(bytes,i+1);
        if(code==570){
          symbols.Clear();
          for(int j=0;j<bytes[i+16];j++)
            symbols[BitConverter.ToInt32(bytes,i+17+8*j)]=BitConverter.ToInt32(bytes,i+21+8*j);
        }
        if(code==574 && bytes[i+16]==2){
          if(bytes[i+17]==1){
            if(previous!=570 || symbols.GetValueOrDefault(105)!=1 || symbols.GetValueOrDefault(106)!=1 ||
               symbols.GetValueOrDefault(202)!=10 || symbols.GetValueOrDefault(204)!=317 ||
               !new[]{5002,4999,5001,5003}.SequenceEqual(Enumerable.Range(317,4).Select(k=>symbols.GetValueOrDefault(k))) ||
               Enumerable.Range(301,16).Any(k=>symbols.GetValueOrDefault(k,-1)!=0 || symbols.GetValueOrDefault(k+100,-1)!=0))
              throw new Exception($"Prey stale radar before phase two for {viewer.Selected.Id}");
            awaitingDungeons=true;
            snapshots++;
          }else if(snapshots>0)throw new Exception("Prey phase regressed");
        }
        if(code==572 && awaitingDungeons){
          if(bytes[i+17]!=4)throw new Exception("Prey wrong phase two dungeon count");
          awaitingDungeons=false;
        }
        previous=code;
      }
      if(snapshots==0 || awaitingDungeons)throw new Exception("Prey missing phase two radar");
    }
    Console.WriteLine($"PASS Prey interior N570 -> N574 -> N572, no outer ring, viewers={players.Length}");
    long off=players[1].Stream.Length;
    await Op(leader,1634,Convert.FromHexString("01000000000000003D010000"));
    var ping=((MemoryStream)players[1].Stream).ToArray();
    if(ping.Length<=off || BitConverter.ToUInt16(ping,(int)off+1)!=1786 ||
       BitConverter.ToInt32(ping,(int)off+29)!=317)throw new Exception("Prey stage 2 Grand Garden ping");
    Console.WriteLine("PASS Prey stage two C1634 target 317");
  }
  if(raid=="Sirocco" && d is 100000261 or 100000359){
    var run=leader.Sirocco;
    if(!run.InBreak || players.Any(x=>x.SiroccoRewards.Length!=0))throw new Exception("phase 1 reward or break");
    await Op(players[1],658);
    if(!run.InBreak)throw new Exception("nonleader resume");
    await Op(leader,658);
    if(run.InBreak||run.Floor!=4||run.Phase!=2||players.Any(x=>x.RaidClockPhase!=1))throw new Exception("resume");
    foreach(var viewer in players){
      byte[] wire2=((MemoryStream)viewer.Stream).ToArray();bool layer=false,open=false;
      for(int ix=0;ix<wire2.Length;ix+=BitConverter.ToInt32(wire2,ix+3)){
        if(wire2[ix]!=0)continue;
        var code=BitConverter.ToUInt16(wire2,ix+1);
        if(code==570)for(int k=0;k<wire2[ix+16];k++){
          if(BitConverter.ToUInt32(wire2,ix+17+8*k)==201 && BitConverter.ToInt32(wire2,ix+21+8*k)==4)layer=true;
        }
        if(layer && code==572 && wire2[ix+17]==14){
          for(int k=0;k<14;k++)
            if(BitConverter.ToUInt32(wire2,ix+18+k*5)!=run.CoffinStart+k || wire2[ix+22+k*5]!=(k<4?0:2))
              throw new Exception("bad coffin state");
          open=true;
        }
      }
      if(!open)throw new Exception("missing coffin data");
    }
    Console.WriteLine("PASS shared phase 2 leader restart and maps");
  }
  if(raid=="Sirocco" && d is 100000239 or 100000353 && leader.Sirocco.Floor!=2)throw new Exception("floor 2");
  if(raid=="Sirocco" && d is 100000246 or 100000358 && leader.Sirocco.Floor!=3)throw new Exception("floor 3");
  bool final=d==route.Last();
  int squad=final?0:Array.IndexOf(route,d)%(edge&&raid=="Prey"?2:squads);
  if(raid=="CosmoFiend" && d==291100339)squad=1;
  if(raid=="Ozma" && d==100000610u)squad=1;
  if(raid=="Ozma" && d==100000608u)squad=0;
  bool disconnect=edge && final && raid=="CosmoFiend";
  var packed=players.Last();
  if(disconnect){
   foreach(var full in new[]{packed,players[3]}){
   var bag=CharStore.GetInventory(full.Selected);
   foreach(int slot in Enumerable.Range(3,342))if(!bag.Any(i=>i.Slot==slot))bag.Add((slot,3030,1));
   full.Selected=db.ApplyItemMove(full.Account,full.Selected.Id,null,bag,null,null)!;
   }
  }
  var active=players.Skip(groupSize*squad).Take(groupSize).ToArray();
  var beforeLanding=raid=="Prey"?players.ToDictionary(p=>p,p=>(int)p.Stream.Length):null;
  void CheckPreyLimit(uint dungeon,GameSession[] recipients,bool first){
    int limit=dungeon switch {4988 or 4989 or 4990=>240,5003=>420,_=>300};
    foreach(var p in players){
      var wire=((MemoryStream)p.Stream).ToArray();
      int count=0,last=-1;
      for(int pos=beforeLanding![p];pos<wire.Length;pos+=BitConverter.ToInt32(wire,pos+3)){
        if(wire[pos]!=0)continue;
        int code=BitConverter.ToUInt16(wire,pos+1);
        if(code==773){
          int seconds=BitConverter.ToInt32(wire,pos+16);
          if(!recipients.Contains(p) || BitConverter.ToInt32(wire,pos+3)!=20 ||
             seconds<limit-10 || seconds>limit || last>=0 && seconds>last)
            throw new Exception($"Prey N773 invalid char={p.Selected.Id} dungeon={dungeon} left={seconds}");
          last=seconds;
          count++;
        }
        if(code==30 && recipients.Contains(p) && last<0)throw new Exception("Prey N30 before dungeon limit");
      }
      if(count!=(recipients.Contains(p)?1:0))throw new Exception($"Prey N773 count={count} for {p.Selected.Id} d={dungeon}");
      beforeLanding[p]=wire.Length;
    }
    Console.WriteLine($"PASS Prey N773 before N30 dungeon={dungeon} limit={limit} viewers={recipients.Length} first={first}");
  }
  if(raid=="CosmoFiend" && d==291100339){
    foreach(uint world in new uint[]{291100339,291100364}){
      var side=world==291100339?active:players.Take(groupSize).ToArray();
      byte target=world==291100339?(byte)31:(byte)30;
      foreach(var member in side)await Op(member,36,[..BitConverter.GetBytes(57u),target,130,1,44,1,5]);
      if(side.Any(m=>m.Area!=target))throw new Exception("Fiend War world locked");
      await Op(side[0],16,[..BitConverter.GetBytes(world),0]);
      foreach(var member in side)await Op(member,37);
      if(!Packets.IsBossRoom(side[0].MapId)&&Packets.TryGetBossRoomCoords(world,out var x,out var y)){
        await Op(side[0],45,x,y);
        foreach(var member in side)await Op(member,37);
      }
      if(!Packets.IsBossRoom(side[0].MapId))throw new Exception("world boss");
    }
    var war=leader.CosmoFiend;
    var action=(int[])typeof(CosmoFiendWarRun).GetField("WorldAction",flags)!.GetValue(war)!;
    var boss=Packets.BaseRoomMonsters(active[0].MapId).First(m=>m.Item4==3);
    await Op(active[0],39,BitConverter.GetBytes((uint)boss.Item1));
    if(CosmoFiendWarRun.Worlds.Any(war.Cleared.Contains) || active.Any(p=>p.SettlementStarted))throw new Exception("Fiend War premature kill");
    for(int i=0;i<4;i++){
      int side=i%2;
      int planet=action[side];
      if(planet is <5 or >8)throw new Exception($"Fiend War planet {planet}");
      await Op(players[side*groupSize],1546,[..BitConverter.GetBytes(1),..BitConverter.GetBytes(planet)]);
      if(action[side]==planet)throw new Exception("Fiend War planet report ignored");
    }
    if(action.Any(v=>v!=9))throw new Exception("Fiend War not exposed");
    Console.WriteLine("PASS Fiend War blocked early kill, cleared four planets");
  }else if(raid!="CosmoFiend" || !final){
  if(raid=="Prey")await Fly(active,d);
  else await Op(active[0],16,[..BitConverter.GetBytes(d),0]);
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="DungeonSelect")){Console.WriteLine($"AUDIT blocked {d} {active[0].Phase} {active[0].DungeonId}");throw new Exception("route incomplete");}
  if(raid=="Prey"){
    // The first loader must have all its peers before N9 caches their endpoints,
    // even while the other three clients have yet to send C37.
    foreach(var s in (edge?active.Reverse():active)){
      int offset=(int)s.Stream.Length;
      await Op(s,37);
      byte[] buf=((MemoryStream)s.Stream).ToArray();
      int info=-1,endpoints=-1,party=-1,host=-1;
      for(int i=offset;i<buf.Length;i+=BitConverter.ToInt32(buf,i+3)){
        if(buf[i]!=0)continue;
        switch(BitConverter.ToUInt16(buf,i+1)){
          case 2:info=i;break;
          case 11:
            endpoints=i;
            int count=buf[i+16];
            if(count!=active.Length-1 || !Enumerable.Range(0,count)
                .Select(j=>(int)BitConverter.ToUInt16(buf,i+17+j*22)).Order()
                .SequenceEqual(active.Where(m=>m!=s).Select(m=>(int)m.Selected.Id).Order()))
                throw new Exception("Prey N11 incomplete or cross-party peers");
            break;
          case 9:party=i;break;
          case 26:host=i;break;
        }
      }
      if(info<0 || endpoints<=info || party<=endpoints || host<=party)
        throw new Exception($"Prey loader {s.Selected.Id} N2={info} N11={endpoints} N9={party} N26={host}");
    }
    Console.WriteLine($"PASS Prey each loader N2 -> N11 -> N9 -> N26 dungeon={d} reverse={edge}");
  }else foreach(var s in active)await Op(s,37);
  }
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="Dungeon"||s.MapId==0))throw new Exception("load");
  var lead=active[0];
  if(raid=="Sirocco"){
    CheckMarks(active.ToDictionary(p=>p.Selected.Id,p=>d));
    Console.WriteLine($"PASS N571 room={d} viewers={players.Length} members={active.Length}");
  }
  if(raid=="Prey"){
   CheckMarks(active.ToDictionary(p=>p.Selected.Id,p=>d));
   foreach(var viewer in players){
    var stream=((MemoryStream)viewer.Stream).ToArray();
    int members=-1,battle=-1,time=-1;
    for(int off=0;off<stream.Length;off+=BitConverter.ToInt32(stream,off+3)){
     if(stream[off]!=0)continue;
     switch(BitConverter.ToUInt16(stream,off+1)){
      case 752:members=off+16;break;
      case 621:battle=off+16;break;
      case 584:time=off+16;break;
     }
    }
    if(members<0 || BitConverter.ToUInt32(stream,members)!=players.Length ||
       Enumerable.Range(0,players.Length).Any(i=>stream[members+6+i*3]!=0))throw new Exception("Prey member state");
    if(battle<0 || stream[battle]!=1 || BitConverter.ToUInt16(stream,battle+1)!=squad+1 ||
       stream[battle+3]!=active.Length || !active.Select(p=>p.Selected.Id).Order().SequenceEqual(
       Enumerable.Range(0,active.Length).Select(i=>(int)BitConverter.ToUInt16(stream,battle+4+2*i)).Order()))
       throw new Exception($"Prey battle squad {squad+1} viewer={viewer.Selected.Id}");
    if(time<0 || BitConverter.ToUInt32(stream,time+1) is 0 or >3600)throw new Exception("Prey scene timer");
   }
   CheckPreyLimit(d,active,true);
   Console.WriteLine($"PASS Prey N752 N571 N621 N584 squad={squad+1} dungeon={d}");
  }
  if(raid=="Prey" && final && (!lead.Prey.NestEntered || !lead.Prey.CanEnter(400000043,DateTimeOffset.UtcNow)))throw new Exception("nest");
  if(final && edge && raid=="Prey"){
   await Fly(players.Skip(4).Take(4).ToArray(),4999);
   foreach(var other in players.Skip(4).Take(4))await Op(other,37);
   CheckPreyLimit(4999,players.Skip(4).Take(4).ToArray(),true);
   if(players[4].Phase!="Dungeon")throw new Exception("concurrent squad did not load");
  }
  var beforeFinal=players.ToDictionary(p=>p,p=>CharStore.GetInventory(p.Selected).ToArray());
  if(!Packets.IsBossRoom(lead.MapId)&&Packets.TryGetBossRoomCoords(d,out var bx,out var by)){
   await Op(lead,45,bx,by);
   foreach(var s in active)await Op(s,37);
   if(raid=="Prey")CheckPreyLimit(d,active,false);
  }
  if(raid=="Prey" && d==5003){
    var flight=typeof(PreyRun).GetField("Flight",flags)!.GetValue(lead.Prey)!;
    async Task Signal(GameSession sender,int key,int value,bool accepted){
     int offset=(int)sender.Stream.Length;
     await Op(sender,654,[..BitConverter.GetBytes(key),..BitConverter.GetBytes(value),0]);
     byte[] data=((MemoryStream)sender.Stream).ToArray();
     if(data[offset]!=1||BitConverter.ToUInt16(data,offset+1)!=654||(data[offset+16]==1)!=accepted)
      throw new Exception($"Prey C654 {key} accepted={accepted}");
    }
    await Signal(active[1],216,1,false);
    await Signal(lead,210,0,false);
    await Signal(lead,215,0,true);
    await Signal(lead,216,1,true);
    if(!(bool)flight.GetType().GetField("NestIncoming",flags)!.GetValue(flight)! || lead.Prey.Finished)
      throw new Exception("Prey C654 did not preserve encounter");
    Console.WriteLine("PASS Prey C654 215/216 restricted to nest leader, reject forged HP");
  }
  var monsters=Packets.BaseRoomMonsters(lead.MapId);
  if(raid=="Ozma" && d==100000610u){
    var z=lead.Ozma;
    int Hp()=>(int)typeof(OzmaRun).GetProperty("ThroneHp",flags).GetValue(z);
    Task Damage(uint value)=>Op(lead,654,[..BitConverter.GetBytes(234u),..BitConverter.GetBytes(value),0]);
    await Damage(2999);
    if(Hp()!=7001 || z.Unlocked.Contains(100000608u))throw new Exception("early side map");
    await Damage(3000);
    if(Hp()!=7000 || !z.CanEnter(100000608u,DateTimeOffset.UtcNow))throw new Exception("missing side map");
    await Damage(6000);
    var boss=monsters.First(m=>m.Item4==3);
    await Op(lead,39,[..BitConverter.GetBytes((uint)boss.Item1),..BitConverter.GetBytes((ushort)lead.Selected.Id)]);
    if(Hp()!=5000 || z.Finished || active.Any(p=>p.SettlementStarted))throw new Exception("locked throne cleared");
    Console.WriteLine("PASS Ozma shared hp, 70% unlock, 50% lock");
    // A second squad visits Astaros while the throne party stays in the room.
    continue;
  }
  // Players already back at camp can receive results as soon as the boss dies.
  var resultCursors=players.Select(p=>(int)p.Stream.Length).ToArray();
  foreach(var mob in monsters)await Op(lead,39,BitConverter.GetBytes((uint)mob.Item1));
  if(raid=="Prey" && d==5003){
    for(int v=0;v<players.Length;v++){
      var frame=((MemoryStream)players[v].Stream).ToArray();
      var symbols=new Dictionary<int,int>();
      for(int off=resultCursors[v];off<frame.Length;off+=BitConverter.ToInt32(frame,off+3)){
        if(frame[off]!=0||BitConverter.ToUInt16(frame,off+1)!=570)continue;
        for(int pos=off+17;pos<off+17+8*frame[off+16];pos+=8)
          symbols[BitConverter.ToInt32(frame,pos)]=BitConverter.ToInt32(frame,pos+4);
      }
      if(new[]{64,210,212,216,217,320}.Any(k=>symbols.GetValueOrDefault(k,-1)!=0))
         throw new Exception("Prey finished with stale nest symbols");
    }
    Console.WriteLine("PASS Prey final HP and nest state reset before draw for all viewers");
  }
  if(raid=="CosmoFiend" && !final){
    if(!leader.CosmoFiend.Cleared.Contains(d) || leader.CosmoFiend.Finished ||
       players.Any(p=>CharStore.GetDungeonCounts(p.Selected,DateTimeOffset.UtcNow).CosmoFiendWeekly!=0))
      throw new Exception("Fiend War single-world settlement");
    foreach(var p in active)await Op(p,46);
    Console.WriteLine("PASS Fiend War single world no settlement");
    continue;
  }
  int natural=active.Count(s=>s.SettlementStarted);
  if(natural!=active.Length){
   Console.WriteLine($"AUDIT GAP {raid} {d} boss={Packets.IsBossRoom(lead.MapId)} map={lead.MapId} mobs={monsters.Length} settled={natural}");
   throw new Exception("clear failed");
  }
  if(raid=="Sirocco" && (final || d==(hard?100000374u:100000246u))){
    var draw=typeof(GameSession).GetField("RaidDraw",flags)!.GetValue(lead)??throw new Exception("no Sirocco team draw");
    foreach(var member in active)await Op(member,46);
    await Op(lead,42);
    await CheckTeamTiming(draw,final?2:1,resultCursors);
    CheckMarks(new());
  }
  if(raid=="Sirocco" && !final && d==(hard?100000374u:100000246u)){
    foreach(var p in players){
      if(Qty(p.Selected,10316031)<1 || Qty(p.Selected,10316032)<1)throw new Exception("missing p1 petals");
      if(Qty(p.Selected,10308807)!=0)throw new Exception("p1 notyeong");
    }
    var before=players.ToDictionary(p=>p,p=>CharStore.GetInventory(p.Selected).Select(x=>(x.ItemId,x.Count)).OrderBy(x=>x.ItemId).ToArray());
    await FlipAll(players);
    foreach(var p in players)
      if(!before[p].SequenceEqual(CharStore.GetInventory(p.Selected).Select(x=>(x.ItemId,x.Count)).OrderBy(x=>x.ItemId)))
        throw new Exception("p1 duplicate payout");
    Console.WriteLine($"PASS Sirocco phase1 draw players={players.Length}");
  }
  if(raid=="Ozma" && !final && d==100000603){
    var drawField=typeof(GameSession).GetField("RaidDraw",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
    var draw=drawField.GetValue(active[0]);
    foreach(var p in players){
      if(drawField.GetValue(p)!=draw)throw new Exception("inconsistent Ozma stage 1 draw");
      if(draw==null || !(bool)draw.GetType().GetField("Deferred",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(draw)!)throw new Exception("missing deferred ozma p1 draw");
    }
    foreach(var member in active)await Op(member,46);
    await Op(active[0],42);
    await CheckTeamTiming(draw!,1,resultCursors);
    foreach(var p in players){
      if(drawField.GetValue(p)!=null)throw new Exception("ozma p1 draw not completed");
      if(Qty(p.Selected,490021192)<1 || Qty(p.Selected,490021193)<1)throw new Exception("missing ozma p1 orbs");
      if(Qty(p.Selected,10308807)!=0)throw new Exception("ozma p1 notyeong");
      expected[p][490021192]=Qty(p.Selected,490021192);
      expected[p][490021193]=Qty(p.Selected,490021193);
    }
    var before=players.ToDictionary(p=>p,p=>CharStore.GetInventory(p.Selected).Select(x=>(x.ItemId,x.Count)).OrderBy(x=>x.ItemId).ToArray());
    await FlipAll(players);
    foreach(var p in players)
      if(!before[p].SequenceEqual(CharStore.GetInventory(p.Selected).Select(x=>(x.ItemId,x.Count)).OrderBy(x=>x.ItemId)))
        throw new Exception("ozma p1 duplicate payout");
    Console.WriteLine($"PASS Ozma phase1 draw players={players.Length}");
  }
  if(raid=="Sirocco" && final){
    if(!hard && Field<System.Collections.IList>("_sales").Count!=0)throw new Exception("normal auction");
    if(players.Any(p=>p.Phase!="Town"))throw new Exception("not in town");
    await Op(players[0],651,0);
    foreach(var p in players){
       var inv=CharStore.GetInventory(p.Selected).ToArray();
       await Op(p,652,1,3);await Op(p,651,1);
       if(!inv.SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("repeat grant");
       var drawBytes=((MemoryStream)p.Stream).ToArray();int results=0,skip=0,lists=0;
       for(int off=0;off<drawBytes.Length;off+=BitConverter.ToInt32(drawBytes,off+3)){
           if(drawBytes[off]!=0)continue;
           switch(BitConverter.ToUInt16(drawBytes,off+1)){
             case 588:results++;break;
             case 586:
               if(BitConverter.ToInt32(drawBytes,off+3)!=16)throw new Exception("non-empty skip notice");
               skip++;break;
             case 587:if(drawBytes[off+17]==0)throw new Exception("empty reward list");lists++;break;
           }
       }
       if(results!=2||skip!=(p==players[0]?1:0)||lists!=3)throw new Exception($"draw {p.Selected.Id} {results}/{skip}/{lists}");
       if(!inv.Any(x=>x.ItemId==10316031))throw new Exception("no petals");
       if(Qty(p.Selected,10308807)!=200)throw new Exception($"notyeong {p.Selected.Id} {Qty(p.Selected,10308807)}");
       var account44=Packets.AccountMaterialInventory44(p.Selected);
       if(account44.Length<3||account44[0]!=44)throw new Exception("account44 header");
       int account44Count=BitConverter.ToUInt16(account44,1);
       bool account44Seen=false;
       for(int rowIdx=0;rowIdx<account44Count;rowIdx++){
         int rowPos=3+rowIdx*153;
         if(rowPos+10>account44.Length)throw new Exception("account44 truncated");
         int slot=BitConverter.ToUInt16(account44,rowPos);
         long itemId=BitConverter.ToUInt32(account44,rowPos+2);
         long itemCount=BitConverter.ToUInt32(account44,rowPos+6);
         if(itemId==10308807){if(itemCount!=200||slot>=24)throw new Exception($"account44 notyeong {slot}/{itemCount}");account44Seen=true;}
       }
       if(!account44Seen)throw new Exception("missing notyeong in list44");
       var main13=Packets.ItemMain13(0,CharStore.GetInventory(p.Selected));
       int main13Count=BitConverter.ToUInt16(main13,3);
       for(int mainIdx=0;mainIdx<main13Count;mainIdx++){
         int mainPos=5+mainIdx*153;
         if(BitConverter.ToUInt32(main13,mainPos+2)==10308807)throw new Exception("notyeong duplicated in list0");
       }
       foreach(var x in inv.Where(x=>x.ItemId!=ticket))expected[p][(uint)x.ItemId]=x.Count;
    }
    Console.WriteLine($"PASS joint draw players={players.Length}");
    continue;
  }
  if(final){
   foreach(var s in active)await Op(s,46);
   if(raid is "Ozma" or "Prey"){
    var drawField=typeof(GameSession).GetField("RaidDraw",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
    var pending=players.Select(p=>drawField.GetValue(p)).FirstOrDefault(d=>d!=null);
    if(pending==null)throw new Exception("missing deferred Ozma stage 2 draw");
    await Op(active[0],42);
    if(raid=="Prey"){
     foreach(var p in players){
      if(p.Phase!="Town" || p.Town!=59 || p.Area!=2)throw new Exception($"Prey return {p.Selected.Id} {p.Phase} {p.Town}/{p.Area}");
      // Native V34 C36 captured after the final town switch and before C35.
      await Op(p,36,Convert.FromHexString("3B000000038C04B000053B00000002000000000000"));
      if(p.Town!=59 || p.Area!=2)throw new Exception("Prey reboarded after final C42");
     }
    }
    await CheckTeamTiming(pending,2,resultCursors);
    if(raid=="Prey"){
     foreach(var p in players){
      foreach(byte gate in new byte[]{3,4,5}){
       await Op(p,36,[..BitConverter.GetBytes(59u),gate,140,4,176,0,5]);
       if(p.Town!=59 || p.Area!=2)throw new Exception("Prey reboarded after cards");
      }
     }
     Console.WriteLine($"PASS Prey all {players.Length} landed in 59/2, late boarding and closed gates blocked");
    }
   }
   if(raid=="CosmoFiend"){
    var warDraw=typeof(GameSession).GetField("RaidDraw",flags)!.GetValue(active[0]);
    if(warDraw==null)throw new Exception("missing deferred Fiend War draw");
    await Op(active[0],42);
    await Op(players[groupSize],42);
    await CheckTeamTiming(warDraw,1,resultCursors);
   }
   await FlipAll(players);
   foreach(var p in players){
    bool nonparticipant=raid=="Prey" && edge && p.Selected.Id>8;
    if(nonparticipant){
     if(!beforeFinal[p].SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("Prey nonparticipant reward");
     continue;
    }
    if(disconnect && p.Selected.Id==4){
     if(!p.Selected.StateJson.Contains("raid_pending"))throw new Exception("full active bag");
     continue;
    }
    if(disconnect && p==packed){
     if(!p.Selected.StateJson.Contains("raid_pending"))throw new Exception("missing full bag reserve");
     p.Selected=db.ApplyItemMove(p.Account,p.Selected.Id,null,CharStore.GetInventory(p.Selected).Where(i=>i.ItemId!=3030).ToList(),null,null)!;
     await Call("SelectBurstAsync",p.Stream,p);
     var restored=CharStore.GetInventory(p.Selected);
     await Call("SelectBurstAsync",p.Stream,p);
     if(!restored.SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("full bag repeated");
    }
    var afterInv=CharStore.GetInventory(p.Selected);
    var beforeQty=beforeFinal[p].GroupBy(x=>x.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Count));
    var gained=afterInv.GroupBy(x=>x.ItemId).Select(g=>(item:(uint)g.Key,qty:g.Sum(x=>x.Count)-beforeQty.GetValueOrDefault(g.Key))).Where(x=>x.qty>0).ToArray();
    var required=raid switch{"CosmoFiend"=>10309041u,"Prey"=>10308559u,_=>490021192u};
    if(!gained.Any(x=>x.item==required && x.qty>0))throw new Exception($"missing flip loot {p.Selected.Id}");
    if(!gained.Any(x=>x.item==10308807 && x.qty>0))throw new Exception($"missing notyeong {p.Selected.Id}");
    foreach(var x in gained)expected[p][x.item]=expected[p].GetValueOrDefault(x.item)+x.qty;
   }
   foreach(var s in active){await Op(s,69);await Op(s,70);}
   Console.WriteLine($"PASS unified flip {raid} players={players.Length}");
  }
  long leaderGold=CharStore.GetGold(leader.Selected);
  if(disconnect){
   var missing=active[0];
   missing.Stream=null;
   await Call("ClearPartyOnDisconnectAsync",missing);
   online.TryRemove(missing.Selected.Id,out _);
   active=active.Skip(1).ToArray();
  }
  if(!((raid is "CosmoFiend" or "Prey") && final) && (raid!="Ozma" || (!final && d!=100000603u)) && !(raid=="Sirocco" && d is 100000374u or 100000246u))await Op(active[0],42);
  if(raid=="Ozma")await ConfirmTown();
  if(raid=="Sirocco")CheckMarks(new());
  if(active.Any(s=>s.Phase!="Town")){Console.WriteLine("AUDIT return failed "+active[0].Phase);throw new Exception("route incomplete");}
  if(disconnect){
   var delayed=active.Last();
   delayed.Selected=db.ApplyItemMove(delayed.Account,delayed.Selected.Id,null,CharStore.GetInventory(delayed.Selected).Where(i=>i.ItemId!=3030).ToList(),null,null)!;
   await Call("SelectBurstAsync",delayed.Stream,delayed);
   var delayedQty=beforeFinal[delayed].GroupBy(x=>x.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Count));
   foreach(var g in CharStore.GetInventory(delayed.Selected).GroupBy(x=>x.ItemId)){
    var delta=g.Sum(x=>x.Count)-delayedQty.GetValueOrDefault(g.Key);
    if(delta>0)expected[delayed][(uint)g.Key]=expected[delayed].GetValueOrDefault((uint)g.Key)+delta;
   }
   var p=new GameSession{Authed=true,Account=leader.Account,Phase="Town",Selected=db.FindCharacter(1),Stream=new MemoryStream(),GamePort=port,Town=1,Area=1};
   online[1]=p;
   await Call("SelectBurstAsync",p.Stream,p);
   await Call("SelectBurstAsync",p.Stream,p);
   if(CharStore.GetGold(p.Selected)!=leaderGold)throw new Exception("reconnect gold");
   if(!CharStore.GetInventory(p.Selected).Any(i=>i.ItemId==10309041))throw new Exception("reconnect missing loot");
  }
  if(final && online.Values.Any(p=>p.SpecialRunKind!=0 || p.SpecialRunMembers!=0 || p.SpecialRunPartyId!=0 || p.Phase!=(disconnect && (p.Selected.Id is 1 or 4||p==packed)?"Selected":"Town")))throw new Exception("stuck after exit");
  if(disconnect)Console.WriteLine("AUDIT PASS full bag, leader disconnect, reconnect twice, survivor cards and exit");
  if(final)Console.WriteLine($"AUDIT remaining={online.Values.Count(s=>s.SpecialRunKind!=0)}");
 }
 var reload=new CharStore(cfg,log,dir);
 var mismatch=expected.Count(e=>e.Value.Any(t=>Qty(reload.FindCharacter(e.Key.Selected.Id),t.Key)!=t.Value));
 Console.WriteLine($"AUDIT {raid} {n} mismatch={mismatch} otherTeamsWithLoot={players.Skip(4).Count(s=>CharStore.GetInventory(reload.FindCharacter(s.Selected.Id)).Any(x=>x.ItemId!=ticket))}");
 foreach(var p in players){
  var row=reload.FindCharacter(p.Selected.Id);
  if(row.StateJson.Contains("raid_pending")||Qty(row,ticket)!=1)throw new Exception($"pending or wrong cost id={p.Selected.Id} pending={row.StateJson.Contains("raid_pending")} ticket={Qty(row,ticket)}");
  var c=CharStore.GetDungeonCounts(row,DateTimeOffset.UtcNow);
  var clears=raid switch{"Ozma"=>c.OzmaWeekly,"Prey"=>c.PreyWeekly,"Sirocco"=>c.SiroccoRaidWeekly,_=>c.CosmoFiendWeekly};
  if(clears!=1)throw new Exception($"quota {p.Selected.Id} {clears}");
 }
 if(mismatch!=0)throw new Exception("persisted loot mismatch");
 Console.WriteLine($"PASS linked {raid} n={n} squads={squads}");
 if(n==2 && raid=="Ozma"){
    var bytes=((MemoryStream)players[1].Stream).ToArray();
    for(int i=0;i<bytes.Length;i+=BitConverter.ToInt32(bytes,i+3)){
       int size=BitConverter.ToInt32(bytes,i+3);
       int code=BitConverter.ToUInt16(bytes,i+1);
       if(bytes[i]==0 && code is 587 or 588)
         Console.WriteLine($"RESULT {code} {Convert.ToHexString(bytes,i+16,size-16)}");
    }
 }
 if(Environment.ExitCode==0 && online.Values.Any(s=>s.SpecialRunKind!=0))Environment.ExitCode=2;
}catch(Exception e){Environment.ExitCode=1;Console.WriteLine($"AUDIT ERROR {raid} {n} {e}");}
}
