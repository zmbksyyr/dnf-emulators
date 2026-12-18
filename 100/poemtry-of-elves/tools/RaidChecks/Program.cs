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
foreach(var (raid,max,ticket,route) in new (string,int,long,uint[])[]{
 ("Ozma",12,OzmaRun.EntryCostItem,[100000592,100000594,100000596,100000599,100000601,100000604,100000603,100000610,100000611,100000608,100000612]),
 ("Prey",12,PreyRun.EntryCostItem,[400000032,400000033,400000034,400000035,400000036,400000037,400000039,400000040,400000041,400000042,400000046]),
 ("Sirocco",16,SiroccoDungeons.EntryCostItem,[100000231,100000232,100000233,100000246,100000274]),
 ("CosmoFiend",8,CosmoFiendWarRun.EntryCostItem,[291100340,291100341,291100364])
})
foreach(var n in new[]{4,max}){
if(edge && (n!=max || raid is not ("Prey" or "CosmoFiend")))continue;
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
 Task Start()=>Call("Start"+raid+(raid=="CosmoFiend"?"War":"Raid")+"Async",leader.Stream,leader,Array.Empty<byte>(),(ushort)667);
 var last=players.Last();
 last.Selected=db.ApplyItemMove(last.Account,last.Selected.Id,null,[],null,null)!;
 await Start();
 if(players.Any(p=>p.SpecialRunKind!=0||Qty(db.FindCharacter(p.Selected.Id),ticket)!=(p==last?0:2)))throw new Exception("partial charge");
 last.Selected=db.AddInventoryItem(last.Account,last.Selected.Id,ticket,2).Row!;
 await Start();
 await Start();
 Console.WriteLine($"AUDIT {raid} {n} started={players.Count(s=>s.SpecialRunKind!=0)} paid={players.Count(s=>Qty(s.Selected,ticket)==1)}");
 if(players.Any(s=>s.SpecialRunKind==0||Qty(s.Selected,ticket)!=1))throw new Exception("start/cost");
 var expected=players.ToDictionary(s=>s,s=>new Dictionary<uint,long>());

 foreach(uint d in route){
  bool final=d==route.Last();
  int squad=final?0:Array.IndexOf(route,d)%(edge&&raid=="Prey"?2:n/4);
  bool disconnect=edge && final && raid=="CosmoFiend";
  var packed=players.Last();
  if(disconnect){
   foreach(var full in new[]{packed,players[3]}){
   var bag=CharStore.GetInventory(full.Selected);
   foreach(int slot in Enumerable.Range(3,342))if(!bag.Any(i=>i.Slot==slot))bag.Add((slot,3030,1));
   full.Selected=db.ApplyItemMove(full.Account,full.Selected.Id,null,bag,null,null)!;
   }
  }
  var active=players.Skip(4*squad).Take(4).ToArray();
  await Op(active[0],16,[..BitConverter.GetBytes(d),0]);
  if(active.Any(s=>s.DungeonId!=d||s.Phase!="DungeonSelect")){Console.WriteLine($"AUDIT blocked {d} {active[0].Phase} {active[0].DungeonId}");throw new Exception("route incomplete");}
  foreach(var s in active)await Op(s,37);
  if(active.Any(s=>s.Phase!="Dungeon"||s.MapId==0))throw new Exception("load");
  var lead=active[0];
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
  foreach(var mob in monsters)await Op(lead,39,BitConverter.GetBytes((uint)mob.Item1));
  int natural=active.Count(s=>s.SettlementStarted);
  if(natural!=4){
   Console.WriteLine($"AUDIT GAP {raid} {d} boss={Packets.IsBossRoom(lead.MapId)} map={lead.MapId} mobs={monsters.Length} settled={natural}");
   throw new Exception("clear failed");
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
 if(Environment.ExitCode==0 && online.Values.Any(s=>s.SpecialRunKind!=0))Environment.ExitCode=2;
}catch(Exception e){Environment.ExitCode=1;Console.WriteLine($"AUDIT ERROR {raid} {n} {e}");}
}
