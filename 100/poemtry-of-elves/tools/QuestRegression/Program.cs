using FreshRoot;
using System.Text.Json;

// Run with dotnet run -c Release --project tools/QuestRegression
static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}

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
Check(Read() == 412 && Read() == 1 && Read() == 426 && Read() == 1, "named actor markers");
for (int group = 0; group < 8; group++) pos += 1 + packet[pos] * 8;
Check(Read() == 4000 && BitConverter.ToUInt32(packet, packet.Length - 64) == 10080, "cards and kill total");
kills.Reset();
Check(kills.NamedActors.Count == 0 && kills.Total == 0, "next run");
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
    Check(Read() == actor && Read() == 1, "AM-9 actor marker");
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
    using var castStream=typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.story-cast.json")!;
    var catalog=JsonSerializer.Deserialize<Dictionary<uint,int[][]>>(castStream)!;
    Check(catalog.Count==270 && catalog.Values.Sum(r=>r.Length)==370,"PVF story cast coverage");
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
    Console.WriteLine("PASS 370 APCs, 270 maps, all story actor IDs, reentry and combat gates");
}
