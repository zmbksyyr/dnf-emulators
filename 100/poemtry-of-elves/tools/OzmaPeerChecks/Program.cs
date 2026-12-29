using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}

foreach(int n in new[]{2,3,4}){
 var root=Directory.CreateTempSubdirectory("OzmaPeers-").FullName;
 Directory.CreateDirectory(root+"/state");
 var players=new[]{1,6,7,8}.Take(n).Select(id=>{
  int job=id==1?11:3;
  var state=JsonNode.Parse(CharStore.NewState(job,100,(byte)(job==11?52:51)));
  state["inventory"]=JsonNode.Parse("[[1,1,8]]");
  return new CharRow(id,"sim"+id,0,"sim"+id,100,job,state.ToJsonString());
 }).ToArray();
 File.WriteAllText(root+"/state/store.json",JsonSerializer.Serialize(new{Characters=players}));
 var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
 var log=new FileLog(root);var db=new CharStore(cfg,log,root);
 var table=ChannelTable.Load(Path.GetFullPath("channel_info.etc"),log);
 var port=table.Endpoints.First(e=>e.Def.Group==109).Port;
 var game=new GameServer(cfg,db,log,table:table);
 var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
 var hub=(PartyHub)typeof(GameServer).GetField("_parties",flags).GetValue(game);
 var run=new OzmaRun(1,DateTimeOffset.UtcNow);
 uint party=0;
 foreach(var c in players){
  party=hub.Join(party,c.AccountId,(uint)c.Id).PartyId;
  online[c.Id]=new GameSession{Account=c.AccountId,Selected=db.FindCharacter(c.Id),Authed=true,GamePort=port,Peer=c.Id+2,Stream=new MemoryStream(),PartyId=party,SpecialRunKind=8,SpecialRunMembers=n,SpecialRunPartyId=party,Ozma=run,Phase="DungeonSelect",DungeonEnteredAt=DateTimeOffset.UtcNow};
 }
 Task Call(string name,params object[] args)=>(Task)typeof(GameServer).GetMethod(name,flags).Invoke(game,args);
 Task Op(GameSession p,ushort op,byte[] body)=>Call("DispatchAsync",p.Stream,p,"test",op,body);
 var team=players.Select(c=>online[c.Id]).ToArray();
 var a=team[0];var b=team[1];

 int moves=0;
 foreach(uint d in Enumerable.Range(100000592,21).Select(v=>(uint)v)){
  var layout=SpecialDungeons.Find(d);
  var first=layout.Rooms.Single(r=>r.Id==layout.First);
  bool individual=d!=100000592&&d!=100000597&&d!=100000602;
  foreach(var p in team){
   p.DungeonId=d;p.MapId=first.Id;p.Phase="DungeonSelect";
   p.SpecialPeerReadyMap=p.SpecialPeerPublishedMap=0;
   p.SpecialPeerActorsInitialized=p.OzmaRoomTransition=false;
   p.Stream.SetLength(0);
  }
  foreach(var p in team)await Op(p,37,new byte[8]);
  Check(team.All(p=>p.SpecialPeerActorsInitialized),"init");
  foreach(var next in layout.Rooms.Where(r=>r!=first).Append(first)){
   foreach(var p in team)p.Stream.SetLength(0);
   await Op(a,45,[next.X,next.Y]);
   Check(team.All(p=>p.MapId==next.Id),$"move {d} {next.Id}");
   foreach(var p in team)p.Stream.SetLength(0);
   foreach(var p in team.Reverse())await Op(p,37,new byte[8]);
   await Op(a,37,new byte[8]);
   for(int i=0;i<n;i++){
    var bytes=((MemoryStream)team[i].Stream).ToArray();
    bool finished=false;
    var slots=new List<int>();
    for(int pos=0;pos<bytes.Length;){
     int size=ToInt32(bytes,pos+3);
     Check(size>=16&&pos+size<=bytes.Length,"frame");
     if(ToUInt16(bytes,pos+1)==30)finished=true;
     if(ToUInt16(bytes,pos+1)==29){
      Check(!finished,"peer map received after finish loading");
      int slot=bytes[pos+size-1];
      var expected=Packets.ResumeStoryRoom(next.X,next.Y,523124044u);
      expected[^1]=(byte)slot;
      Check(size==16+expected.Length&&bytes.AsSpan(pos+16,expected.Length).SequenceEqual(expected),"map data");
      slots.Add(slot);
     }
     pos+=size;
    }
    Check(finished,"no N30");
    Check(individual?slots.Order().SequenceEqual(Enumerable.Range(0,n).Except([i])):slots.Count==0,$"slots {d}/{next.Id}/{i} {string.Join(",",slots)}");
   }
   moves++;
  }
 }
 Console.WriteLine($"PASS Ozma players={n} dungeons=21 moves={moves} including returns, duplicate loads, hubs");
}
