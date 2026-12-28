using FreshRoot;
using System.Text.Json;

// Run with dotnet run -c Release --project tools/QuestRegression
static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

// Representative collection drops from both quest tables and Shonan tickets.
foreach (long item in new long[] { 4363, 10164801, 10164802, 10157840, 4730, 4731, 4726, 4727 })
    Check(CharStore.CategoryRange(item) == (177, 232), $"quest tab {item}");
Console.WriteLine("PASS collection and ticket tab routing");

var row = new CharRow(1, "local", 0, "sample", 47, 11, CharStore.NewState(11, 47, 4));
var inventory = CharStore.GetInventory(row);
foreach (long ticket in new long[] { 490710141, 490710142 })
    Check(!inventory.Any(it => it.ItemId == ticket), $"no automatic ticket {ticket}");
Check(CharStore.WeaponMatchesJob(11, 101040195) && !CharStore.WeaponMatchesJob(11, 114000009), "weapon job");

var hunt = row with { StateJson = JsonSerializer.Serialize(new {
    grow_type = 4, accepted_quests = new[] { 3263 }, completed_quests = Array.Empty<int>(),
    epic_hunt_counts = new Dictionary<int, int[]> { [3263] = new[] { 0, 4 } }
}) };
const uint remaining = 20 | (11 << 9);
Check(BitConverter.ToUInt32(Packets.AcceptQuestAck(3263, hunt), 3) == remaining, "accept progress");
Check(BitConverter.ToUInt32(Packets.ActiveQuestList(new uint[] { 3263 }, hunt), 6) == remaining, "active progress");
Check(EpicQuests.HuntRemaining(hunt, 3263) == 31, "server remaining");
Check(SirocoQuestChain.ForQuest(3260)?.Boss == 70107 && Packets.RoomMonsterCount(70107) == 0, "story end room");

var story = row with { StateJson = """{"grow_type":4,"completed_quests":[3234],"accepted_quests":[4740]}""" };
Check(QuestCatalog.NextEpic(story, 3234) == 3235, "direct successor");
Check(!QuestCatalog.CanRequestStory(story, 3249) && !QuestCatalog.CanRequestStory(story, 3609), "story prerequisites");
Check(!CharStore.GetAcceptedQuests(story).Contains(3235u), "manual acceptance");

foreach (uint actor in new uint[] { 439, 429 })
{
    var volts = new SettlementExperience();
    volts.Record(0, 13128, 59516, actor);
    volts.Record(0, 13128, 61635, actor + 1);
    var clear = Packets.ClearReward(344958, 1107, kills: volts);
    Check(volts.Total == 26256 && volts.Named == 13128 && BitConverter.ToUInt32(clear,155) == 1 &&
          BitConverter.ToUInt32(clear,159) == actor && BitConverter.ToUInt32(clear,163) == 1, "Million Volt named row " + actor);
}
// Story aliases without the named flag. Reusing a template as a boss must preserve the rank.
foreach (uint code in new uint[]{56470,59517,56467,58006,59514,59038,56315,58544,109010967,109011604,109011606,109012980})
{
    var later = new SettlementExperience();
    later.Record(0,13128,code,419);
    later.Record(0,0,code,420);
    later.Record(3,13128,code,421);
    var summary = Packets.ClearReward(2440326,1107,kills:later);
    Check(later.Total==26256 && Enumerable.Range(0,6).Select(i=>BitConverter.ToUInt32(summary,151+i*4))
        .SequenceEqual(new uint[]{13128,2,419,1,420,1}), $"later story named and boss {code}");
}
var powerStation = new SettlementExperience();
powerStation.Record(0, 13128, 59031, 451);
powerStation.Record(0, 13128, 59516, 463);
powerStation.Record(3, 13128, 107000926, 477);
for (uint i=0; i<75; i++) powerStation.Record(0,13128,61635,500+i);
var powerClear = Packets.ClearReward(2440326,1107,kills:powerStation);
Check(Enumerable.Range(0,6).Select(i=>BitConverter.ToUInt32(powerClear,151+i*4))
    .SequenceEqual(new uint[]{13128,2,451,1,463,1}) &&
    BitConverter.ToUInt32(powerClear,powerClear.Length-64)==1023984,"Power station N35 elite counts, boss and actual EXP");
var kills = new SettlementExperience();
kills.Record(0, 3780, 59762, 412);
kills.Record(0, 3780, 70140, 426);
kills.Record(3, 2520, 70141, 434);
var packet = Packets.ClearReward(344958, 1107, paidCost: SettlementCardRound.PaidCost, kills: kills);
var pos = 151;
uint Read()
{
    uint value = BitConverter.ToUInt32(packet, pos);
    pos += 4;
    return value;
}
Check(Read() == 2520 && Read() == 2, "boss and named count");
Check(Read() == 412 && Read() == 1 && Read() == 426 && Read() == 1, "named actor counts");
for (int group = 0; group < 8; group++) pos += 1 + packet[pos] * 8;
Check(Read() == 4000 && BitConverter.ToUInt32(packet, packet.Length - 64) == 10080, "cards and kill total");
kills.Reset();
Check(kills.NamedActors.Count == 0 && kills.Total == 0, "next run");
// Quest 3668, dungeon 76. Preserve both kill and clear totals.
kills.Record(0,17880,57051,454);
kills.Record(0,17880,107000216,408);
kills.Record(3,17880,56162,424);
for(int i=0;i<69;i++)kills.Record(0,17880,61455,(uint)i+500);
packet=Packets.ClearReward(2521836,1107,kills:kills);
pos=151;
Check(Read()==17880&&Read()==2&&Read()==408&&Read()==1&&Read()==454&&Read()==1,"young dragons by actor");
Check(kills.Total==1287360&&BitConverter.ToUInt32(packet,packet.Length-64)==1287360&&BitConverter.ToUInt32(packet)==2521836,"no double award");
kills.Reset();
// Supply depot, quest 3545. Four AM-9s share one monster code in room 92394.
foreach (uint actor in new uint[] { 437, 439, 438, 440 })
    kills.Record(0, 13958, 56006, actor);
foreach (var (code, count) in new (uint, int)[] { (61005, 16), (61006, 12), (61009, 11), (61216, 7) })
    for (uint i = 0; i < count; i++) kills.Record(0, 13958, code, code + i * 100);
kills.Record(3, 13958, 61018, 448);
Check(kills.Named == 55832 && kills.Total == 711858, "AM-9 included once in kill total");
packet = Packets.ClearReward(1714812, 1, paidCost: SettlementCardRound.PaidCost, kills: kills);
pos = 151;
Check(Read() == 13958 && Read() == 4, "supply depot boss and named count");
for (uint actor = 437; actor <= 440; actor++)
    Check(Read() == actor && Read() == 1, "AM-9 actor count");
for (int group = 0; group < 8; group++) pos += 1 + packet[pos] * 8;
Check(Read() == 4000 && BitConverter.ToUInt32(packet, packet.Length - 64) == 711858, "supply depot cards and total");
kills.Reset();
kills.Record(3, 13958, 56006, 437);
Check(kills.NamedActors.Count == 0 && kills.Boss == 13958, "explicit AM-9 rank preserved");
kills.Reset();
Console.WriteLine("PASS no automatic tickets, equipment, story, hunts, settlement and cards");

uint[] chess = [3469, 3476];
Check(EpicQuests.FindSubMapClears(95047,0,0,chess,160).Single().SubQuest==3476,"normal chess boss");
Check(EpicQuests.FindSubMapClears(70347,3469,70347,chess,160).Single().SubQuest==3476,"story chess boss");
Check(EpicQuests.FindSubMapClears(95046,0,0,chess,160).Count==0,"chess intermediate room");
Check(EpicQuests.FindSubMapClears(95047,0,0,chess,159).Count==0,"different dungeon");
Check(EpicQuests.FindSubMapClears(95047,3468,0,chess,160).Count==0,"different story");
Check(EpicQuests.FindSubMapClears(95047,0,0,[3469],160).Count==0,"missing child");
Check(EpicQuests.FindSubMapClears(95047,0,0,[3476],160).Count==0,"missing parent");
Check(!EpicQuests.QuestClearReady(row,3469),"no chess credit");
var credited = row with { StateJson = """{"accepted_quests":[3469],"completed_quests":[3468,3476]}""" };
Check(EpicQuests.QuestClearReady(credited,3469),"chess ready to submit");
Console.WriteLine("PASS chess quest 3469");

// PVF 3458 and 3469 auto-close their child quests without separate C34 requests.
{
    const long shard = CharStore.DestructionFragment;
    long Held(CharRow r)=>QuestCollectionDrops.Held(r,shard);
    var root=Path.Combine(Path.GetTempPath(),"shards-"+Guid.NewGuid());
    Directory.CreateDirectory(Path.Combine(root,"state"));
    CharRow Fixture(int id,int amount,uint[] active,uint[] done)=>new(id,"hero",id,"fixture",68,11,
        JsonSerializer.Serialize(new{inventory=new[]{new long[]{181,shard,amount}},accepted_quests=active,completed_quests=done}));
    uint[] previous=[3449,3456,3472,3458,3473,3460,3476,3477,3469,3483,3508];
    var albert=Fixture(1,4,[3458,3473],[3449,3456,3472]);
    var chessHero=Fixture(2,6,[3469,3476],[3458,3473,3460]);
    var legacy=Fixture(3,6,[3509],previous);
    var insufficient=Fixture(4,2,[3458,3473],[3472]);
    var direct=Fixture(5,4,[3458,3473],[3449,3456,3472]);
    File.WriteAllText(Path.Combine(root,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{albert,chessHero,legacy,insufficient,direct}}));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var store=new CharStore(cfg,new FileLog(root),root);
    Check(!store.PostgresUp,"isolated");
    var result=store.CompleteQuests("hero",1,[3458,3472,3473],true);
    Check(Held(result.Row)==5&&result.Completed.Contains(3473u),"Albert exchange 4-3+4");
    Check(Held(store.CompleteQuests("hero",1,[3458,3472,3473],true).Row)==5,"Albert duplicate");
    Check(store.CompleteQuests("hero",4,[3458,3472,3473],true).Row==null&&store.FindCharacter(4)==insufficient,"short exchange rollback");
    Check(Held(store.CompleteQuests("hero",2,[3476],true).Row)==9,"chess grants three");
    Check(Held(store.CompleteQuests("hero",2,[3469,3476,3477],true).Row)==9,"chess turn in exactly once");
    var repaired=store.RepairDestructionFragments(legacy);
    Check(Held(repaired)==10&&store.RepairDestructionFragments(repaired)==repaired,"old 6/10");
    Check(NpcQuests.Remaining(repaired,3509)!=0&&store.FinishQuestNpc(repaired,3509).Row==null,"Messer still required");
    var met=store.MeetQuestNpc(repaired,3509);
    Check(met!=null&&NpcQuests.Remaining(met,3509)==0,"Messer ready");
    var finish=store.FinishQuestNpc(met,3509).Row;
    Check(finish!=null&&Held(finish)==0&&Held(store.RepairDestructionFragments(finish))==0,"turn in ten once");
    Check(store.FinishQuestNpc(met,3509).Row==null,"stale turn in");
    Check(Held(store.RepairDestructionFragments(Fixture(6,6,[3509],[3508])))==6,"no unearned shards");
    Check(QuestCollectionDrops.Remaining(direct,3473)==0&&QuestCollectionDrops.Remaining(insufficient,3473)!=0,"exchange requirements");
    var exchange=store.FinishQuestCollection(direct,3473);
    Check(exchange.Row!=null&&Held(exchange.Row)==5&&exchange.Updates.Single().Count==5,"direct exchange");
    Check(store.FinishQuestCollection(direct,3473).Row==null,"direct exchange stale");
    Check(Held(store.CompleteQuests("hero",5,[3458,3472,3473],true).Row)==5,"direct exchange parent");
    Console.WriteLine("PASS Albert 3458/3473, chess 3476, legacy 3509, NPC, consumption, replay");
}

{
    var dir=Path.Combine(Path.GetTempPath(),"cubequest-"+Guid.NewGuid());
    Directory.CreateDirectory(Path.Combine(dir,"state"));
    CharRow CubeHero(int id,int cubes,bool full=false){
        var bag=new List<int[]>{new[]{367,3037,cubes}};
        if(full)for(int i=9;i<=64;i++)bag.Add([i,100060745,1]);
        return new CharRow(id,"hero",0,"test",id==1?69:95,11,JsonSerializer.Serialize(new{inventory=bag,completed_quests=new[]{649,650,2636},accepted_quests=new[]{676,677,2711},ex_equip_slot_stat=19}));
    }
    var hero=CubeHero(1,1615);var poor=CubeHero(2,199);var full=CubeHero(3,1615);var packed=CubeHero(4,1615,true);
    File.WriteAllText(Path.Combine(dir,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero,poor,full,packed}}));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var store=new CharStore(cfg,new FileLog(dir),dir);
    Check(store.FinishQuestCollection(poor,677).Row==null&&store.FindCharacter(2)==poor,"199 cubes");
    Check(store.FinishQuestCollection(packed,677).Row==null&&store.FindCharacter(4)==packed,"full equipment bag rollback");
    foreach(var (id,qty,reward) in new[]{(677u,200,100350730),(676u,100,100341663),(2711u,300,100390006)}){
        var before=id==2711?full:hero;
        Check(BitConverter.ToUInt32(Packets.AcceptQuestAck(id,before),3)==0&&BitConverter.ToUInt32(Packets.ActiveQuestList([id],before),6)==0,"ready on accept and login");
        var after=store.FinishQuestCollection(before,id).Row;
        Check(after!=null&&QuestCollectionDrops.Held(after,3037)==QuestCollectionDrops.Held(before,3037)-qty&&QuestCollectionDrops.Held(after,reward)==1&&CharStore.GetEquipSlotStat(after)==19,"equipment and cubes "+id);
        Check(store.FinishQuestCollection(before,id).Row==null,"duplicate");

        if(id==677)hero=full;
        if(id==676)full=after;

    }
    Console.WriteLine("PASS equipment cube hand-in 676/677/2711");
}

foreach(uint gateId in new uint[]{92271,92291})
{
    var gateKills=new HashSet<uint>{402,403,404,405};
    Check(Packets.RoomMonsterCount(gateId)==4 && Packets.ClearedEnemyCount(gateId,gateKills)==4,"gate enemy count");
    Check(Packets.ClearedEnemyCount(gateId,new HashSet<uint>{406})==0,"walker does not count");
    var spawn=Packets.GateStoryRoom(gateId,1,null,false);
    Check(spawn.SequenceEqual(Packets.StartMap(gateId,1)),"native entry packet");
    Check(Enumerable.Range(0,spawn[18]).Count(i=>BitConverter.ToUInt32(spawn,27+22*i)==61235)==1,"one native walker");
    Check(spawn[18]==(gateId==92271?6:5),"gate spawn count");
    for(int i=0;i<4;i++)
        Check(BitConverter.ToUInt32(spawn,19+i*22+17)==100 && spawn[19+i*22+21]==0,"gate enemy team");
    foreach(var gatePacket in new[]{spawn,Packets.StartMap(gateId,1,gateKills)})
    {
        int offset=gatePacket==spawn?19+4*22:19;
        Check(BitConverter.ToUInt32(gatePacket,offset+2)==4 && BitConverter.ToUInt16(gatePacket,offset+6)==406
            && BitConverter.ToUInt32(gatePacket,offset+8)==61235 && BitConverter.ToUInt32(gatePacket,offset+17)==200
            && gatePacket[offset+21]==1,"AT-5T team and placement");
        if(gateId==92271)
            Check(BitConverter.ToUInt32(gatePacket,offset+24)==0 && BitConverter.ToUInt32(gatePacket,offset+30)==27011
                && gatePacket[offset+35]==5 && gatePacket[offset+43]==1,"gate friendly APC");
    }
}
foreach(uint map in new uint[]{92271,92291}){
    var dead=new HashSet<uint>{402,403,404,405};
    for(int repeat=0;repeat<2;repeat++){
        var back=Packets.GateStoryRoom(map,1,dead,true);
        Check(back.Length==23 && back[18]==0 && dead.Count==4,"no duplicate parked AT-5T or Maiwenn");
    }
    var partial=Packets.GateStoryRoom(map,1,new HashSet<uint>{402},true);
    Check(partial[18]==3 && BitConverter.ToUInt16(partial,25)==403,"live enemies preserved");
}
Check(Packets.GateStoryRoom(92270,1,null,false).SequenceEqual(Packets.StartMap(92270,1)),"first visit boss unchanged");
Check(Packets.GateStoryRoom(92272,1,null,true).SequenceEqual(Packets.StartMap(92272,1)),"adjacent room unchanged");
Console.WriteLine("PASS Ghent North Gate AT-5T first entry and revisit 3529/3533");
{
    var q=SirocoQuestChain.ForQuest(3533)!;
    var room=q.Rooms.Single(r=>r.Id==92292);
    var seen=new HashSet<uint>();
    byte[] Visit()=>Packets.ResumeBarrierRoom(room.Id,seen)
        ? Packets.ResumeStoryRoom(room.X,room.Y,523124044u)
        : Packets.GateStoryRoom(room.Id,523124044u,null,false);
    Check(Visit()[13]==1 && Visit().Length==155,"3533 first visit");
    seen.Add(room.Id);
    var back=Visit();
    Check(back.Length==16 && back[0]==room.X && back[1]==room.Y && back[2]==0 && back[13]==0 && Visit().SequenceEqual(back),"3533 retain barricade state");
    seen.Clear();
    Check(Visit()[13]==1 && !Packets.RetainGateRoom(88,3530) && !Packets.RetainGateRoom(87,3533),"fresh run and other layouts");
    uint[] barriers={884u,21744u,33201u,43085u,53195u,57386u,76573u,92220u,311266u,655944u,292106939u,92271u,92291u,92292u};
    foreach(var id in barriers){
        Check(!Packets.ResumeBarrierRoom(id,seen),"fresh barrier room");
        seen.Add(id);
        Check(Packets.ResumeBarrierRoom(id,seen),"barrier room revisited");
    }
    seen.Add(0);
    Check(!Packets.ResumeBarrierRoom(0,seen),"unrelated room");
    Console.WriteLine("PASS 92293 to 92292 resume and new run");
}

{
    var entry=Packets.GateStoryRoom(92270,1,null,false);
    Check(entry[18]==16 && Packets.RoomMonsterCount(92270)==13,"3528 native walker + 2 soldiers");
    int walkerPos=19+22*13;
    Check(BitConverter.ToUInt16(entry,walkerPos+6)==463 && BitConverter.ToUInt32(entry,walkerPos+8)==61235
        && BitConverter.ToUInt32(entry,walkerPos+17)==0,"3528 native AT-5T");
    for(int i=0;i<13;i++)Check(BitConverter.ToUInt32(entry,19+22*i+17)==100,"3528 hostile team");
    for(int i=0;i<2;i++){
        int soldierPos=19+22*(14+i);
        Check(BitConverter.ToUInt32(entry,soldierPos+2)==i && BitConverter.ToUInt32(entry,soldierPos+8)==10448 && entry[soldierPos+21]==1,"3528 soldiers");
    }
    Console.WriteLine("PASS 3528 boss and friendly cast");
}


foreach(uint entrance in new uint[]{92263,92271,92280}){
    var dead=new HashSet<uint>{402,403,404,405};
    var expectedActor=entrance switch {92263u=>466,92271u=>512,_=>540};
    var scene=Packets.GateStoryRoom(entrance,1,dead,false);
    int apc=19+(entrance==92271?22:0);
    Check(scene[18]==(entrance==92271?2:1) && BitConverter.ToUInt32(scene,apc+2)==0 && BitConverter.ToUInt16(scene,apc+6)==expectedActor
        && BitConverter.ToUInt32(scene,apc+8)==27011 && scene[apc+13]==5 && scene[apc+21]==1,"Maiwenn APC 0 after enemies die");
    Check(Packets.RoomMonsterCount(entrance)==4 && Packets.ClearedEnemyCount(entrance,dead)==4,"Maiwenn friendly");
}
Console.WriteLine("PASS North Gate Maiwenn 3528/3529/3530 and walker faction 0/200/200");
{
    var layout3548=SirocoQuestChain.ForQuest(3548)!;
    Check(layout3548.First==92416 && layout3548.Boss==92425 && layout3548.Target==92425,"3548 target");
    var dead=new HashSet<uint>{402,403,404,405,406};
    var escort=Packets.StartMap(92416,1,dead);
    Check(escort[18]==1 && BitConverter.ToUInt32(escort,27)==812 && escort[32]==5 && escort[40]==1
        && Packets.RoomMonsterCount(92416)==5 && Packets.GateStoryRoom(92416,1,dead,true)[18]==0,"3548 escort once");
    var end=Packets.StartMap(92425,1);
    Check(end[0]==7 && end[1]==1 && end[18]==5 && BitConverter.ToUInt32(end,49)==62922
        && BitConverter.ToUInt32(end,115)==63821,"3548 preserve cinematic indexes");
    Check(Packets.RoomMonsterCount(92425)==4 && Packets.ClearedEnemyCount(92425,[467,469,470,471])==3
        && Packets.ClearedEnemyCount(92425,[467,468,469,470])==4,"3548 real boss required, no dummy");
    Console.WriteLine("PASS 3548 escort, boss, dummy and exit");
}

{
    string folder=Path.Combine(Path.GetTempPath(),"options439-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    try {
        var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
        var first=new CharRow(1,"options",0,"first",72,11,CharStore.NewState(11,72,4));
        var other=first with {Id=2,Name="other",Slot=1};
        File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{first,other}}));
        CharStore Open()=>new CharStore(cfg,new FileLog(folder),folder);
        var a=Open();
        var original=CharStore.CharacterOptions376(first);
        Check(CharStore.ValidCharacterOptions(original),"default 376");
        var locked=original.ToArray(); locked[260]=8; locked[261]=0; locked[380]=42;
        var server439=new GameServer(cfg,a,new FileLog(folder));
        var session439=new GameSession{Selected=first,Account=first.AccountId,Authed=true,Phase="Dungeon"};
        session439.Roster.Add(first);
        const System.Reflection.BindingFlags flags439=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var online439=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags439)!.GetValue(server439)!;
        void Receive439(byte[] data){
            var task=(Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags439)!.Invoke(server439,new object[]{Stream.Null,session439,"local",(ushort)439,data})!;
            task.GetAwaiter().GetResult();
        }
        Receive439(locked);
        Check(CharStore.CharacterOptions376(a.FindCharacter(1)).SequenceEqual(original),"439 stale session");
        online439[1]=session439;
        Receive439(locked);
        Check(CharStore.CharacterOptions376(session439.Selected).SequenceEqual(locked) && CharStore.CharacterOptions376(session439.Roster[0]).SequenceEqual(locked),"439 dispatch and roster");
        var saved=a.FindCharacter(1);
        Check(saved!=null && saved.Job==first.Job && saved.Level==first.Level,"439 save");
        var b=Open();
        Check(CharStore.CharacterOptions376(b.FindCharacter(1)).SequenceEqual(locked),"439 restart");
        Check(CharStore.CharacterOptions376(b.FindCharacter(2)).SequenceEqual(original),"439 per character");
        var bad=locked.ToArray();bad[0]=1;
        Check(b.SaveCharacterOptions439(saved!,bad)==null && b.SaveCharacterOptions439(saved!,locked[..515])==null,"439 malformed");
        Check(CharStore.CharacterOptions376(Open().FindCharacter(1)).SequenceEqual(locked),"439 rejects invalid overwrite");
        Check(b.SaveCharacterOptions439(saved!,original)!=null && CharStore.CharacterOptions376(Open().FindCharacter(1)).SequenceEqual(original),"439 unlock");
        Console.WriteLine("PASS options439 -> restart -> select376, isolation, malformed, unlock");
    } finally { Directory.Delete(folder,true); }
}

{
    CharRow Midnight(uint[] done,uint[] active) => row with {Level=73,StateJson=JsonSerializer.Serialize(new {completed_quests=done,accepted_quests=active})};
    var talking=Midnight([3539],[3540,3564,4741]);
    var waiting=Midnight([3539,3564],[3540,3565,4741]);
    var cleared=Midnight([3539,3564,3565],[3540,4741]);
    Check(!EpicQuests.QuestClearReady(talking,3540) && !EpicQuests.QuestClearReady(waiting,3540),"3540 premature turn-in");
    Check(!EpicQuests.QuestClearReady(Midnight([3539,3565],[3540]),3540),"3540 requires meeting too");
    Check(BitConverter.ToUInt32(Packets.ActiveQuestList([3540,3565,4741],waiting),6)==1,"3540 pending in 561");
    var route=SirocoQuestChain.ForDungeon(83,[3540,3565,4741],3540);
    Check(route?.Quest==3565 && route.Rooms.Any(r=>r.Id==92360),"3540 midnight route");
    Check(EpicQuests.FindSubMapClears(92360,3565,route!.Boss,[3540,3565],83).Any(v=>v.SubQuest==3565),"3540 map credit");
    Check(EpicQuests.QuestClearReady(cleared,3540) && BitConverter.ToUInt32(Packets.ActiveQuestList([3540,4741],cleared),6)==0,"3540 ready after both");
    Console.WriteLine("PASS Midnight Operation 3540: NPC 3564 -> map 92360 / 3565 -> turn-in");
}

{
    var cartel=SirocoQuestChain.ForQuest(3600);
    Check(cartel.First==53310 && cartel.Boss==53318 && cartel.Rooms.Any(r=>r.Id==37055 && r.Layer && r.X==0 && r.Y==4),"Cartel landing");
    var landing=Packets.StartMap(37055,1);
    Check(landing[18]==8 && Packets.RoomMonsterCount(37055)==7 && Packets.IsExtendedFriend(37055,5577)
        && BitConverter.ToUInt32(landing,19+7*22+8)==27016,"scene 16415 escort and guards");
    using var castStream=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.story-cast.json")!;
    var catalog=JsonSerializer.Deserialize<Dictionary<uint,int[][]>>(castStream)!;
    Check(catalog.Count==271 && catalog.Values.Sum(r=>r.Length)==371,"PVF story cast coverage");
    foreach(var (map,cast) in catalog) {
        var body=Packets.StartMap(map,1);
        Check(!Packets.ResumeBarrierRoom(map,[]) && Packets.ResumeBarrierRoom(map,[map]),"story cast reentry "+map);
        int start=body[18]-cast.Length;
        Check(start>=0,"cast missing "+map);
        for(int i=0;i<cast.Length;i++) {
            int p=19+22*(start+i);
            var a=cast[i];
            Check(BitConverter.ToUInt32(body,p+2)==i && BitConverter.ToUInt16(body,p+6)==a[0]
                && BitConverter.ToUInt32(body,p+8)==a[1] && body[p+12]==a[2] && body[p+13]==a[3]
                && body[p+21]==1-a[4] && BitConverter.ToUInt32(body,p+17)==100*a[4],"story APC packet "+map);
            bool required=a[4]==1 && !(map==92452 && i==2);
            Check(Packets.IsStoryExtra(map,(uint)a[0])!=required
                && Packets.ClearedEnemyCount(map,[(uint)a[0]])==(required?1:0),"story APC gate "+map);
        }
    }
    foreach(var q in SirocoQuestChain.Layouts.Value) {
        var seenIds=new HashSet<ushort>();
        var additions=new HashSet<ushort>();
        foreach(uint map in q.Rooms.Select(r=>r.Id).Distinct()) {
            var p=Packets.StartMap(map,1);
            for(int i=0;i<p[18];i++){
                var id=BitConverter.ToUInt16(p,19+22*i+6);
                bool added=catalog.TryGetValue(map,out var cast) && i>=p[18]-cast.Length;
                if(added) additions.Add(id);
                Check(seenIds.Add(id) || !additions.Contains(id),"story actor collision "+q.Quest);
            }
        }
    }
    Check(catalog[92436][0][1]==10449 && catalog[92439][0][1]==10446 && catalog[92443][0][1]==27009
        && Packets.RoomMonsterCount(92439)==8,"3550 escort, Kon and Biyeon");
    Check(Packets.RoomMonsterCount(92452)==1 && Packets.ClearedEnemyCount(92452,[5488,5490])==0
        && Packets.ClearedEnemyCount(92452,[5489])==1,"3551 off-screen double");
    Check(Packets.RoomMonsterCount(53529)==1 && Packets.RoomMonsterCount(92224)==8,"hostile APCs");
    Console.WriteLine("PASS 371 APCs, 271 maps, all story actor IDs, reentry and combat gates");
}

{
    var folder=Directory.CreateTempSubdirectory("tower6062-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"tower",0,"test",95,11,JsonSerializer.Serialize(new{level=95,exp=CharStore.TotalExpForLevel(95),job=11,accepted_quests=Array.Empty<int>(),completed_quests=new[]{6061}}));
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Town",Stream=wire,
        Town=82,Area=0,AcceptedQuests=[]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;


    void Tower(ushort op,int len,uint arg,uint hint=0)
    {
        var data=new byte[len];
        BitConverter.GetBytes(arg).CopyTo(data,0);
        if(op==16)BitConverter.GetBytes(hint).CopyTo(data,16);
        if(op==34)data[4]=data[5]=255;
        if(op==39)data[4]=1;
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }
    Tower(31,6,(6065u<<16)|31);
    Check(!CharStore.GetAcceptedQuests(store.FindCharacter(1)).Contains(6065u),"tower rejects out of order");
    uint[] bosses=[25434,5447,10453,481];
    for(uint n=0;n<4;n++){
        uint q=6062+n, map=100000151+n;
        bool Done()=>CharStore.GetCompletedQuests(store.FindCharacter(1)).Contains(q);
        Tower(31,6,(q<<16)|31);
        Check(CharStore.GetAcceptedQuests(store.FindCharacter(1)).Contains(q),"tower accept "+q);
        Tower(33,6,(q<<16)|33);
        Tower(34,10,(q<<16)|34);
        Check(!Done() && !CharStore.WisdomReady(session.Selected,q),"tower early turn-in "+q);
        Tower(16,25,100000004,n%2==0?q:0);
        Check(session.SirocoChainQuest==q && session.MapId==map && SirocoQuestChain.ForQuest(q).Maze==n,"tower route "+q);
        Tower(37,8,0);
        Check(Packets.RoomMonsterCount(map)==1 && Packets.TryGetRoomMonster(map,402,out var code,out _,out _) && code==bosses[n],"tower APC "+q);
        if(n==3){
            Check(Packets.IsExtendedFriend(map,403),"tower sword");
            Tower(39,74,403);
        }
        Check(!session.SettlementStarted && !CharStore.WisdomReady(session.Selected,q),"tower waits for boss "+q);
        Tower(39,74,402);
        Check(session.SettlementStarted && CharStore.WisdomReady(store.FindCharacter(1),q),"tower clear "+q);
        Tower(39,74,402);
        Tower(46,42,0);
        Check(session.SettlementPublished,"tower settlement "+q);
        Tower(42,8,0);
        Tower(34,10,(q<<16)|34);
        Check(Done() && !CharStore.GetAcceptedQuests(store.FindCharacter(1)).Contains(q),"tower turn-in "+q);
        Tower(34,10,(q<<16)|34);
        Check(File.ReadLines(log.Path).Count(l=>l.Contains("quest-reward id=1 quest="+q+" "))==1,"tower reward once "+q);
        Console.WriteLine("PASS Tower accept, reject premature turn-in, boss, settle and turn-in "+q);
    }
}

foreach(bool bossFirst in new[]{true,false})
{
    var folder=Directory.CreateTempSubdirectory("furnace3858-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"furnace",0,"test",87,11,"""{"level":87,"job":11,"accepted_quests":[3858],"completed_quests":[3857]}""");
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=193,SirocoChainQuest=3858,MapId=70484,AcceptedQuests=[3858]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;

    void SendFurnace(ushort op,int length,uint arg=0)
    {
        var data=new byte[length];
        BitConverter.GetBytes(arg).CopyTo(data,0);
        if(op==45)data[10]=1;
        if(op==39)data[4]=data[5]=255;
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }
    SendFurnace(37,8);
    SendFurnace(45,100,0x103);
    Check(session.MapId==70487 && session.Phase=="DungeonSelect","3858 layer");
    SendFurnace(39,102,477);
    SendFurnace(117,39,476u<<16);
    if(bossFirst)SendFurnace(117,39,477u<<16);
    SendFurnace(37,8);
    SendFurnace(39,74,69292);
    Check(!session.SettlementStarted,"3858 no early clear");
    SendFurnace(33,6,(3858u<<16)|33);
    Check(CharStore.WisdomReady(store.FindCharacter(1),3858),"3858 ready");
    if(!bossFirst){
        Check(!session.SettlementStarted,"3858 wrong boss ignored");
        SendFurnace(117,39,477u<<16);
    }
    Check(session.SettlementStarted,"3858 cinematic clear");
    SendFurnace(117,39,477u<<16);
    SendFurnace(33,6,(3858u<<16)|33);
    Check(File.ReadLines(log.Path).Count(x=>x.Contains("story-scene-clear31"))==1,"3858 single clear");
    SendFurnace(46,42);
    Check(session.SettlementPublished,"3858 settlement");
    Console.WriteLine("PASS furnace 3858 bossFirst="+bossFirst);
}

foreach(var (quest,dungeon,boss,layer,coord,actor) in new[]{
    (3984u,312u,76979u,76989u,0x200u,461u),
    (3991u,313u,77037u,77038u,0x007u,0u)})
foreach(bool early in new[]{true,false})
{
    var folder=Directory.CreateTempSubdirectory("layer-clear-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"furnace",0,"test",90,11,$$"""{"level":90,"job":11,"accepted_quests":[{{quest}}],"completed_quests":[{{quest-1}}]}""");
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=dungeon,SirocoChainQuest=quest,MapId=boss,AcceptedQuests=[quest]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;

    void SendScene(ushort op,int length,uint arg=0)
    {
        var data=new byte[length];
        BitConverter.GetBytes(arg).CopyTo(data,0);
        if(op==45)data[10]=1;
        if(op==39)data[4]=data[5]=255;
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }

    SendScene(37,8);
    if(early)SendScene(33,6,(quest<<16)|33);
    Check(!session.SettlementStarted,"scene must wait for layer "+quest);
    SendScene(45,100,coord);
    Check(session.MapId==layer && session.Phase=="DungeonSelect","scene move "+quest);
    if(actor!=0)SendScene(117,39,actor<<16);
    Check(!session.SettlementStarted,"scene must wait for loading "+quest);
    SendScene(37,8);
    if(!early){
        Check(!session.SettlementStarted,"scene missing trigger "+quest);
        SendScene(33,6,(quest<<16)|33);
    }
    Check(session.SettlementStarted && CharStore.WisdomReady(store.FindCharacter(1),quest),"scene ready "+quest);
    SendScene(33,6,(quest<<16)|33);
    Check(File.ReadLines(log.Path).Count(x=>x.Contains("story-scene-clear31"))==1,"single scene clear "+quest);
    SendScene(46,42);
    Check(session.SettlementPublished,"scene settlement "+quest);
    Console.WriteLine($"PASS layer {quest} early={early}");
}

foreach(bool rightFirst in new[]{true,false})
{
    var folder=Directory.CreateTempSubdirectory("strongleg3772-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"strongleg",0,"test",87,11,"""{"level":87,"job":11,"accepted_quests":[3772],"completed_quests":[3771]}""");
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=235,SirocoChainQuest=3772,MapId=310023,AcceptedQuests=[3772]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;
    void DispatchLeg(ushort op,uint arg=0)
    {
        var data=new byte[op switch{39=>74,45=>100,37=>8,_=>42}];
        BitConverter.GetBytes(arg).CopyTo(data,0);
        if(op==39)data[4]=1;
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }
    void MoveLeg(uint coord,uint map)
    {
        DispatchLeg(45,coord);
        Check(session.MapId==map && session.Phase=="DungeonSelect","3772 move "+map);
        DispatchLeg(37);
    }
    DispatchLeg(37);
    DispatchLeg(39,406);
    foreach(bool right in new[]{rightFirst,!rightFirst})
    {
        DispatchLeg(45,1);
        Check(session.MapId==310023,"3772 locked before both wings");
        MoveLeg(right?258u:256u,right?310025u:310024u);
        DispatchLeg(39,right?405u:404u);
        MoveLeg(257,310023);
        Check(!session.SettlementStarted && !CharStore.WisdomReady(session.Selected,3772),"3772 no early clear");
    }
    Check(File.ReadLines(log.Path).Count(line=>line.Contains("story-room quest=3772") &&
        line.Contains("to=310023 ") && line.Contains("create=0 resume=True"))==2,"3772 preserve Strongleg counter");
    MoveLeg(1,310026);
    DispatchLeg(39,402);
    Check(!session.SettlementStarted,"3772 wait for cinematic");
    DispatchLeg(39,403);
    Check(session.SettlementStarted && CharStore.WisdomReady(store.FindCharacter(1),3772),"3772 ready");
    DispatchLeg(46);
    Check(session.SettlementPublished,"3772 settlement");
    Console.WriteLine("PASS Strongleg 3772 both wings, cinematic and settlement rightFirst="+rightFirst);
}

{
    // Any previously loaded room is restored with create=0 (no rebuilt buildings,
    // no replayed entry animation, player keeps the portal entry position).
    Check(!Packets.CanResumeLoadedRoom(148,53629,new HashSet<uint>())
        && Packets.CanResumeLoadedRoom(148,53629,new HashSet<uint>{53629}),"loaded room helper 3442");
    var prisonRoot=Directory.CreateTempSubdirectory("prison3442-").FullName;
    var hero=new CharRow(1,"prison",0,"test",53,2,"""{"level":53,"job":2,"accepted_quests":[3442],"completed_quests":[3441]}""");
    var cfg=new AppConfig(); cfg.Database.Host="127.0.0.1"; cfg.Database.Port=1;
    var log=new FileLog(prisonRoot);
    Directory.CreateDirectory(Path.Combine(prisonRoot,"state"));
    File.WriteAllText(Path.Combine(prisonRoot,"state","store.json"), JsonSerializer.Serialize(new {Characters=new[]{hero},NextCharId=2}));
    var store=new CharStore(cfg,log,prisonRoot);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=148,SirocoChainQuest=3442,MapId=53628,AcceptedQuests=[3442]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;
    void Dispatch(ushort op,byte x=0,byte y=0)
    {
        var data=new byte[op==45?100:8];
        if(op==45){data[0]=x;data[1]=y;}
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }
    void Move(byte x,byte y,uint map,string expect)
    {
        Dispatch(45,x,y);
        Check(session.MapId==map && session.Phase=="DungeonSelect","3442 move "+map);
        Dispatch(37);
        Check(session.Phase=="Dungeon","3442 loaded "+map);
        Check(File.ReadLines(log.Path).Any(line=>line.Contains("story-room quest=3442")
            && line.Contains($"to={map} ") && line.Contains(expect)),"3442 room state "+map);
    }
    Dispatch(37);
    Move(2,2,53629,"create=1 resume=False");
    Move(2,3,53628,"create=0 resume=True");
    Move(2,2,53629,"create=0 resume=True");
    Console.WriteLine("PASS story room 3442 revisit restores loaded rooms with create=0");
}

{
    // Arden 3597 uses a normal-rank soldier as the only enemy in the boss room.
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    var folder=Directory.CreateTempSubdirectory("arden3597-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"arden",0,"test",80,11,CharStore.NewState(11,80,4));
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=93,SirocoChainQuest=3597,MapId=76098,AcceptedQuests=[3597]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;
    void SendArden(ushort op,uint actor=0){
        var data=new byte[op==39?74:42];
        if(op==39){BitConverter.GetBytes(actor).CopyTo(data,0);data[4]=1;}
        ((Task)typeof(GameServer).GetMethod("DispatchCoreAsync",flags)!.Invoke(game,[wire,session,"local",op,data])!).GetAwaiter().GetResult();
    }
    void PickupMaterial(uint key){
        ((Task)typeof(GameServer).GetMethod("HandleDungeonPickupAsync",flags)!.Invoke(game,[wire,session,BitConverter.GetBytes(key)])!).GetAwaiter().GetResult();
    }
    long Cloth()=>CharStore.GetInventory(store.FindCharacter(1)!).Where(i=>i.ItemId==3030).Sum(i=>i.Count);
    long initial=Cloth();
    session.GroundDrops[202900]=new(202900,2900,3030,1,76098);
    session.GroundDrops[202901]=new(202901,2901,3030,2,76098);
    PickupMaterial(202900);PickupMaterial(202900);PickupMaterial(202901);
    Check(Cloth()==initial+3 && session.GroundDrops[202900].Slot is >=121 and <=176
        && session.GroundDrops[202900].Slot==session.GroundDrops[202901].Slot,"material stack & duplicate");
    Console.WriteLine("PASS ground material pickup, stacking and replay");
    Check(SirocoQuestChain.ForQuest(3597).Boss==76099 && Packets.RoomMonsterCount(76099)==1,"Arden layout");
    foreach(uint actor in new uint[]{465,466,467}) SendArden(39,actor);
    Check(!session.SettlementStarted,"3597 no early clear");
    session.MapId=76099;
    SendArden(39,999);
    Check(!session.SettlementStarted,"3597 invalid kill");
    SendArden(39,468);
    Check(session.SettlementStarted && !session.SettlementPublished,"3597 normal-rank boss clear");
    SendArden(46);
    Check(session.SettlementPublished,"3597 settlement");
    var paid=CharStore.GetExp(store.FindCharacter(1)!);
    SendArden(39,468);SendArden(46);
    Check(CharStore.GetExp(store.FindCharacter(1)!)==paid,"3597 no duplicate settlement");
    Console.WriteLine("PASS Arden 3597 normal-rank final room, settlement and replay");
}
{
    using var stream=typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-materials.json")!;
    var rules=JsonSerializer.Deserialize<int[][]>(stream)!;
    var bad=rules.Select(r=>r[2]).Distinct().Where(id=>CharStore.FixedCubeSlot(id)<0 && CharStore.CategoryRange(id)!=(121,176)).ToArray();
    Check(bad.Length==0,"material tab "+string.Join(",",bad));
    var rng=new Random(94);
    var rolled=Enumerable.Range(0,10000).SelectMany(_=>DungeonRewards.StoryMaterials(77,62885,0,rng)).ToList();
    Check(rolled.Any(r=>r.Item==3332) && rolled.Any(r=>r.Item==3030) && rolled.Any(r=>r.Item==3027),"cartel world drops");
    Check(!DungeonRewards.StoryMaterials(77,0,0,rng).Any(),"invalid actor");
    Check(DungeonRewards.StoryMaterials(77,61194,0,rng).Contains((3296L,1L)),"native pearl");
    Check(DungeonRewards.StoryMaterials(77,61267,0,rng).Contains((3324L,1L)),"independent reward");
    using var additional=typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-extra-drops.json")!;
    var extra=JsonSerializer.Deserialize<int[][]>(additional)!;
    foreach(var rule in extra)
    {
        int tab=rule[3];
        // 徽章专属背包按 110 规则固定为 72 格（289-360）；其它故事页签仍为 56 格。
        // 奇异的矿石 2683441 为 [etc] 材料，归材料栏 121-176。
        var expectedRange = rule[2] == 2683441 ? (121, 176) : tab == 289 ? (289, 360) : (tab, tab + 55);
        Check(CharStore.CategoryRange(rule[2])==expectedRange, $"story tab {rule[2]}");
        Check(!DungeonRewards.IsStoryMaterial(rule[2]), $"duplicate material {rule[2]}");
        Check(rule.Length==(rule[0]>=2 ? 14 : 6), "drop rule shape");
        for(int tier=0;tier<5;tier++)
        {
            int rate=rule[rule[0]>=2?4+tier:4],count=rule[rule[0]>=2?9+tier:5];
            Check(rate is >=0 and <=1000000 && count>0, "drop rate/count");
        }
    }
    Check(!extra.Any(r=>r[2] is >=2540102 and <=2540107),"no platinum emblem drops");
    Check(extra.Where(r=>r[3]==289).Select(r=>r[2]).Distinct().Count()==23,"shining emblem pool");
    Check(extra.Count(r=>r[0]==0 && r[1]==82 && r[3]==289)==23,"power station emblems");
    Check(!extra.Any(r=>r[0]==0 && r[1]<25 && r[3]==289),"early levels");
    Check(!DungeonRewards.StoryExtras(82,0,0,rng).Any(),"no actor");
    var picks=new Random(3735);
    var sample=Enumerable.Range(0,100000).SelectMany(_=>DungeonRewards.StoryExtras(82,64017,0,picks)).ToArray();
    int emblems=sample.Count(x=>DungeonRewards.StoryDropTab(x.Item)==289);
    Check(emblems>0 && sample.Any(x=>x.Item==1111),"power station drops");
    foreach(var r in extra.Where(r=>r[0]==0 && r[1]==82))
    {
        bool Hit(int draw)=>DungeonRewards.StoryExtras(82,64017,0,new FixedStoryDraw(draw)).Any(x=>x.Item==r[2]);
        Check(Hit(r[4]-1) && !Hit(r[4]), $"story rate boundary {r[2]}");
    }
    Check(DungeonRewards.StoryExtras(66,66315,0,new FixedStoryDraw(3999)).Count(x=>x.Item==3671)==1,"monster card");
    Check(!DungeonRewards.StoryExtras(66,66315,0,new FixedStoryDraw(4000)).Any(x=>x.Item==3671),"monster card miss");
    Check(!DungeonRewards.StoryExtras(66,64017,0,new FixedStoryDraw(0)).Any(x=>x.Item==3671),"monster card binding");
    using var books=typeof(DungeonRewards).Assembly.GetManifestResourceStream("FreshRoot.story-book-drops.json")!;
    var groups=JsonSerializer.Deserialize<int[][]>(books)!;
    var pages=groups.SelectMany(g=>g.Skip(6).Where((_,idx)=>idx%2==0)).Distinct().ToArray();
    Check(pages.All(id=>CharStore.CategoryRange(id)==(65,120)), "book tab");
    Check(DungeonRewards.StoryExtras(20,59523,0,new FixedStoryDraw(0)).Count(r=>pages.Contains((int)r.Item))==1, "one page per story roll");
    Check(DungeonRewards.StoryExtras(20,59523,0,new FixedStoryDraw(0)).Contains((10149045L,1L)), "first story page");
    Check(!DungeonRewards.StoryExtras(20,59523,0,new FixedStoryDraw(2300)).Any(r=>pages.Contains((int)r.Item)), "page miss");
    Console.WriteLine($"PASS extra story drops {extra.Length} rules, {emblems} emblems in 100000 seeded rolls");
    Console.WriteLine($"PASS cartel 10000 kills {rolled.Count} world materials, {rolled.Select(r=>r.Item).Distinct().Count()} IDs, {rules.Length} rules");
}

{
    System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    var folder=Directory.CreateTempSubdirectory("gold43-").FullName;
    Directory.CreateDirectory(Path.Combine(folder,"state"));
    var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
    var hero=new CharRow(1,"arden",0,"test",80,11,CharStore.NewState(11,80,4));
    File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{hero}}));
    var log=new FileLog(folder);
    var store=new CharStore(cfg,log,folder);
    var game=new GameServer(cfg,store,log);
    using var wire=new MemoryStream();
    var session=new GameSession{Selected=hero,Account=hero.AccountId,Authed=true,Phase="Dungeon",Stream=wire,
        DungeonId=94,SirocoChainQuest=3600,MapId=53311,AcceptedQuests=[3600]};
    session.Roster.Add(hero);
    const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    ((System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!)[1]=session;
    void PickGold(uint key){
        ((Task)typeof(GameServer).GetMethod("HandleDungeonPickupAsync",flags)!.Invoke(game,[wire,session,BitConverter.GetBytes(key)])!).GetAwaiter().GetResult();
    }

    session.DungeonEnteredAt=DateTimeOffset.UtcNow;
    long Wallet()=>CharStore.GetGold(store.FindCharacter(1)!);
    store.SetGold(hero.AccountId,hero.Id,2030);
    session.GroundDrops[202000]=new(202000,2000,0,1100,53311);
    PickGold(202000);
    Check(Wallet()==3130 && session.GroundDrops[202000].Picked,"gold stale snapshot retry");
    PickGold(202000);
    Check(Wallet()==3130,"gold duplicate request");
    session.GroundDrops[202000]=session.GroundDrops[202000] with {Picked=false};
    session.Selected=hero;
    PickGold(202000);
    Check(Wallet()==3130,"gold persisted receipt replay");
    session.GroundDrops[202001]=new(202001,2001,0,111,53312);
    PickGold(202001);
    Check(Wallet()==3130 && !session.GroundDrops[202001].Picked,"gold wrong room");
    session.MapId=53312;
    session.Selected=store.SetGold(hero.AccountId,hero.Id,int.MaxValue-110);
    PickGold(202001);
    Check(Wallet()==int.MaxValue-110 && !session.GroundDrops[202001].Picked,"gold overflow leaves drop");
    store.SetGold(hero.AccountId,hero.Id,2000);
    PickGold(202001);
    Check(Wallet()==2111 && session.GroundDrops[202001].Picked,"gold after wallet change");
    Console.WriteLine("PASS gold pickup retry, replay, room, overflow and recovery");
}

foreach(var n in new[]{2,3,4}){
 const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
 var folder=Directory.CreateTempSubdirectory("party-pickup-").FullName;
 Directory.CreateDirectory(Path.Combine(folder,"state"));
 var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
 var heroes=Enumerable.Range(1,n).Select(i=>new CharRow(i,"party"+i,0,"hero"+i,80,11,CharStore.NewState(11,80,4))).ToArray();
 File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=heroes}));
 var log=new FileLog(folder);var store=new CharStore(cfg,log,folder);
 var game=new GameServer(cfg,store,log);var gs=typeof(GameServer);
 var hub=(PartyHub)gs.GetField("_parties",flags)!.GetValue(game)!;
 var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)gs.GetField("_online",flags)!.GetValue(game)!;
 uint id=0;
 var group=heroes.Select(h=>{
  var row=store.SetGold(h.AccountId,h.Id,2030)!;
  id=hub.Join(id,h.AccountId,(uint)h.Id).PartyId;
  var s=new GameSession{Selected=row,Account=h.AccountId,Authed=true,Phase="Town",Stream=new MemoryStream(),Peer=h.Id,PartyId=id};
  s.Roster.Add(row); online[h.Id]=s;return s;
 }).ToArray();
 Task Send(GameSession s,ushort op,uint x=0){
  var b=new byte[op switch{16=>25,37=>8,45=>100,39=>74,43=>20,_=>8}];
  BitConverter.GetBytes(x).CopyTo(b,0);if(op==39)b[4]=1;
  return (Task)gs.GetMethod("DispatchAsync",flags)!.Invoke(game,[s.Stream,s,"local",op,b])!;
 }
 await Send(group[0],16,94);
 Check(group.All(p=>p.Phase=="DungeonSelect" && p.DungeonId==group[0].DungeonId),"party leader entry "+n);
 foreach(var s in group)await Send(s,37);

 foreach(var s in group){await Send(s,45,1025);await Send(s,37);}

 await Send(group[0],39,402);
 Check(group.All(s=>s.RoomKills.Contains(402) && s.MapId==53311),"shared kill "+n);
 var counts=group.Select(s=>s.GroundDrops.Count).ToArray();
 await Send(group[^1],39,402);
 Check(counts.SequenceEqual(group.Select(s=>s.GroundDrops.Count)),"duplicate kill");
 var roll=gs.GetMethod("RollStoryDropsWithRandom",flags)!;
 int seed=Enumerable.Range(0,1000).First(i=>DungeonRewards.StoryLoot(77,0,0,n,new Random(i)).Any(d=>d.Item==0));
 var coins=group.Select((s,i)=>((List<DungeonGroundDrop>)roll.Invoke(game,[s,(ushort)403,new Random(seed+i)])!).Single(d=>d.Item==0)).ToArray();
 Check(coins.Distinct().Count()==1,"same coin "+n);
 var coin=coins[0];
 long Balance(GameSession s)=>CharStore.GetGold(store.FindCharacter(s.Selected.Id)!);
 long start=group.Sum(Balance);
 await Task.WhenAll(group.Select(s=>Task.Run(()=>Send(s,43,coin.Key))));
 await Task.WhenAll(group.Select(s=>Send(s,43,coin.Key)));
 Check(group.Sum(Balance)==start+coin.Count && group.All(s=>s.GroundDrops[coin.Key].Picked),"credit once "+n);
 foreach(var s in group)s.Stream.Dispose();
 Console.WriteLine($"PASS party {n} shared kill, concurrent gold and replay");
}

{
 foreach(var (box,item) in new (int,uint)[]{(10313512,100050885),(10313513,100060746),(10313514,100070687),
   (10313515,100080710),(10313516,100090512),(10313517,100301120),(10313518,100345236),(10313658,101000856)})
 {
  var hero=row with{Level=100,StateJson=JsonSerializer.Serialize(new{inventory=new[]{new[]{65,box,1}}})};
  var body=new byte[14];body[0]=65;body[2]=1;BitConverter.GetBytes(item).CopyTo(body,8);
  var plan=GiftCatalog.Build(hero,body,0,0);
  Check(plan.Inventory.Any(i=>i.ItemId==item)&&!plan.Inventory.Any(i=>i.ItemId==box),"free highest box "+box);
 }
 var other=row with{Level=100,StateJson=JsonSerializer.Serialize(new{inventory=new[]{new[]{65,1260,1}}})};
 // Item 1260 declares a shop price. Opening an owned box consumes the box
 // once and grants its contents without asking for a second purchase.
 var opened=GiftCatalog.Build(other,[65,0,1,0,0,0],0,0);
 Check(!opened.Inventory.Any(i=>i.ItemId==1260) && opened.Rewards.Count>0,"owned gift opens without a second material charge");
 var folder=Directory.CreateTempSubdirectory("reinforce-").FullName;
 Directory.CreateDirectory(Path.Combine(folder,"state"));
 var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
 var sample=row with{Level=100,StateJson=JsonSerializer.Serialize(new{inventory=new[]{new[]{9,100070687,1},new[]{65,10305815,2}}})};
 File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{sample}}));
 var store=new CharStore(cfg,new FileLog(folder),folder);
 var game=new GameServer(cfg,store,new FileLog(folder));
 var session=new GameSession{Selected=store.FindCharacter(sample.Id),Account=sample.AccountId,Authed=true,Phase="Town",Stream=new MemoryStream()};
 const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
 var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!;
 online[sample.Id]=session;
 async Task Upgrade(byte method){
  var body=new byte[20];body[0]=method;body[2]=9;BitConverter.GetBytes(100070687u).CopyTo(body,4);
  body[8]=65;body[10]=body[11]=255;
  await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(game,[session.Stream,session,"local",(ushort)80,body])!;
 }
 await Upgrade(1);
 Check(CharStore.GetInventory(store.FindCharacter(sample.Id)).Single(i=>i.Slot==65).Count==2,"reject amplify with reinforce ticket");
 await Upgrade(0);
 await Upgrade(0);
 var saved=store.FindCharacter(sample.Id);
 Check(CharStore.GetInventory(saved).Single(i=>i.Slot==65).Count==1 && CharStore.GetCraftState(saved)[9].Upgrade==10,"fixed +10 once");
 session.Stream.Dispose();
 Console.WriteLine("PASS highest boxes, owned gift material handling and +10 ticket");
}

{
 var folder=Directory.CreateTempSubdirectory("avatar-kagon-").FullName;
 Directory.CreateDirectory(Path.Combine(folder,"state"));
 var cfg=new AppConfig();cfg.Database.Host="127.0.0.1";cfg.Database.Port=1;
 var sample=row with{Level=82,StateJson="""
 {"inventory":[[121,3150,50],[122,3020,30]],"accepted_quests":[3617,3680],"completed_quests":[3616],
 "avatar_inventory":[[8,412510228,3,333,1,7],[0,412510228,3,222,1,4],[3,412560214,2,111,1,2]],
 "skill_switch":{"skill":1,"slots":{"3":{"list":1,"slot":2,"item":412510228},"4":{"list":1,"slot":8,"item":412510228}}}}
 """};
 File.WriteAllText(Path.Combine(folder,"state/store.json"),JsonSerializer.Serialize(new{Characters=new[]{sample}}));
 var log=new FileLog(folder);var store=new CharStore(cfg,log,folder);
 var game=new GameServer(cfg,store,log);
 using var output=new MemoryStream();
 var session=new GameSession{Selected=store.FindCharacter(sample.Id),Account=sample.AccountId,Authed=true,Phase="Town",Stream=output};
 const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
 var online=(System.Collections.Concurrent.ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online",flags)!.GetValue(game)!;
 online[sample.Id]=session;
 async Task Dispatch(ushort op,byte[] body)=>await (Task)typeof(GameServer).GetMethod("DispatchAsync",flags)!.Invoke(game,[output,session,"local",op,body])!;
 await Dispatch(20,[6,0,0,0,16,1,24,0,32,0]);
 var sorted=store.FindCharacter(sample.Id);
 Check(CharStore.GetAvatarInventory(sorted).SequenceEqual(CharStore.GetAvatarInventory(sample).OrderBy(x=>x.Slot).Select((x,n)=>x with{Slot=n})),"avatar sort preserves instances");
 Check(CharStore.ProjectSkillSwitch(sorted).Rows.Single().Slot==2,"buff binding");
 Check(store.SortAvatarInventory(sorted,0)==sorted,"avatar repeated sort");
 await Dispatch(33,[33,0,96,14,32,0,0]);
 long first=output.Length;
 for(int i=0;i<4;i++)await Dispatch(33,[33,0,96,14,32,0,0]);
 Check(output.Length==first && AwakeningDialogue.Ready(session.Selected,3680),"one ready trigger");
 await Dispatch(34,[34,0,96,14,255,255,0,0,0,0]);
 var settled=session.Selected;
 Check(CharStore.GetCompletedQuests(settled).Contains(3680u)&&session.AcceptedQuests.Contains(3617u)&&!session.AcceptedQuests.Contains(3680u),"child only");
 Check(!CharStore.GetInventory(settled).Any(i=>i.ItemId is 3150 or 3020),"consume materials");
 await Dispatch(34,[34,0,96,14,255,255,0,0,0,0]);
 Check(session.Selected.StateJson==settled.StateJson,"no double reward");
 Console.WriteLine("PASS avatar pack, buff binding, Kagon burst, materials and replay");
}

{
 var steps=Enumerable.Range(1,30000).Select(i=>(uint)i).Where(i=>EpicQuests.ParentOf(i)!=0).ToArray();
 var groups=steps.GroupBy(EpicQuests.ParentOf).ToArray();
 Check(groups.Length==32 && groups.Single(g=>g.Key==8736u).Order().SequenceEqual(Enumerable.Range(8737,7).Select(i=>(uint)i)),"31 epic groups and seven linked objectives under 8736");
 CharRow StoryState(uint[] active,uint[] done)=>row with{Level=100,StateJson=JsonSerializer.Serialize(new{accepted_quests=active,completed_quests=done})};
 var idle=StoryState([],[]);
 Check(!QuestCatalog.Available(idle).Intersect(steps).Any(),"no standalone story steps");
 foreach(var group in groups){
  var open=StoryState([group.Key],[]);
  var closed=StoryState(group.ToArray(),[group.Key]);
  foreach(uint child in group){
   Check(QuestCatalog.CanRequestStory(open,child),"active parent unlocks "+child);
   Check(QuestCatalog.Available(open).Contains(child),"step visible "+child);
   Check(!QuestCatalog.Available(closed).Contains(child),"step retired "+child);
  }
  Check(!QuestCatalog.EffectiveAccepted(closed,group.ToArray()).Any(),"no stale steps "+group.Key);
 }
 foreach(uint id in new uint[]{3879,3880,5612,5613,5614,5615,5616,5617})
  Check(!QuestCatalog.CanRequestStory(idle,id),"no orphan or empty event "+id);
 Console.WriteLine($"PASS {groups.Length} story groups, {steps.Length} steps, orphan and empty event offers");
}

sealed class FixedStoryDraw(int value) : Random
{
    public override int Next(int maxValue) => value>=0 && value<maxValue ? value : throw new ArgumentOutOfRangeException(nameof(maxValue));
}
