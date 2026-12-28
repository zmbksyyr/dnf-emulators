using FreshRoot;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Collections.Concurrent;
using static System.BitConverter;
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
var channels=Path.GetFullPath("channel_info_s100.etc");
void Check(bool ok,string why){if(!ok)throw new Exception(why);}
bool exitOnly=args.Contains("--exit-only") || args.Contains("--funding");
var orig=exitOnly?new CharRow(1,"sim1",0,"测试",100,11,CharStore.NewState(11,100,52)):JsonDocument.Parse(File.ReadAllBytes(args[0])).RootElement.GetProperty("Characters").EnumerateArray().Single(c=>c.GetProperty("Id").GetInt32()==1).Deserialize<CharRow>();
var fixedRow=CharStore.RestoreCompletedThirdAwakening(orig);
if(!exitOnly)Check(CharStore.GetGrowType(fixedRow)==52 && CharStore.GetSkills(fixedRow).ContainsKey(119),"third");
Check(CharStore.RestoreCompletedThirdAwakening(fixedRow)==fixedRow,"idempotence");
if(!exitOnly)File.WriteAllText(args[1],fixedRow.StateJson);
var cat=MiangCatalog.Current;
JadeWireChecks.Run();
MiangSpawnChecks.Run();
int templates=0;
foreach(var c in cat.CompassesByItemId.Values){
 var run=new MiangRunState(c,JadeInventory.CreateCompass(c.ItemId),1,"check",100);
 var rooms=run.Template.Rooms;
 Check(rooms.Length==run.RoomMonsters.Count&&rooms.Any(r=>run.IsBoss(r.Index)&&run.RoomMonsters[(uint)r.Index].Length>0),"boss "+c.ItemId);
 Check(rooms.SelectMany(r=>run.RoomMonsters[(uint)r.Index]).GroupBy(m=>m.Actor).All(g=>g.Count()==1),"actor");
 var bosses=run.RoomMonsters.Values.SelectMany(x=>x).Where(x=>x.Type==3).Select(x=>x.Code).ToHashSet();
 Check(!run.RoomMonsters.Values.SelectMany(x=>x).Any(x=>x.Type==2 && bosses.Contains(x.Code)),"duplicate boss "+c.ItemId);
 var seen=new HashSet<int>{0};
 var pending=new Queue<int>();pending.Enqueue(0);
 while(pending.TryDequeue(out int i)){
  var a=rooms[i];
  foreach(var b in rooms){
   int g=(b.X-a.X,b.Y-a.Y) switch {(1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0};
   if((a.Gates&g)!=0&&seen.Add(b.Index))pending.Enqueue(b.Index);
  }
 }
 Check(seen.Any(run.IsBoss),"unreachable boss "+c.ItemId);
 templates++;
}
Console.WriteLine("PASS templates "+templates);
var flags=BindingFlags.NonPublic|BindingFlags.Instance;
foreach(int scenario in args.Contains("--funding") ? new[]{2,3,4} : exitOnly ? new[]{99,98} : new[]{1,177,2,3,4,18,99,98}){
 int count=scenario==177?1:scenario is 99 or 98?2:scenario==18?4:scenario;
 var dir=Directory.CreateTempSubdirectory("MiangEntry-").FullName;
 Directory.SetCurrentDirectory(dir);Directory.CreateDirectory("state");
 var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
 long ticket=scenario==177?490015177:scenario==18?490015758:count==1?490015182:490015178;
 bool retry=scenario is 1 or 2 or 3 or 4;
 long nextTicket=scenario==1 && JadeInventory.WornVirtualPower(fixedRow)>=120?490015277:ticket;
 var players=Enumerable.Range(1,count).Select(i=>{
  var state=JsonNode.Parse(fixedRow.StateJson).AsObject();
  state["fatigue"]=156;state["fatigue_day"]=CharStore.FatigueDay(DateTimeOffset.UtcNow);
  state.Remove("miang_compasses");
  state["gold"]=2000000;
  if(exitOnly)state["tutorial_finished"]=true;
  string data=JadeInventory.AddCompass(state.ToJsonString(),7,ticket,JadeInventory.CreateCompass(ticket));
  data=JadeInventory.AddCompass(data,0,490015175,JadeInventory.CreateCompass(490015175));
  if(retry && i==1)data=JadeInventory.AddCompass(data,8,nextTicket,JadeInventory.CreateCompass(nextTicket));
  if(scenario==18){
   byte[] raw=JadeInventory.Create(400410000);
   for(int j=0;j<4;j++){raw[128+j]=1;raw[132+j]=100;}
   data=JadeInventory.WriteState(data,Enumerable.Range(201,8).Select(slot=>new JadeItem(slot,400410000,raw)).ToList());
  }
  return fixedRow with{Id=i,AccountId="sim"+i,Name="sim"+i,StateJson=data};
 }).ToArray();
 File.WriteAllText("state/store.json",JsonSerializer.Serialize(new{Characters=players}));
 var log=new FileLog(dir);var db=new CharStore(cfg,log,dir);
 var game=new GameServer(cfg,db,log,table:ChannelTable.Load(channels,log));
 var online=(ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags).GetValue(game);
 var hub=(PartyHub)typeof(GameServer).GetField("_parties",flags).GetValue(game);
 uint party=0;
 foreach(var c in players){
  if(count>1)party=hub.Join(party,c.AccountId,(uint)c.Id).PartyId;
  online[c.Id]=new GameSession{Authed=true,Account=c.AccountId,Phase="Town",Selected=db.FindCharacter(c.Id),Stream=new MemoryStream(),GamePort=20008,Town=38,PartyId=party};
 }
 // Real sessions migrate legacy currency and bag slots before opening the selector.
 foreach(var member in online.Values){
  member.Selected=db.NormalizeEmblemSlots(db.NormalizeAccountCommonSlots(db.MigrateSaintCoins(member.Selected)));
  member.LastCommonInventory45=Packets.CommonInventory45(member.Selected);
 }
 var leader=online[1];
 if(scenario==1){
  var worn=JadeInventory.Read(leader.Selected).Where(j=>j.Slot is >=200 and <=208).OrderBy(j=>j.Slot).ToArray();
  foreach(var name in new[]{"TownUserInfo549For","DungeonUserInfo549For"}){
   byte[] Actor()=>(byte[])typeof(GameServer).GetMethod(name,flags).Invoke(game,new object[]{leader});
   var withJade=Actor();var saved=leader.Selected;
   leader.Selected=saved with{StateJson=JadeInventory.WriteState(saved.StateJson,[])};
   var empty=Actor();leader.Selected=saved;
   var compact=new List<byte>{(byte)worn.Length};
   foreach(var j in worn){compact.Add((byte)j.Slot);compact.AddRange(GetBytes((uint)j.ItemId));compact.AddRange(JadeWire.ForClient(j.Raw)[128..144]);}
   int at=withJade.AsSpan().IndexOf(compact.ToArray());
   Check(at>=0 && empty[at]==0 && withJade[..at].SequenceEqual(empty[..at]) && withJade[(at+compact.Count)..].SequenceEqual(empty[(at+1)..]),"jade actor "+name);
   Console.WriteLine($"PASS {name} worn={worn.Length} power={JadeInventory.WornVirtualPower(saved)} offset={at}");
  }
 }

 async Task Op(int who,ushort op,byte[] body){
  var s=online[who];
  await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags).Invoke(game,new object[]{s.Stream,s,"sim",op,body});
 }
 byte[] Request(byte action,int slot)=>[..Enumerable.Repeat((byte)0,13),action,..GetBytes(slot)];
 if(count==1){
  foreach(int id in new[]{50,151}){
   await Op(1,29,[0,1,(byte)id,0,0,1,0]);
   Check(CharStore.GetSkills(leader.Selected).ContainsKey(id),"skill "+id);
  }
  Console.WriteLine("PASS third skill training");
 }else{
  await Op(2,1782,Request(0,7));
  await Op(1,1782,Request(0,0));
  Check(online.Values.All(s=>s.MiangPlacedSlot<0),"leader/solo");
 }
 await Op(1,1782,Request(0,7));Check(leader.MiangPlacedSlot==7,"place");
 await Op(1,1782,Request(1,7));Check(leader.MiangPlacedSlot<0,"remove");
 await Op(1,1782,Request(0,7));
 var baseline=online.Keys.ToDictionary(i=>i,i=>db.FindCharacter(i).StateJson);
 if(count>1){
  var member=online[2];var old=member.Selected;
  if(scenario is 98 or 99){
   await Op(2,1891,GetBytes(500000));
   await Op(2,13,new byte[4]);
   Check(member.PartyId==0 && member.MiangFundingPrice==0 && leader.MiangPlacedSlot==7 &&
       leader.MiangPlacedItem!=null && db.FindCharacter(2).StateJson==baseline[2],"party change rebind and clear pledge");
   member.PartyId=hub.Join(party,member.Account,(uint)member.Selected.Id).PartyId;
   Console.WriteLine("PASS leave clears quote and retains leader ticket");
  }
  await Op(1,1891,GetBytes(500000));
  var head=leader.Selected;
  var capped=JsonNode.Parse(head.StateJson);
  capped["gold"]=int.MaxValue-50;
  leader.Selected=head with { StateJson=capped.ToJsonString() };
  await Op(2,1891,GetBytes(100));
  Check(member.MiangFundingPrice==0,"leader carry cap");
  leader.Selected=head;
  await Op(2,1891,GetBytes(99));
  await Op(2,1891,GetBytes(2000001));
  Check(leader.MiangFundingPrice==0 && member.MiangFundingPrice==0,"reject self, below minimum and overdraft");
  await Op(2,1891,[..new byte[13],..GetBytes(500000)]);
  Check(member.MiangFundingPrice==500000,"party quote");
  if(scenario==18){
   member.Selected=old with{StateJson=JadeInventory.WriteState(old.StateJson,[])};
   await Op(1,1782,Request(2,7));
   Check(db.FindCharacter(1).StateJson==baseline[1],"low power charge");
  }
  var zero=JsonNode.Parse(old.StateJson);zero["fatigue"]=0;
  member.Selected=old with{StateJson=zero.ToJsonString()};
  await Op(1,1782,Request(2,7));
  Check(db.FindCharacter(1).StateJson==baseline[1],"early charge");
  member.Selected=old with{Name="test",StateJson=old.StateJson+" "};
  await Op(1,1782,Request(2,7));
  Check(leader.MiangRun==null && db.FindCharacter(1).StateJson==baseline[1],"stale charge");
  member.Selected=old;
 }
 long start=leader.Stream.Position;
 await Op(1,1782,Request(2,7));
 var wire=((MemoryStream)leader.Stream).ToArray();
 var sent=new List<(int cls,int op,byte[] body)>();
 for(int i=(int)start;i<wire.Length;){
  int end=i+ToInt32(wire,i+3);
  sent.Add((wire[i],ToUInt16(wire,i+1),wire[(i+16)..end]));i=end;
 }
 Check(sent[0].cls==1 && sent[0].op==1782 && sent[0].body[5]==2 && sent[1].op==27 && sent[2].body[0]==48 && sent[3].op==1927 && sent[4].op==5 && ToUInt32(sent[4].body,2)==leader.DungeonId,"direct entry");
 Check(!sent.Any(x=>x.op is 2 or 9 or 16) && sent.TakeLast(5).Select(x=>x.op).SequenceEqual(new[]{28,1926,29,36,120}),"preserve actor");
 var first=leader.MiangRun.Template.Rooms[0];
 Check(ToUInt32(sent[^5].body,0)==leader.DungeonId && sent[^4].body.Length==18 && ToUInt32(sent[^3].body,14)==first.MapId && first.X==leader.MiangRun.Template.StartX && first.Y==leader.MiangRun.Template.StartY,"first map");
 Console.WriteLine("PASS direct "+string.Join(",",sent.Select(x=>x.op)));
 await Op(1,1782,Request(2,7));
 Check(leader.Phase=="DungeonSelect" && db.FindCharacter(1).StateJson==baseline[1],"early ticket");
 await Op(1,39,GetBytes(1u));
 await Op(1,37,[]);
 if(count>1)await Op(1,37,new byte[8]);
 async Task SelectorCancel(GameSession m){
  var run=m.MiangRun;
  var position=m.Stream.Position;
  await Op(m.Selected.Id,132,[]);
  Check(run!=null && m.MiangRun==run && m.Phase=="DungeonSelect" && m.Stream.Position==position,"selector must not send town 23/342/24");
  Check(db.FindCharacter(m.Selected.Id).StateJson==baseline[m.Selected.Id],"selector charged");
 }
 await SelectorCancel(online[count]);
 await Op(count,42,[]);
 await Op(1,37,new byte[8]);
 Check(online.Values.All(m=>m.MiangRun==null && m.Phase=="Town" && db.FindCharacter(m.Selected.Id).StateJson==baseline[m.Selected.Id]),"town rollback");
 await Op(1,1782,Request(0,7));
 if(count>1){
  Check(online[2].MiangFundingPrice==0,"cancelled pledge cleared");
  await Op(2,1891,GetBytes(500000));
  await Op(2,1891,GetBytes(0));
  Check(online[2].MiangFundingPrice==0,"withdraw pledge");
  await Op(2,1891,GetBytes(500000));
  if(count>2)await Op(3,1891,GetBytes(100));
 }
 await Op(1,1782,Request(2,7));
 if(count==1){
  leader.DungeonEnteredAt=DateTimeOffset.UtcNow.AddMinutes(-3);
  await Op(1,132,[]);
  Check(leader.MiangRun==null && leader.Phase=="Town" && db.FindCharacter(1).StateJson==baseline[1],"expired loading");
  await Op(1,1782,Request(0,7));await Op(1,1782,Request(2,7));
 }
 foreach(var m in online.Values)await SelectorCancel(m);
 Console.WriteLine($"PASS C1782 -> C132 preserved, no town packets or charge, members={count}");
 foreach(var m in online.Values){
  Check(db.FindCharacter(1).StateJson==baseline[1],"partial load charged");
  await Op(m.Selected.Id,37,new byte[8]);
 }
 await Op(1,37,new byte[8]);
 foreach(var s in online.Values)Check(s.Phase=="Dungeon"&&CharStore.GetFatigue(s.Selected)==(scenario==18?150:152)&&JadeInventory.ReadCompasses(s.Selected).Count==(s==leader&&!retry?1:2),"entry "+s.Phase);
 if(count>1){
  Check(CharStore.GetGold(db.FindCharacter(1))==2500000+(count>2?100:0) &&
        CharStore.GetGold(db.FindCharacter(2))==1500000 &&
        online.Values.Sum(m=>CharStore.GetGold(m.Selected))==2000000*count,"sponsorship paid once");
  Console.WriteLine($"PASS funding plus duplicate C37, members={count}, leader={CharStore.GetGold(db.FindCharacter(1))} member={CharStore.GetGold(db.FindCharacter(2))}");
 }
 if(scenario is 98 or 99){
  var run=leader.MiangRun;
  await Op(1,42,[]);
  Check(!run.DamagedMailSent && leader.Phase=="Town" && online[2].Phase=="Dungeon" &&
    db.FindCharacter(1).StateJson.Contains("miang_open_return"),"owner only exit");
  if(scenario==99){
   var last=online[2].MiangRun;
   await Op(2,42,[]);
   Check(last.DamagedMailSent && !db.FindCharacter(1).StateJson.Contains("miang_open_return"),"last exit returns damaged pass");
   Console.WriteLine("PASS owner exit then abandon");
   continue;
  }
  leader=online[2];
 }
 for(int round=0;round<=(retry?1:0);round++){
 await Op(1,1782,Request(0,0));
 Check(leader.MiangPlacedSlot<0,"mid combat");
 var layout=leader.MiangRun.Template;
 var packetFor=typeof(GameServer).GetMethod("StartMapFor",flags);
 int checkedMobs=0;
 foreach(var room in layout.Rooms){
  leader.Room=room.Index;
  var rows=leader.MiangRun.RoomMonsters[(uint)room.Index];
  byte[] MapPacket(HashSet<uint> dead)=>(byte[])packetFor.Invoke(game,new object[]{leader,(uint)room.MapId,dead,(byte)0});
  var bytes=MapPacket(null);
  Check(bytes[18]==rows.Length && bytes.Length==23+22*rows.Length,"spawn length");
  for(int n=0;n<rows.Length;n++){
   int pos=19+n*22;
   Check(ToUInt16(bytes,pos+6)==rows[n].Actor && ToUInt32(bytes,pos+17)==100 && bytes[pos+21]==0,"enemy team and room block");
   checkedMobs++;
  }
  if(rows.Length>1){
   var revisit=MapPacket(new HashSet<uint>{rows[0].Actor});
   Check(revisit[18]==rows.Length-1 && ToUInt16(revisit,25)==rows[1].Actor && ToUInt32(revisit,36)==100,"revisit team");
  }
  if(room.MapId==400000747 && scenario==1) Console.WriteLine($"PASS map={room.MapId} hostiles={rows.Length} team=100");
 }
 leader.Room=0;
 Console.WriteLine($"PASS Miang hostiles={checkedMobs} rooms={layout.Rooms.Length}");
 var route=new Queue<int>();route.Enqueue(0);var prev=new Dictionary<int,int>{{0,-1}};
 while(route.TryDequeue(out var idx)){
  var a=layout.Rooms[idx];
  foreach(var b in layout.Rooms){
   int g=(b.X-a.X,b.Y-a.Y) switch {(1,0)=>1,(0,-1)=>2,(-1,0)=>4,(0,1)=>8,_=>0};
   if((a.Gates&g)!=0&&prev.TryAdd(b.Index,idx))route.Enqueue(b.Index);
  }
 }
 var path=new Stack<int>();
 for(int i=layout.Rooms.Single(r=>leader.MiangRun.IsBoss(r.Index)).Index;i>=0;i=prev[i])path.Push(i);
 foreach(int i in path){
  var room=layout.Rooms[i];
  if(i!=0)await Op(leader.Selected.Id,45,[(byte)room.X,(byte)room.Y]);
  Check(online.Values.Where(s=>scenario!=98||s==leader).All(s=>s.Room==i),"room "+i);
  foreach(var mob in leader.MiangRun.RoomMonsters[(uint)i])await Op(count,39,GetBytes((uint)mob.Actor));
 }
 if(scenario==98){
    Check(leader.SettlementStarted && !db.FindCharacter(1).StateJson.Contains("miang_open_return"),"remaining member clears");
    var last=leader.MiangRun;
    await Op(2,42,[]);
    Check(!last.DamagedMailSent,"no damaged ticket on clear");
    Console.WriteLine("PASS owner exit then member clear");
    break;
 }
 Check(online.Values.All(s=>s.SettlementStarted&&s.MiangRun.Cleared),"boss clear");
 await Op(1,1782,Request(0,8));
 Check(leader.MiangPlacedSlot<0,"before settlement");
 foreach(var s in online.Values)await Op(s.Selected.Id,46,new byte[12]);
 Check(online.Values.All(s=>s.SettlementPublished),"settle");
 if(!retry || round!=0)break;
 var oldRun=leader.MiangRun;
 if(count>1){
  await Op(2,1782,Request(0,0));
  online[2].SettlementPublished=false;
  await Op(1,1782,Request(0,8));
  Check(online.Values.All(m=>m.MiangPlacedSlot<0),"party not ready");
  online[2].SettlementPublished=true;
 }
 await Op(1,1782,Request(0,8));
 Check(leader.MiangPlacedSlot==8,"retry place");
 await Op(1,1782,Request(1,8));
 Check(leader.MiangPlacedSlot<0,"retry remove");
 if(count==1)await Op(1,1782,Request(0,0));
 await Op(1,1782,Request(0,8));
 await Op(1,1782,Request(2,0));
 Check(leader.MiangRun==oldRun && leader.MiangPlacedSlot==8,"wrong slot");
 if(count==1){
  var reward=leader.CardEquipment;
  leader.CardEquipment=0;
  await Op(1,1782,Request(2,8));
  Check(leader.MiangRun==oldRun && leader.MiangPlacedSlot==8 && leader.FreeCardIndex<0 &&
   CharStore.GetFatigue(leader.Selected)==152,"missing card must block retry");
  leader.CardEquipment=reward;
 }
 var town=leader.PreDungeonTown;
 var gold=CharStore.GetGold(leader.Selected);
 await Op(1,1782,Request(2,8));
 Check(leader.MiangRun!=oldRun && !oldRun.DamagedMailSent && leader.PreDungeonTown==town &&
  CharStore.GetGold(leader.Selected)>gold && online.Values.All(m=>m.Phase=="DungeonSelect" && !m.SettlementPublished && m.CardRound==null),"retry reward and transfer");
 await Op(1,1782,Request(2,8));
 foreach(var m in online.Values){
  Check(CharStore.GetFatigue(leader.Selected)==152 && JadeInventory.ReadCompasses(leader.Selected).Any(c=>c.Slot==8),"early charge");
  await Op(m.Selected.Id,37,new byte[8]);
 }
 await Op(1,37,new byte[8]);
 Check(online.Values.All(m=>m.Phase=="Dungeon" && m.DungeonId==cat.FindCompass(nextTicket).DungeonId && CharStore.GetFatigue(m.Selected)==152-cat.FindCompass(nextTicket).EntryFatigue) &&
  !JadeInventory.ReadCompasses(leader.Selected).Any(c=>c.Slot==8),"retry charge");
 Console.WriteLine($"PASS retry members={count}");
 }
 if(count==1){
  await Op(1,1782,Request(0,0));
  Check(leader.MiangPlacedSlot==0,"place before town");
 }
 foreach(var s in online.Values)await Op(s.Selected.Id,42,[]);
 Check(leader.MiangPlacedSlot<0 && leader.MiangPlacedItem==null,"clear placement");
 Check(online.Values.All(s=>s.MiangRun==null&&s.Phase=="Town"),"return");
 Console.WriteLine($"PASS scenario={scenario} members={count} enter, room, clear, settle, return");
}
