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
bool edge=args.Contains("--edge");
bool split=args.Contains("--split");
bool duo=split || args.Contains("--duo");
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
 foreach(var other in new uint[]{100000269,100000270,100000271}.Where(x=>x!=target))
    if(!run.MarkCleared(other,next)||run.Finished||run.MarkCleared(other,next))throw new Exception("premature coffin");
 if(!run.MarkCleared(target,next) || !run.Finished || run.MarkCleared(target,next))throw new Exception("true coffin");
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
var credit=new PreyRun(1,DateTimeOffset.UtcNow);
credit.MarkCleared(400000032,1,DateTimeOffset.UtcNow);
credit.MarkCleared(400000032,1,DateTimeOffset.UtcNow);
if(credit.ClearedP1ByChar[1]!=1)throw new Exception("Prey duplicate credit");
foreach(var (raid,max,ticket,baseRoute) in new (string,int,long,uint[])[]{
 ("Ozma",12,OzmaRun.EntryCostItem,[100000592,100000594,100000596,100000599,100000601,100000604,100000603,100000610,100000611,100000608,100000612]),
 ("Prey",12,PreyRun.EntryCostItem,[400000032,400000033,400000034,400000035,400000036,400000037,400000039,400000040,400000041,400000042,400000046]),
 ("Sirocco",16,SiroccoDungeons.EntryCostItem,[100000231,100000232,100000233,100000234,100000246,100000274,100000270,100000271,100000269]),
 ("CosmoFiend",8,CosmoFiendWarRun.EntryCostItem,[291100340,291100341,291100364])
})
foreach(var n in duo?new[]{2}:new[]{4,max}){
if(args.Any(x=>x.StartsWith("--only=")) && !args.Contains("--only="+raid))continue;
int groupSize=duo?(split?1:2):4;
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
 var players=chars.Select(c=>new GameSession{Authed=true,Account=c.AccountId,Phase="Town",Selected=db.FindCharacter(c.Id),Stream=new MemoryStream(),GamePort=port,Town=1}).ToArray();
 foreach(var s in players)online[s.Selected.Id]=s;
 Task Call(string m,params object[] a)=>(Task)typeof(GameServer).GetMethod(m,flags).Invoke(game,a);
 Task Op(GameSession s,ushort op,params byte[] body)=>Call("DispatchAsync",s.Stream,s,"fixture",op,body);
 long Qty(CharRow r,long item)=>CharStore.GetInventory(r).Where(x=>x.ItemId==item).Sum(x=>x.Count);
 var leader=players[0];
 byte raidType=raid switch{"Ozma"=>7,"Prey"=>3,"Sirocco"=>6,_=>2};
 async Task CheckLobby(GameSession viewer,int expected){
  var start=(int)viewer.Stream.Length;
  viewer.EntryQuestSyncPending=true;
  await Call("CompleteEntryQuestSyncAsync",viewer.Stream,viewer);
  var data=((MemoryStream)viewer.Stream).ToArray();
  var packets=new List<int>();
  for(int pos=start;pos<data.Length;pos+=BitConverter.ToInt32(data,pos+3)){
   var op=BitConverter.ToUInt16(data,pos+1);
   if(data[pos]==1 && op==34)throw new Exception("replayed quest turn-in at entry");
   if(data[pos]==0 && op==342){
    var flags342=Wire.ZlibDecompress(data[(pos+16)..(pos+BitConverter.ToInt32(data,pos+3))]);
    foreach(int id in new[]{8672,8935,12312,12422})if(flags342[4+id]!=1)throw new Exception("lost raid gate");
    packets.Add(op);
   }
   if(data[pos]!=0 || op is not (1220 or 577 or 579))continue;
   packets.Add(op);
   if(op==577 && BitConverter.ToInt32(data,pos+16)!=expected)throw new Exception("raid directory count");
  }
  if(!packets.SequenceEqual(new[]{342,1220,577,579}))throw new Exception("raid entry lists");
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
        if(System.Text.Encoding.ASCII.GetString(reply,pos+7,len)!="hero"+id||reply[pos+17+len]!=100)throw new Exception("raid-info name/level");
        if(reply[pos+2]!=(byte)(lobby.Id>>24) || reply[pos+16+len]!=100 || reply[pos+9+len]!=1+(id-1)/4 || reply[pos+10+len]!=(id-1)%4)
            throw new Exception($"raid-info level/squad/seat for {id}");
        if(reply[pos+33+len]!=(raid=="Prey"?10*(1+(id-1)/4)+(id-1)%4+1:0))throw new Exception("prey seat");
        pos+=70+len;
    }
    if(kind!=1){if(BitConverter.ToUInt32(reply,pos)!=lobby.Id)throw new Exception("object");pos+=29;Member(1);}
    if(kind!=0){if(reply[pos++]!=expected)throw new Exception("count");for(int j=1;j<=expected;j++)Member(j);}
    if(pos!=reply.Length)throw new Exception("trailing data");
 }
 await CheckInfo(leader,0,1);await CheckInfo(leader,1,1);await CheckInfo(leader,2,1);
 var applicant=players[1];
 await CheckInfo(applicant,1,1);
 await Op(applicant,650,0);
 var application=Convert.FromHexString("01710100010108000000472700");
 application[0]=(byte)(lobby.Id>>24);application[1]=(byte)(lobby.Id>>16);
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
 await Op(leader,11,2,0,10,0,0,0,0);
 if(applicant.Anton!=lobby||applicant.PartyId==0)throw new Exception("application approval");
 Console.WriteLine($"PASS C814 {raid} {Convert.ToHexString(application)} preview, reject and approve");
 foreach(var target in players.Skip(2)){
  byte[] invite=new byte[13];invite[0]=(byte)target.Selected.Id;invite[2]=10;
  await Call("HandleRaidInviteAsync",leader,invite);
  await Call("HandleRaidReplyAsync",target.Stream,target,new byte[]{1,0,10,0,0,0,0});
  if(target.Anton!=lobby||target.PartyId==0)throw new Exception($"Invite {target.Selected.Id}");
 }
 await CheckCosts(n);await CheckInfo(players.Last(),1,n);await CheckInfo(leader,2,n);
 if(split){
    byte[] seat=new byte[12];seat[0]=(byte)(raid=="Prey"?2:0);seat[4]=2;seat[8]=(byte)(raid=="Prey"?21:2);
    await Op(leader,661,seat);
    if(leader.PartyId==players[1].PartyId || players[1].PartyId==0)throw new Exception("split seats");
 }
 Console.WriteLine($"PASS raid roster {raid} {n}");
 Console.WriteLine($"AUDIT {raid} {n} squads={string.Join(",",players.GroupBy(s=>s.PartyId).Select(g=>g.Count()))}");
 Task Start()=>Call("Start"+raid+(raid=="CosmoFiend"?"War":"Raid")+"Async",leader.Stream,leader,Array.Empty<byte>(),(ushort)667);
 var last=players.Last();
 last.Selected=db.ApplyItemMove(last.Account,last.Selected.Id,null,[],null,null)!;
 await Start();
 if(players.Any(p=>p.SpecialRunKind!=0||Qty(db.FindCharacter(p.Selected.Id),ticket)!=(p==last?0:2)))throw new Exception("partial charge");
 last.Selected=db.AddInventoryItem(last.Account,last.Selected.Id,ticket,2).Row!;
 var beforeStart=players.ToDictionary(p=>p,p=>(int)p.Stream.Length);
 await Op(leader,658);
 foreach(var p in players){
  var data=((MemoryStream)p.Stream).ToArray();
  int state=-1,timer=-1,remain=-1,full=-1,bound=-1,afterMap=-1;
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
    case 574:state=i;break;
    case 583:timer=i;break;
    case 584:remain=i;break;
   }
  }
  if(raidType==6 && afterMap<=remain)throw new Exception("no map roster after clock");
  if(raidType is 6 or 7 && !(full>=0 && bound>full && state>bound))throw new Exception("bind order");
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
 if(raidType is 6 or 7){
   foreach(byte action in new byte[]{0,1}){
     byte[] cmd=[action,0,0,0,7,0,0,0,2,0,0,0];
     var offsets=players.ToDictionary(x=>x,x=>(int)x.Stream.Length);
     await Op(leader,1634,cmd);
     foreach(var x in players){
       byte[] bytes=((MemoryStream)x.Stream).ToArray();
       int noticeAt=offsets[x];
       if(x==leader)noticeAt+=BitConverter.ToInt32(bytes,noticeAt+3);
       byte[] notice=[raidType,1,0,0,0,..cmd];
       if(bytes[noticeAt]!=0 || BitConverter.ToUInt16(bytes,noticeAt+1)!=1786 ||
          !bytes.Skip(noticeAt+16).Take(17).SequenceEqual(notice))throw new Exception("marker notice");
     }
   }
   var end=leader.Stream.Length;
   await Op(players[1],1634,new byte[12]);
   if(leader.Stream.Length!=end)throw new Exception("unauthorized marker");
   Console.WriteLine($"PASS marker {raid} players={n}");
 }
 Console.WriteLine($"PASS clock {raid} players={n}");
 await Start();
 await Start();
 Console.WriteLine($"AUDIT {raid} {n} started={players.Count(s=>s.SpecialRunKind!=0)} paid={players.Count(s=>Qty(s.Selected,ticket)==1)}");
 if(players.Any(s=>s.SpecialRunKind==0||Qty(s.Selected,ticket)!=1))throw new Exception("start/cost");
 var expected=players.ToDictionary(s=>s,s=>new Dictionary<uint,long>());

 async Task<JsonElement> Support(bool? value=null,string key=null)=>
     JsonSerializer.SerializeToElement(await game.TestRaidLinkAsync(leader.Selected.Id,value,key));
 var info=await Support();
 if(info.GetProperty("enabled").GetBoolean())throw new Exception("not opt-in");
 var token=info.GetProperty("instance").GetString();
 bool assisted=duo && (raid!="CosmoFiend"||!split) || !duo && n==4 && (raid=="Sirocco"||raid=="CosmoFiend");
 if(assisted || duo){
   try{await Support(true,"stale");throw new Exception("accepted stale instance");}catch(InvalidDataException){}
   int capacity=raid=="Sirocco"?16:raid=="CosmoFiend"?8:12;
   var offsets=players.Select(p=>(int)p.Stream.Length).ToArray();
   var enabled=await Support(true,token);
   if(enabled.GetProperty("simulated").GetInt32()!=capacity-n)throw new Exception("display count");
   int visible=raid=="Sirocco"?n:capacity;
   byte[] common=null;
   foreach(var p in players){
     var ms=(MemoryStream)p.Stream;
     int off=offsets[Array.IndexOf(players,p)];
     var data=ms.ToArray();
     if(BitConverter.ToUInt16(data,off+1)!=578 || BitConverter.ToInt32(data,off+20)!=3 || data[off+24]!=visible)
       throw new Exception("display broadcast");
     var list=data[(off+24)..(off+BitConverter.ToInt32(data,off+3))];
     if(common!=null && !list.SequenceEqual(common))throw new Exception("different roster");
     common=list;
     int pos=1;
     HashSet<int> ids=new(),seats=new();
     for(int j=0;j<visible;j++){
       int id=BitConverter.ToUInt16(list,pos),len=BitConverter.ToInt32(list,pos+3);
       int squad=list[pos+9+len],seat=list[pos+10+len];
       if(!ids.Add(id)||!seats.Add(4*squad+seat)||seat>=4||squad<1||squad>capacity/4 ||
          list[pos+2]!=(byte)(lobby.Id>>24)||list[pos+16+len]!=100)throw new Exception("invalid display seat");
       if(j<n ? id!=j+1 : db.FindCharacter(id)!=null)throw new Exception("display identity");
       pos+=70+len;
     }
     if(pos!=list.Length || p.SpecialRunMembers!=groupSize)throw new Exception("party changed");
     int detail=(int)ms.Length;
     await Op(p,1353,[1,..BitConverter.GetBytes(lobby.Id)]);
     if(!list.SequenceEqual(ms.ToArray()[(detail+22)..]))throw new Exception("detail reverted");
   }
   await game.TestRaidLinkAsync(players[1].Selected.Id,instance:token,sync:true);
   if(players.Any(p=>Qty(p.Selected,ticket)!=1))throw new Exception("repeat charge");
   Console.WriteLine($"PASS visible {raid} real={n} simulated={capacity-n} "+enabled.GetProperty("formation"));
   var other=JsonSerializer.SerializeToElement(await game.TestRaidLinkAsync(players[1].Selected.Id));
   if(!other.GetProperty("enabled").GetBoolean())throw new Exception("not shared");
   var disabled=(int)leader.Stream.Length;
   await Support(false,token);
   if(((MemoryStream)leader.Stream).ToArray()[disabled+24]!=n)throw new Exception("display removal");
   await Support(true,token);
 }
  void CheckMarks(Dictionary<int,uint> expected){
    foreach(var viewer in players){
      var bytes=((MemoryStream)viewer.Stream).ToArray();
      var marks=new Dictionary<int,uint>();
      for(int off=0;off<bytes.Length;off+=BitConverter.ToInt32(bytes,off+3)){
        if(bytes[off]!=0 || BitConverter.ToUInt16(bytes,off+1)!=571)continue;
        int who=BitConverter.ToUInt16(bytes,off+23);
        if(bytes[off+21]!=0)marks[who]=BitConverter.ToUInt32(bytes,off+17);
        else marks.Remove(who);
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
   bool town=args.Contains("--town");
   var active=town?players.Take(groupSize).ToArray():players;
   var leads=active.Chunk(groupSize).Select(g=>g[0]).ToArray();
   var preview=(await Support()).GetProperty("doors");
   for(int k=0;k<4;k++)if(preview[k].GetProperty("balls").GetInt32()!=r.GateRank(first+(uint)k) ||
       preview[k].GetProperty("canKill").GetBoolean())throw new Exception("bad preview");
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
          try{await game.TestClearRoomNowAsync(group[0].Selected.Id);throw new Exception("killed controller");}
          catch(InvalidDataException e) when(e.Message.Contains("魔力炮")){}
          var gunner=group.Last();
          var beforeWave=gunner.MapId;
          var infoWave=JsonSerializer.SerializeToElement(await game.TestCannonWaveAsync(gunner.Selected.Id,false,""));
          try{await game.TestCannonWaveAsync(gunner.Selected.Id,true,"stale");throw new Exception("stale wave");}catch(InvalidDataException){}
          await game.TestCannonWaveAsync(gunner.Selected.Id,true,infoWave.GetProperty("token").GetString());
          if(gunner.MapId!=beforeWave || gunner.SettlementStarted || gunner.KilledByMap.GetValueOrDefault(beforeWave)?.Count>0)
              throw new Exception("wave touched controller");
          Console.WriteLine("PASS cannon wave controller preserved");
          await game.TestSkipSiroccoCannonAsync(group.Last().Selected.Id);
          foreach(var p in group)await Op(p,37);
       }
       var dl=SiroccoDungeons.Find(group[0].DungeonId);
       var boss=dl.Rooms.First(a=>a.Id==dl.Boss);
       if(assisted){
          if(i==0){
              var p=group[0];
              var beforeGate=p.MapId;
              var mobs=Packets.BaseRoomMonsters(beforeGate).Where(m=>m.Item5!=1).ToArray();
              for(int j=0;j<mobs.Length;j++){
                 if(p.MapId!=beforeGate)throw new Exception("early gate");
                 await Op(p,39,[..BitConverter.GetBytes((uint)mobs[j].Item1),..BitConverter.GetBytes((ushort)p.Selected.Id)]);
              }
              Console.WriteLine($"PASS natural gate {beforeGate} mobs={mobs.Length} target={p.MapId}");
          }else await game.TestClearRoomNowAsync(group.Last().Selected.Id);
          if(group.Any(p=>p.MapId!=dl.Boss))throw new Exception("gate closed after clear");
       }else await Op(group[0],45,(byte)boss.X,(byte)boss.Y);
       foreach(var p in group)await Op(p,37);
       if(group.Any(p=>p.MapId!=dl.Boss || p.SettlementStarted))throw new Exception("boss load");
   }
   Task Signal(GameSession p)=>Op(p,654,[..BitConverter.GetBytes(203u+p.DungeonId-first),1,0,0,0,0]);
   var sorted=leads.OrderBy(p=>r.GateRank(p.DungeonId)).ToArray();
   if(sorted.Length>1){
     await Signal(sorted.Last());
     if(r.ResetCount!=1||r.GatesOpen||players.Any(p=>p.SettlementStarted))throw new Exception("wrong order");
     if(assisted){
       await Support(false,token);
       await Signal(sorted[0]);
       if(r.GateProgress!=0||r.GatesOpen)throw new Exception("toggle off ignored");
       await Support(true,token);
     }
   }
   if(r.GateProgress!=0)throw new Exception("unexpected auto door");
   async Task Manual(int number,string key)=>await game.TestRaidLinkAsync(leader.Selected.Id,instance:key,door:number);
   async Task Reject(int number,string key){
       int before=r.GateProgress;
       try{await Manual(number,key);throw new Exception("accepted bad door");}catch(InvalidDataException){}
       if(r.GateProgress!=before)throw new Exception("door changed");
   }
   await Reject(1,token);
   await Reject(5,token);
   await Reject((int)(r.NextGate-first)+1,"stale");
   for(int step=0;step<4;step++){
       int number=(int)(r.NextGate-first)+1;
       var p=sorted.FirstOrDefault(x=>x.DungeonId==r.NextGate);
       var doors=(await Support()).GetProperty("doors");
       if(doors[number-1].GetProperty("canKill").GetBoolean()!=(p==null))throw new Exception("wrong button");
       await Reject(number%4+1,token);
       if(p==null)await Manual(number,token);
       else if(assisted)await game.TestClearRoomNowAsync(p.Selected.Id);
       else await Signal(p);
       if(r.GateProgress!=step+1 || (step<3 && players.Any(x=>x.SettlementStarted)))throw new Exception("manual progress");
       await Reject(number,token);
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
   if((await Support()).GetProperty("assisted").GetArrayLength()!=4-leads.Length)throw new Exception("gate assistance");
   foreach(var p in active)await Op(p,46);
   foreach(var p in leads)await Op(p,42);
   CheckMarks(new());
   if(players.Any(p=>p.Phase!="Town"))throw new Exception("gate return");
   Console.WriteLine($"PASS manual gates hard={hard} squads={leads.Length} assisted={4-leads.Length} town={town}");
   route=hard ? [100000350,100000351,100000352,100000358,100000357,100000550,100000359,100000360,100000361,100000362,100000365,100000366,100000372,100000369,100000368,100000367] : [100000238,100000239,100000240,100000245,100000246,100000261,100000262,100000263,100000264,100000267,100000268,100000274,100000270,100000271,100000269];
 }
 if(raid=="CosmoFiend"){
    await Op(leader,16,[..BitConverter.GetBytes(291100364u),0]);
    if(leader.Phase!="Town")throw new Exception("early Cosmo");
    route=assisted?[291100361,291100362,291100364]:[291100361,291100362,291100363,291100339,291100364];
 }
 if(assisted && raid=="Ozma")route=split?[100000594,100000604,100000596,100000603,100000610,100000611,100000612]:[100000594,100000596,100000610,100000611,100000612];
 if(assisted && raid=="Prey")route=split?[400000032,400000033,400000039,400000040,400000041,400000046]:[400000039,400000040,400000046];
 foreach(uint d in route){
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
  if(raid=="Sirocco" && d is 100000239 or 100000351 && leader.Sirocco.Floor!=2)throw new Exception("floor 2");
  if(raid=="Sirocco" && d is 100000246 or 100000358 && leader.Sirocco.Floor!=3)throw new Exception("floor 3");
  bool final=d==route.Last();
  int squad=final?0:Array.IndexOf(route,d)%(edge&&raid=="Prey"?2:squads);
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
  if(raid=="CosmoFiend" && !assisted && d==291100339){
    foreach(uint world in new uint[]{291100339,291100364}){
      var side=world==291100339?active:players.Take(groupSize).ToArray();
      await Op(side[0],16,[..BitConverter.GetBytes(world),0]);
      foreach(var member in side)await Op(member,37);
      if(!Packets.IsBossRoom(side[0].MapId)&&Packets.TryGetBossRoomCoords(world,out var x,out var y)){
        await Op(side[0],45,x,y);
        foreach(var member in side)await Op(member,37);
      }
      if(!Packets.IsBossRoom(side[0].MapId))throw new Exception("world boss");
      if(world==291100339){
        try{await game.TestClearRoomNowAsync(side[0].Selected.Id);throw new Exception("solo world cleared");}
        catch(InvalidDataException e) when(e.Message.Contains("罗什")){}
      }
    }
  }else if(raid!="CosmoFiend" || assisted || !final){
  await Op(active[0],16,[..BitConverter.GetBytes(d),0]);
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="DungeonSelect")){Console.WriteLine($"AUDIT blocked {d} {active[0].Phase} {active[0].DungeonId}");throw new Exception("route incomplete");}
  foreach(var s in active)await Op(s,37);
  }
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="Dungeon"||s.MapId==0))throw new Exception("load");
  var lead=active[0];
  if(raid=="Sirocco"){
    CheckMarks(active.ToDictionary(p=>p.Selected.Id,p=>d));
    Console.WriteLine($"PASS N571 room={d} viewers={players.Length} members={active.Length}");
  }
  if(raid=="Prey" && final && (!lead.Prey.NestEntered || !lead.Prey.CanEnter(400000043,DateTimeOffset.UtcNow)))throw new Exception("nest");
  if(final && assisted && raid!="Sirocco" && (await Support()).GetProperty("assisted").GetArrayLength()==0)throw new Exception("no virtual objective");
  if(final && edge && raid=="Prey"){
   await Op(players[4],16,[..BitConverter.GetBytes(400000046u),0]);
   foreach(var other in players.Skip(4).Take(4))await Op(other,37);
   if(players[4].Phase!="Dungeon")throw new Exception("concurrent squad did not load");
  }
  var beforeFinal=players.ToDictionary(p=>p,p=>CharStore.GetInventory(p.Selected).ToArray());
  if(!Packets.IsBossRoom(lead.MapId)&&Packets.TryGetBossRoomCoords(d,out var bx,out var by)){
   await Op(lead,45,bx,by);
   foreach(var s in active)await Op(s,37);
  }
  var monsters=Packets.BaseRoomMonsters(lead.MapId);
  if(n<=4)await game.TestClearRoomNowAsync(active.Last().Selected.Id);
  else foreach(var mob in monsters)await Op(lead,39,BitConverter.GetBytes((uint)mob.Item1));
  int natural=active.Count(s=>s.SettlementStarted);
  if(natural!=active.Length){
   Console.WriteLine($"AUDIT GAP {raid} {d} boss={Packets.IsBossRoom(lead.MapId)} map={lead.MapId} mobs={monsters.Length} settled={natural}");
   throw new Exception("clear failed");
  }
  if(raid=="Sirocco" && final){
    foreach(var p in active)await Op(p,46);
    await Op(active[0],42);
    CheckMarks(new());
    if(players.Any(p=>p.Phase!="Town"))throw new Exception("not in town");
    if(hard)await Call("AutomaticCardsCoreAsync",leader.Stream,leader,DateTimeOffset.UtcNow.AddSeconds(20));
    else foreach(var p in players){await Op(p,651,1);await Op(p,651,1);}
    if(!hard)foreach(var p in players.SkipLast(1))await Op(p,652,1,2);
    foreach(var p in players)
      if(!beforeFinal[p].SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("early payout");
    if(hard)await Call("AutomaticCardsCoreAsync",leader.Stream,leader,DateTimeOffset.UtcNow.AddSeconds(40));
    else await Op(players.Last(),652,1,3);
    foreach(var p in players){
       var inv=CharStore.GetInventory(p.Selected).ToArray();
       await Op(p,652,1,3);await Op(p,651,1);
       if(!inv.SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("repeat grant");
       var drawBytes=((MemoryStream)p.Stream).ToArray();int results=0,skip=0,lists=0;
       for(int off=0;off<drawBytes.Length;off+=BitConverter.ToInt32(drawBytes,off+3)){
           if(drawBytes[off]!=0)continue;
           switch(BitConverter.ToUInt16(drawBytes,off+1)){
             case 588:results++;break;
             case 586:skip++;break;
             case 587:if(drawBytes[off+17]!=players.Length)throw new Exception("wrong team");lists++;break;
           }
       }
       if(results!=1||skip!=1||lists!=3)throw new Exception($"draw {p.Selected.Id} {results}/{skip}/{lists}");
       if(!inv.Any(x=>x.ItemId==10316031))throw new Exception("no petals");
       if(inv.Count(x=>x.ItemId==10316031)!=1)throw new Exception("duplicate petals");
       foreach(var x in inv.Where(x=>x.ItemId!=ticket))expected[p][(uint)x.ItemId]=x.Count;
    }
    Console.WriteLine($"PASS joint draw players={players.Length}");
    continue;
  }
  if(final){
   foreach(var p in players.Except(active)){
    if(p.SpecialRunKind!=0||p.SpecialRunPartyId!=0||p.Phase!="Town")throw new Exception("stuck remote squad");
    if(edge && raid=="Prey" && p.Selected.Id>8){
     if(!beforeFinal[p].SequenceEqual(CharStore.GetInventory(p.Selected)))throw new Exception("Prey nonparticipant reward");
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
    var rewards=CharStore.GetInventory(p.Selected).Select(x=>(item:(uint)x.ItemId,qty:x.Count-beforeFinal[p].Where(t=>t.ItemId==x.ItemId).Sum(t=>t.Count))).Where(x=>x.qty>0).ToArray();
    var required=raid switch{"Sirocco"=>10316031u,"CosmoFiend"=>10306750u,"Prey"=>10308559u,_=>490021192u};
    if(!rewards.Any(x=>x.item==required && x.qty>0))throw new Exception($"missing remote loot {p.Selected.Id}");
    foreach(var x in rewards)expected[p][x.item]=expected[p].GetValueOrDefault(x.item)+x.qty;
    await Op(p,46);await Op(p,71,0);
    if(p.Selected.StateJson.Contains("raid_pending"))throw new Exception("unclaimed remote");
   }
  }
  foreach(var s in active)await Op(s,46);
  foreach(var s in active){await Op(s,69);await Op(s,70);}
  long leaderGold=CharStore.GetGold(leader.Selected);
  long leaderCard=disconnect?leader.CardRound.Gold[0]:0;
  if(disconnect){
   var missing=active[0];
   foreach(var t in missing.CosmoFiendRewards)expected[missing][t.Item]=expected[missing].GetValueOrDefault(t.Item)+t.Count;
   missing.Stream=null;
   await Call("ClearPartyOnDisconnectAsync",missing);
   online.TryRemove(missing.Selected.Id,out _);
   active=active.Skip(1).ToArray();
  }
  int got=0,dup=0,planned=0;string sample="";
  foreach(var s in active){
   var plan=raid switch{"Ozma"=>s.OzmaRewards,"Prey"=>s.PreyRewards,"Sirocco"=>s.SiroccoRewards,_=>s.CosmoFiendRewards};
   if(plan.Length>0)planned++;
   var before=plan.Select(t=>Qty(s.Selected,t.Item)).ToArray();
   byte card=(byte)((s.Selected.Id-1)%4);
   await Op(s,71,card);
   if(disconnect && s.Selected.Id==4){
    if(!s.Selected.StateJson.Contains("raid_pending") || s.FreeCardClaimed)throw new Exception("full active bag");
    got++;
   }
   else if(plan.Length>0&&plan.Select((t,i)=>Qty(s.Selected,t.Item)-before[i]==t.Count).All(x=>x))got++;
   foreach(var t in plan)expected[s][t.Item]=expected[s].GetValueOrDefault(t.Item)+t.Count;
   var inv=CharStore.GetInventory(s.Selected).ToArray();
   await Op(s,46);await Op(s,71,card);
   if(!inv.SequenceEqual(CharStore.GetInventory(s.Selected)))dup++;
   if(s==active[0])sample=string.Join(",",plan.Select(t=>$"{t.Item}x{t.Count}"));
  }
  Console.WriteLine($"AUDIT {raid} {n} dungeon={d} plans={planned} match={got} duplicate={dup} squad={squad} map={active[0].MapId} othersPublished={players.Except(active).Count(s=>s.SettlementPublished)} {sample}");
  if(got!=planned||dup!=0||final&&planned!=active.Length)throw new Exception("card settlement");
  await Op(active[0],42);
  if(raid=="Sirocco")CheckMarks(new());
  if(active.Any(s=>s.Phase!="Town")){Console.WriteLine("AUDIT return failed "+active[0].Phase);throw new Exception("route incomplete");}
  if(disconnect){
   var delayed=active.Last();
   delayed.Selected=db.ApplyItemMove(delayed.Account,delayed.Selected.Id,null,CharStore.GetInventory(delayed.Selected).Where(i=>i.ItemId!=3030).ToList(),null,null)!;
   await Call("SelectBurstAsync",delayed.Stream,delayed);
   var p=new GameSession{Authed=true,Account=leader.Account,Phase="Town",Selected=db.FindCharacter(1),Stream=new MemoryStream(),GamePort=port,Town=1};
   online[1]=p;
   await Call("SelectBurstAsync",p.Stream,p);
   await Call("SelectBurstAsync",p.Stream,p);
   if(CharStore.GetGold(p.Selected)!=leaderGold+leaderCard)throw new Exception("reconnect gold");
   if(!CharStore.GetInventory(p.Selected).Any(i=>i.ItemId==10306750))throw new Exception("reconnect missing loot");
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
  if(row.StateJson.Contains("raid_pending")||Qty(row,ticket)!=1)throw new Exception("pending or wrong cost");
  var c=CharStore.GetDungeonCounts(row,DateTimeOffset.UtcNow);
  var clears=raid switch{"Ozma"=>c.OzmaWeekly,"Prey"=>c.PreyWeekly,"Sirocco"=>c.SiroccoRaidWeekly,_=>c.CosmoFiendWeekly};
  if(clears!=1)throw new Exception($"quota {p.Selected.Id} {clears}");
 }
 if(mismatch!=0)throw new Exception("persisted loot mismatch");
 Console.WriteLine($"PASS linked {raid} n={n} squads={squads} assisted={assisted}");
 if(Environment.ExitCode==0 && online.Values.Any(s=>s.SpecialRunKind!=0))Environment.ExitCode=2;
}catch(Exception e){Environment.ExitCode=1;Console.WriteLine($"AUDIT ERROR {raid} {n} {e}");}
}
