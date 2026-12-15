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
