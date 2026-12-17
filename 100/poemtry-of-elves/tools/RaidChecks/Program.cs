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
foreach(var (raid,max,ticket,route) in new (string,int,long,uint[])[]{
 ("Ozma",12,OzmaRun.EntryCostItem,[100000592,100000594,100000596,100000599,100000601,100000604,100000603,100000610,100000611,100000608,100000612]),
 ("Prey",12,PreyRun.EntryCostItem,[400000032,400000033,400000034,400000035,400000036,400000037,400000039,400000040,400000041,400000042,400000046]),
 ("Sirocco",16,SiroccoDungeons.EntryCostItem,[100000231,100000232,100000233,100000246,100000274]),
 ("CosmoFiend",8,CosmoFiendWarRun.EntryCostItem,[291100340,291100341,291100364])
})
foreach(var n in new[]{4,max}){
try{
 var dir=Path.Combine(tmp,raid+n);
 Directory.CreateDirectory(Path.Combine(dir,"state"));
 var chars=Enumerable.Range(1,n).Select(i=>new CharRow(i,"account"+i,0,"hero"+i,100,0,JsonSerializer.Serialize(new{level=100,job=0,inventory=new long[][]{[65,ticket,2]}}))).ToArray();
 File.WriteAllText(Path.Combine(dir,"state/store.json"),JsonSerializer.Serialize(new{Characters=chars}));
 var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);var table=ChannelTable.Load(channels,log);
 var group=raid switch{"Ozma"=>109,"Prey"=>114,"Sirocco"=>113,_=>115};
 var port=table.Endpoints.First(e=>e.Def.Group==group).Port;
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
 leader.Anton=lobby;
 foreach(var target in players.Skip(1)){
  byte[] invite=new byte[13];invite[0]=(byte)target.Selected.Id;invite[2]=10;
  await Call("HandleRaidInviteAsync",leader,invite);
  await Call("HandleRaidReplyAsync",target.Stream,target,new byte[]{1,0,10,0,0,0,0});
  if(target.Anton!=lobby||target.PartyId==0)throw new Exception($"Invite {target.Selected.Id}");
 }
 Console.WriteLine($"AUDIT {raid} {n} squads={string.Join(",",players.GroupBy(s=>s.PartyId).Select(g=>g.Count()))}");
 await Call("Start"+raid+(raid=="CosmoFiend"?"War":"Raid")+"Async",leader.Stream,leader,Array.Empty<byte>(),(ushort)667);
 Console.WriteLine($"AUDIT {raid} {n} started={players.Count(s=>s.SpecialRunKind!=0)} paid={players.Count(s=>Qty(s.Selected,ticket)==1)}");
 if(players.Any(s=>s.SpecialRunKind==0||Qty(s.Selected,ticket)!=1))throw new Exception("start/cost");
 var expected=players.ToDictionary(s=>s,s=>new Dictionary<uint,long>());

 foreach(uint d in route){
  bool final=d==route.Last();
  int squad=final?0:Array.IndexOf(route,d)%(n/4);
  var active=players.Skip(4*squad).Take(4).ToArray();
  await Op(active[0],16,[..BitConverter.GetBytes(d),0]);
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="DungeonSelect")){Console.WriteLine($"AUDIT blocked {d} {active[0].Phase} {active[0].DungeonId}");throw new Exception("route incomplete");}
  foreach(var s in active)await Op(s,37);
  if(active.Any(s=>s.Phase!="Dungeon"||s.MapId==0))throw new Exception("load");
  var lead=active[0];
  if(!Packets.IsBossRoom(lead.MapId)&&Packets.TryGetBossRoomCoords(d,out var x,out var y)){
   await Op(lead,45,x,y);
   foreach(var s in active)await Op(s,37);
  }
  var monsters=Packets.BaseRoomMonsters(lead.MapId);
  foreach(var mob in monsters)await Op(lead,39,BitConverter.GetBytes((uint)mob.Item1));
  int natural=active.Count(s=>s.SettlementStarted);
  if(natural!=4){
   Console.WriteLine($"AUDIT GAP {raid} {d} boss={Packets.IsBossRoom(lead.MapId)} map={lead.MapId} mobs={monsters.Length} settled={natural}");
   if(!args.Contains("--settlement"))throw new Exception("clear failed");
   foreach(var s in active.Where(s=>!s.SettlementStarted)){
    s.SettlementStarted=true;await Call("Mark"+raid+"ClearAsync",s);
   }
  }
  foreach(var s in active)await Op(s,46);
  foreach(var s in active){await Op(s,69);await Op(s,70);}
  int got=0,dup=0,planned=0;string sample="";
  foreach(var s in active){
   var plan=raid switch{"Ozma"=>s.OzmaRewards,"Prey"=>s.PreyRewards,"Sirocco"=>s.SiroccoRewards,_=>s.CosmoFiendRewards};
   if(plan.Length>0)planned++;
   var before=plan.Select(t=>Qty(s.Selected,t.Item)).ToArray();
   byte card=(byte)((s.Selected.Id-1)%4);
   await Op(s,71,card);
   if(plan.Length>0&&plan.Select((t,i)=>Qty(s.Selected,t.Item)-before[i]==t.Count).All(x=>x))got++;
   foreach(var t in plan)expected[s][t.Item]=expected[s].GetValueOrDefault(t.Item)+t.Count;
   var inv=CharStore.GetInventory(s.Selected).ToArray();
   await Op(s,46);await Op(s,71,card);
   if(!inv.SequenceEqual(CharStore.GetInventory(s.Selected)))dup++;
   if(s==active[0])sample=string.Join(",",plan.Select(t=>$"{t.Item}x{t.Count}"));
  }
  Console.WriteLine($"AUDIT {raid} {n} dungeon={d} plans={planned} match={got} duplicate={dup} squad={squad} map={active[0].MapId} othersPublished={players.Except(active).Count(s=>s.SettlementPublished)} {sample}");
  if(got!=planned||dup!=0||final&&planned!=4)throw new Exception("card settlement");
  await Op(active[0],42);
  if(active.Any(s=>s.Phase!="Town")){Console.WriteLine("AUDIT return failed "+active[0].Phase);throw new Exception("route incomplete");}
  if(final)Console.WriteLine($"AUDIT remaining={players.Count(s=>s.SpecialRunKind!=0)}");
 }
 var reload=new CharStore(cfg,log,dir);
 var mismatch=expected.Count(e=>e.Value.Any(t=>Qty(reload.FindCharacter(e.Key.Selected.Id),t.Key)!=t.Value));
 Console.WriteLine($"AUDIT {raid} {n} mismatch={mismatch} otherTeamsWithLoot={players.Skip(4).Count(s=>CharStore.GetInventory(reload.FindCharacter(s.Selected.Id)).Any(x=>x.ItemId!=ticket))}");
 if(mismatch!=0)throw new Exception("persisted loot mismatch");
 if(Environment.ExitCode==0 && players.Any(s=>s.SpecialRunKind!=0))Environment.ExitCode=2;
}catch(Exception e){Environment.ExitCode=1;Console.WriteLine($"AUDIT ERROR {raid} {n} {e}");}
}
