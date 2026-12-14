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
    Check(inventory.Count(it => it.ItemId == ticket && it.Count == 1) == 1, $"starter ticket {ticket}");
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
Console.WriteLine("PASS starter tickets, equipment, story, hunts, settlement and cards");
