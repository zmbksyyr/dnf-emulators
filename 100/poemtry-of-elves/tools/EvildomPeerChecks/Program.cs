using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var flags=BindingFlags.Instance|BindingFlags.NonPublic;
void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
foreach(ushort mode in new ushort[]{0,1})
foreach(int n in new[]{2,3,4}){
 var root=Directory.CreateTempSubdirectory("Throne-").FullName;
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
 var port=table.Endpoints.First(e=>e.Def.Group==111).Port;
 var game=new GameServer(cfg,db,log,table:table);
 var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
 var hub=(PartyHub)typeof(GameServer).GetField("_parties",flags).GetValue(game);
 var run=new EvildomRun(mode,DateTimeOffset.UtcNow);
 uint dungeon=SpecialDungeons.Entry(5,mode),party=0;
 var layout=SpecialDungeons.Find(dungeon);
 var first=layout.Rooms.Single(r=>r.Id==layout.First);
 var next=layout.Rooms.First(r=>Math.Abs(r.X-first.X)+Math.Abs(r.Y-first.Y)==1);
 foreach(var c in players){
  party=hub.Join(party,c.AccountId,(uint)c.Id).PartyId;
  online[c.Id]=new GameSession{Account=c.AccountId,Selected=db.FindCharacter(c.Id),Authed=true,GamePort=port,Peer=c.Id+2,Stream=new MemoryStream(),PartyId=party,SpecialRunKind=5,SpecialRunMembers=n,SpecialPartyMode=mode,SpecialRunPartyId=party,Evildom=run,DungeonId=dungeon,MapId=first.Id,Phase="DungeonSelect",DungeonEnteredAt=DateTimeOffset.UtcNow};
 }
 Task Call(string name,params object[] args)=>(Task)typeof(GameServer).GetMethod(name,flags).Invoke(game,args);
 Task Op(GameSession p,ushort op,byte[] body)=>Call("DispatchAsync",p.Stream,p,"test",op,body);
 var team=players.Select(c=>online[c.Id]).ToArray();
 var a=team[0];var b=team[1];
 foreach(bool refresh in new[]{false,true}){
  var packet=(byte[])typeof(GameServer).GetMethod("NativePartyInfo",flags).Invoke(game,[a,refresh,false]);
  int pos=39+(refresh?0:12+13*n);
  Check(ToInt32(packet,pos)==n,"fatigue count");
  pos+=4+4*n;
  Check(packet[pos]==5 && ToInt32(packet,pos+1)==n && packet.Length==pos+5+8*n,"content 5 length");
  a.GamePort=table.Endpoints.First(e=>e.Def.Group==105).Port;
  var exile=(byte[])typeof(GameServer).GetMethod("NativePartyInfo",flags).Invoke(game,[a,refresh,false]);
  Check(exile[pos]==14 && exile.Length==pos+5+12*n,"content 14 length");
  a.GamePort=port;
  Console.WriteLine($"PASS N9 members={n} refresh={refresh} bytes={packet.Length}");
 }
 foreach(var p in team)await Op(p,37,new byte[8]);
 Check(team.All(p=>p.ThroneInitializedActors.Count==n-1&&p.ThroneVisibleActors.Count==n-1),"initial actors");
 byte[] Packet(string method,params object[] values)=>(byte[])typeof(GameServer).GetMethod(method,flags).Invoke(game,values);
 foreach(var p in team){
  var summary=Packet("DungeonUserInfo637For",p,true);
  var detail=Packet("DungeonUserInfo549For",p);
  p.DungeonId=dungeon+1;
  Check(summary.SequenceEqual(Packet("DungeonUserInfo637For",p,true)) && detail.SequenceEqual(Packet("DungeonUserInfo549For",p)),"actor data differs by dungeon");
  p.DungeonId=dungeon;
 }
 foreach(var p in team.Reverse())await Op(p,45,[next.X,next.Y]);
 var room=Packet("StartMapFor",a,next.Id,null,(byte)0);
 Check(team.All(p=>room.SequenceEqual(Packet("StartMapFor",p,next.Id,null,(byte)0))),"N29 diverged");
 Console.WriteLine($"PASS identical N29 bytes={room.Length} actor bytes unchanged across sectors");
 Check(team.All(p=>p.MapId==next.Id&&p.ThroneVisibleActors.Count==0),"independent move");
 var offsets=team.Select(p=>(int)p.Stream.Length).ToArray();
 foreach(var p in team)await Op(p,37,new byte[8]);
 for(int viewer=0;viewer<n;viewer++){
  var frames=((MemoryStream)team[viewer].Stream).ToArray();
  var slots=new List<int>();
  for(int pos=offsets[viewer];pos<frames.Length;){
   int size=ToInt32(frames,pos+3);
   Check(size>=13 && size<=frames.Length-pos,"frame length");
   if(ToUInt16(frames,pos+1)==29){
    int slot=frames[pos+size-1];
    var expected=Packets.ResumeStoryRoom(next.X,next.Y,523124044u);
    expected[^1]=(byte)slot;
    Check(frames.AsSpan(pos+size-expected.Length,expected.Length).SequenceEqual(expected),"remote resume");
    slots.Add(slot);
   }
   pos+=size;
  }
  Check(slots.Order().SequenceEqual(Enumerable.Range(0,n).Except([viewer])),"remote slots");
 }
 Check(team.All(p=>p.ThroneVisibleActors.Count==n-1 && p.SpecialPeerPublishedMap==next.Id),"reunion");
 var seq=team.Select(p=>p.Seq).ToArray();
 await Call("SendThroneRoomPeersAsync",a,team);
 Check(team.Select(p=>p.Seq).SequenceEqual(seq),"duplicate publication");
 await Op(b,45,[first.X,first.Y]);await Op(b,37,new byte[8]);
 Check(b.ThroneVisibleActors.Count==0&&a.MapId==next.Id&&!a.ThroneVisibleActors.Contains(6),"split");
 await Op(b,45,[next.X,next.Y]);await Op(b,37,new byte[8]);
 Check(team.All(p=>p.ThroneVisibleActors.Count==n-1),"late return");
 long Coins(GameSession p)=>CharStore.GetInventory(db.FindCharacter(p.Selected.Id)).Where(i=>i.ItemId==1).Sum(i=>i.Count);
 a.PlayerDead=true;await Op(a,41,GetBytes((ushort)1));Check(!a.PlayerDead&&Coins(a)==7,"paid");
 foreach(var p in team){p.PlayerDead=true;p.SettlementStarted=true;}
 seq=team.Select(p=>p.Seq).ToArray();
 var life=typeof(GameServer).GetMethod("PlayerLife32",BindingFlags.NonPublic|BindingFlags.Static);
 await Call("ReviveClearedPartyAsync",a);
 Check(((byte[])life.Invoke(null,[b])).SequenceEqual(new byte[]{6,0,1,0}),"N32 layout");
 Check(team.All(p=>!p.PlayerDead)&&team.Select(p=>p.Seq).SequenceEqual(seq),"free life notification");
 await Op(b,41,GetBytes((ushort)6));
 Check(Coins(a)==7&&team.Skip(1).All(p=>Coins(p)==8),"late coin");
 var options=typeof(GameServer).GetMethod("SettlementOptions",flags);
 var fatigue=typeof(CharStore).GetMethod("WithFatigue",BindingFlags.Static|BindingFlags.NonPublic);
 var saved=b.Selected;
 foreach(var value in new[]{49,0,49}){
  b.Selected=saved with {StateJson=(string)fatigue.Invoke(null,[saved.StateJson,value])};
  Check((byte)options.Invoke(game,[a])==(value==0?1:9),"team fatigue");
 }
 b.Selected=saved;
 run.Cleared.Add(dungeon);
 // Opening the card panel is too early to be the only F12 notification.
 // Simulate the movie, a manual flip and the remaining players timing out.
 int Frames(GameSession viewer,int kind,int op){
  var bytes=((MemoryStream)viewer.Stream).ToArray();int result=0;
  for(int i=0;i<bytes.Length;i+=ToInt32(bytes,i+3))
   if(bytes[i]==kind && ToUInt16(bytes,i+1)==op)result++;
  return result;
 }
 foreach(var p in team){p.SettlementPublished=true;p.CardEquipment=100250661;}
 var delayed=mode==1 ? team.Last() : null;
 foreach(var p in team){
  await Op(p,69,[]);
  if(p!=delayed)await Op(p,70,[]);
  await Op(p,1645,[1]);
  Check(Frames(p,0,261)==(p==delayed?0:1) && Frames(p,1,1645)==1,"initial options and movie acknowledgement");
 }
 await Op(a,71,[0,0]);
 Check(a.FreeCardClaimed && !b.FreeCardClaimed && Frames(a,0,261)==1,"partial flip");
 foreach(int seconds in new[]{12,18,90})
  await Call("MaybeAutomaticCardAsync",a.Stream,a,DateTimeOffset.UtcNow.AddSeconds(seconds));
 Check(team.All(p=>p.FreeCardClaimed) && Frames(a,0,261)==2,"late panel does not block leader");
 var rewards=team.Select(p=>db.FindCharacter(p.Selected.Id).StateJson).ToArray();
 if(delayed!=null){
  Check(!delayed.CardLayoutReady && Frames(delayed,0,261)==0,"no unsolicited card UI");
  await Op(delayed,70,[]);
 }
 await Op(a,71,[0,0]);
 await Call("MaybeAutomaticCardAsync",a.Stream,a,DateTimeOffset.UtcNow.AddSeconds(100));
 Check(team.Select(p=>db.FindCharacter(p.Selected.Id).StateJson).SequenceEqual(rewards),"late layout and duplicate flip preserve rewards");
 Check(team.All(p=>p.Phase=="Dungeon" && p.FreeCardClaimed && Frames(p,0,261)==2 &&
      Frames(p,1,72)==0),"refresh options exactly once without automatic exit");
 await Op(b,72,[2,2,1]);Check(team.All(p=>p.Phase=="Dungeon"),"member forced return");
 await Op(a,72,[2,2,1]);
 Check(team.All(p=>p.Phase=="Town" && p.SpecialRunKind==0 && p.MapId==0 && p.Evildom==null),"final return");
 int scenes=Frames(b,0,23);
 await Op(b,42,[]);
 Check(Frames(b,0,23)==scenes && b.Phase=="Town","late exit must not load another town");
 Console.WriteLine($"PASS throne={dungeon} players={n} entry={first.Id} next={next.Id} split reunion paid free");
}
