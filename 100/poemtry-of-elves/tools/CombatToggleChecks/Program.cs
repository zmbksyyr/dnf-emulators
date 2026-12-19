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
{ const int n=2;
 var root=Directory.CreateTempSubdirectory("Combat-").FullName;
 Directory.CreateDirectory(root+"/state");
 var players=new[]{1,6,7,8}.Take(n).Select(id=>{
  int job=id==1?11:3;
  var state=JsonNode.Parse(CharStore.NewState(job,100,(byte)(job==11?52:51)));
  state["inventory"]=JsonNode.Parse("[[1,1,8]]");
  state["equipment"]=JsonNode.Parse("[[11,101040587],[12,100170668],[13,100070705],[14,100220668],[15,100120697],[16,100270669],[17,400330435],[18,100345240],[19,100353401],[20,100390336],[21,100301126],[22,100312836],[23,100322715]]");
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

 byte[] Actor(GameSession x)=>(byte[])typeof(GameServer).GetMethod("DungeonUserInfo549For",flags).Invoke(game,[x]);
 async Task Reject(int id,int power){
   try{await game.TestCombatAsync(id,true,power);throw new Exception("accepted invalid command");}
   catch(InvalidDataException){}
 }
 await Reject(1,100);await Reject(123,100);await Reject(1,999);
 foreach(var p in team)await Op(p,37,new byte[8]);
 var raw=Actor(a);var other=Actor(b);
 var state0=JsonSerializer.Serialize(db.FindCharacter(1));
 var peerBytes=b.Stream.Length;
 await game.TestCombatAsync(1,true,1);
 var hp=Actor(a);
 Check(ToUInt32(hp,40)==6000000 && ToUInt16(hp,104)==30000 && ToUInt16(hp,48)==ToUInt16(raw,48),"protection only");
 Check(b.Stream.Length>peerBytes && other.SequenceEqual(Actor(b)),"party refresh/isolation");
 foreach(int power in new[]{10,50,100,200}){
    await game.TestCombatAsync(1,false,power);
    var boosted=Actor(a);
    Check(ToUInt32(boosted,40)==ToUInt32(raw,40) && ToUInt32(boosted,44)==ToUInt32(raw,44),"HP/MP changed");
    var total=new int[]{ToUInt16(boosted,48),ToUInt16(boosted,52)};
    foreach(int item in new[]{101040587,100170668,100070705,100220668,100120697,100270669,100345240,100353401,100390336,100301126,100312836,100322715}){
       int at=boosted.AsSpan().IndexOf(GetBytes(item));Check(at>=134,"item missing "+item);
       if(boosted[at+26] is 3 or 4)total[boosted[at+26]-3]+=10*ToUInt16(boosted,at+27);
    }
    for(int i=0;i<2;i++)Check(Math.Abs(total[i]-ToUInt16(raw,48+4*i)*power)<=5,$"power={power} stat={i} got={total[i]} want={ToUInt16(raw,48+4*i)*power}");
 }
 await game.TestCombatAsync(1,true,100);
 await Op(a,40,new byte[6]);await Op(a,41,GetBytes((ushort)1));
 Check(!a.PlayerDead && CharStore.GetInventory(a.Selected).Single(i=>i.ItemId==1).Count==8,"death/coin");
 Check(state0==JsonSerializer.Serialize(db.FindCharacter(1)) && other.SequenceEqual(Actor(b)),"persisted / peer mutation");
 a.Phase="Town";Check(Actor(a).SequenceEqual(raw),"town");
 await game.TestCombatAsync(1,false,50);
 a.Phase="Dungeon";Check(ToUInt16(Actor(a),48)>ToUInt16(raw,48),"entry");
 await game.TestCombatAsync(1,false,1);
 Check(Actor(a).SequenceEqual(raw),"restore original");
 await Op(a,40,new byte[6]);Check(a.PlayerDead,"vanilla death");
 await game.TestCombatAsync(1,true,1);Check(!a.PlayerDead,"restore already dead");
 Console.WriteLine($"PASS combat mode={mode} isolation power hp death coins reset");
 foreach(var p in team)p.Stream.Dispose();
 Directory.Delete(root,true);
}
