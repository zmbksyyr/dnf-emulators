using FreshRoot;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;

try
{
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
string channels = Path.GetFullPath("channel_info.etc");
bool postgres = args.Contains("--postgres");
using var fixture = new TestSupport.StorageFixture(postgres, "dungeon_port");
var table = ChannelTable.Load(channels, fixture.Log);
var now = DateTimeOffset.UtcNow;
const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
static object Invoke(object obj, string method, params object[] parameters) =>
    obj.GetType().GetMethod(method, Flags)!.Invoke(obj, parameters);
static T Field<T>(object obj, string name) => (T)obj.GetType().GetField(name, Flags)!.GetValue(obj);
static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

(byte Kind, long Id, bool Guide, bool Hard)[] tickets = [
    (8, OzmaRun.EntryCostItem, false, false), (8, OzmaRun.EntryCostItemGuide, true, false),
    (9, PreyRun.EntryCostItem, false, false), (9, PreyRun.EntryCostItemGuide, true, false),
    (10, SiroccoDungeons.EntryCostItem, false, false), (10, SiroccoDungeons.EntryCostItemGuide, true, false),
    (12, CosmoFiendWarRun.EntryCostItem, false, false), (12, CosmoFiendWarRun.EntryCostItemGuide, true, false)
];
CharRow Character(int id)
{
    long[][] inventory = id switch
    {
        1 or 2 => Enumerable.Range(9, 400).Select(i => new long[] { i, 10313058, 1 }).ToArray(),
        4 => [[65, 10313058, 75], [9, 100060745, 1]],
        >= 10 and < 18 => [[65, tickets[id - 10].Id, 2]],
        38 or 39 => [[65, SiroccoDungeons.EntryCostItem, 2]],
        >= 20 => [[65, PreyRun.EntryCostItem, 2]],
        _ => []
    };
    return new(id, "dptest" + id, 0, "角色" + id, 100, 0, JsonSerializer.Serialize(
        new { level = 100, job = 0, gold = 4000000, inventory }));
}

var db = fixture.Seed(Enumerable.Range(1, 43).Select(Character).ToArray());
var server = new GameServer(fixture.Cfg, db, fixture.Log, table: table);
var hub = Field<PartyHub>(server, "_parties");
var online = Field<ConcurrentDictionary<int, GameSession>>(server, "_online");
var channel = table.Endpoints.First(e => e.Def.Group == 109).Port;
GameSession Connect(int id)
{
    var row = db.FindCharacter(id);
    var player = new GameSession { Selected = row, Account = row.AccountId, Phase = "Town", GamePort = channel,
        Town = 1, Area = 1, Authed = true, Stream = new MemoryStream() };
    return online[id] = player;
}
Task Call(string name, params object[] p) => (Task)Invoke(server, name, p);
Task Op(GameSession s, ushort op, params byte[] body) => Call("DispatchAsync", s.Stream, s, "fixture", op, body);
static List<(ushort Op, byte[] Body)> Read(GameSession s)
{
    var data = ((MemoryStream)s.Stream).ToArray();
    s.Stream.SetLength(0);
    s.Stream.Position = 0;
    var result = new List<(ushort, byte[])>();
    for (int pos = 0; pos < data.Length;)
    {
        int count = ToInt32(data, pos + 3);
        if (count < 16 || pos + count > data.Length) throw new Exception("bad frame length");
        result.Add((ToUInt16(data, pos + 1), data[(pos + 16)..(pos + count)]));
        pos += count;
    }
    return result;
}
long Quantity(CharRow row, long item) => CharStore.GetInventory(row).Where(v => v.ItemId == item).Sum(v => v.Count);
JsonObject State(CharRow row) => JsonNode.Parse(row.StateJson)!.AsObject();
JsonArray Mailbox() => JsonNode.Parse(File.ReadAllText(Path.Combine(fixture.State, "mails.json")))!.AsArray();
CharRow Save(CharRow row, JsonObject state) =>
    (CharRow)Invoke(db, "CommitState", row, state.ToJsonString()) ?? throw new Exception("state race");
(CharRow Row, bool Granted) Settle(CharRow row, uint dungeon, List<(long Item, long Count)> items)
{
    object[] parameters = [row, dungeon, (ushort)0, now, now, items, false];
    var saved = (CharRow)Invoke(db, "SettleDungeonReward", parameters);
    return (saved, (bool)parameters[^1]);
}

foreach (var (id, dungeon) in new[] { (1, 100000007u), (2, 100000531u), (3, 100000007u) })
{
    var before = db.FindCharacter(id);
    List<(long, long)> roll = [(10313058, 46), (10313061, 97)];
    var (row, granted) = Settle(before, dungeon, roll);
    bool full = id != 3;
    Check(granted && (State(row)["dungeon_pending_mail"] != null) == full &&
        Quantity(row, 10313058) == Quantity(before, 10313058) + (full ? 0 : 46) &&
        Quantity(row, 10313061) == (full ? 0 : 97), $"whole roll is atomic {id}");
    var reloaded = fixture.Open().FindCharacter(id);
    Check((id == 2 ? CharStore.GetSiroccoChallengeState(reloaded, now).Cleared.Contains(dungeon)
        : CharStore.GetDungeonCounts(reloaded, now).OculusRewardWeekly == 1) &&
        !Settle(reloaded, dungeon, roll).Granted && !Settle(before, dungeon, roll).Granted,
        $"durable quota and stale snapshot replay {id}");
    if (!full) continue;
    var session = Connect(id);
    await Call("RestoreDungeonDeliveriesAsync", session);
    var delivery = Mailbox().Single(m => m!["ToCharId"]!.GetValue<int>() == id);
    Check(delivery["Items"]!.AsArray().Count == 2 && delivery["Items"]![1]!["Count"]!.GetValue<long>() == 97 &&
        State(db.FindCharacter(id))["dungeon_pending_mail"] == null, $"mail contains original roll {id}");
    // Simulate a stop after persisting mail, before the character outbox was removed.
    var current = db.FindCharacter(id);
    session.Selected = Save(current, State(row));
    await Call("RestoreDungeonDeliveriesAsync", session);
    Check(Mailbox().Count(m => m!["ToCharId"]!.GetValue<int>() == id) == 1 &&
        State(db.FindCharacter(id))["dungeon_pending_mail"] == null, $"mail replay {id}");
}

var oculus = Connect(1);
oculus.DungeonEnteredAt = now.AddSeconds(1);
oculus.SpecialRunKind = 6;
oculus.DungeonId = 100000007;
await Call("GrantOculusLootAsync", oculus.Stream, oculus);
await Call("GrantOculusLootAsync", oculus.Stream, oculus);
Check(Mailbox().Count(m => m!["ToCharId"]!.GetValue<int>() == 1) == 2 &&
    CharStore.GetDungeonCounts(oculus.Selected, now).OculusRewardWeekly == 2,
    "Oculus handler mails a full bag without double-counting");
var challenge = Connect(2);
challenge.DungeonEnteredAt = now.AddSeconds(2);
challenge.DungeonId = 100000539;
challenge.SiroccoChallenge = new SiroccoChallengeRun(2);
challenge.SiroccoChallenge.EnterDungeon(challenge.DungeonId, now);
await Call("GrantSiroccoChallengeLootAsync", challenge.Stream, challenge);
await Call("GrantSiroccoChallengeLootAsync", challenge.Stream, challenge);
Check(challenge.SiroccoChallenge == null && Mailbox().Count(m => m!["ToCharId"]!.GetValue<int>() == 2) == 2 &&
    CharStore.GetSiroccoChallengeState(challenge.Selected, now).Cleared.Length == 0,
    "Sirocco challenge final full bag ends the run exactly once");

var reset = new DateTimeOffset(2026, 12, 26, 6, 0, 0, TimeSpan.FromHours(8));
var yesterday = db.TryStartSiroccoChallengeRun(db.FindCharacter(9), reset.AddMinutes(-1), out var started);
object[] across = [yesterday, 100000531u, (ushort)0, reset.AddMinutes(-1), reset.AddMinutes(1),
    new List<(long, long)> { (10312874, 10) }, false];
var today = (CharRow)Invoke(db, "SettleDungeonReward", across);
Check(started && (bool)across[^1] && Quantity(today, 10312874) == 10 &&
    CharStore.GetSiroccoChallengeState(today, reset).Cleared.Length == 0 &&
    CharStore.GetSiroccoChallengeState(today, reset).Daily == 0,
    "06:00 conquest reset delivers prior clear but does not carry over free progress");
var mixed = Connect(9);
mixed.DungeonId = 100000532;
mixed.SiroccoChallenge = new SiroccoChallengeRun(9);
mixed.SiroccoChallenge.EnterDungeon(100000531, now);
await Call("GrantSiroccoChallengeLootAsync", mixed.Stream, mixed);
Check(Quantity(mixed.Selected, 10312874) == 10, "challenge rejects a different map in the saved run");

CharRow Debit(int id, DateTimeOffset when)
{
    var ticket = tickets[id < 19 ? id - 10 : 2];
    return ((CharRow[])Invoke(db, "StartRaidParty", new[] { db.FindCharacter(id) },
        ticket.Kind, when, new long[]{ticket.Id})).Single();
}
CharRow Restart(CharRow row, DateTimeOffset recovered, long start)
{
    var state = State(row);
    if (state["raid_entry_debit"] is JsonObject debit)
    {
        debit["Process"] = Guid.NewGuid();
        row = Save(row, state);
    }
    return (CharRow)Invoke(db, "RecoverRaidAtStart", row, recovered, start);
}
long time = now.ToUnixTimeSeconds();
for (int i = 0; i < tickets.Length; i++)
{
    var ticket = tickets[i];
    var paid = Debit(i + 10, now);
    if (Quantity(paid, ticket.Id) != 1) throw new Exception("debit amount");
    var current = (CharRow)Invoke(db, "RecoverInterruptedRaid", paid, now);
    if (current.StateJson != paid.StateJson) throw new Exception("live process refund");
    var recovered = Restart(current, now.AddMinutes(1), time + 1);
    var receipt = State(recovered)["dungeon_pending_mail"]!.AsObject().Single().Value!["items"]![0]!;
    var counts = CharStore.GetDungeonCounts(recovered, now);
    Check(receipt[0]!.GetValue<long>() == ticket.Id && receipt[1]!.GetValue<long>() == 1 &&
        counts.OzmaDaily + counts.SiroccoRaidDaily + counts.PreyDaily + counts.PreyWeekly + counts.CosmoFiendDaily == 0 &&
        Restart(recovered, now, time + 2).StateJson == recovered.StateJson,
        $"restore exact ticket once kind={ticket.Kind} item={ticket.Id}");
}
bool NoRefund(CharRow row) => State(row)["dungeon_pending_mail"] == null;
Check(NoRefund(Restart(db.FindCharacter(19), now, time)), "legacy row without debit cannot refund");
var abandoned = ((CharRow[])Invoke(db, "CloseRaidDebits", new[] { Debit(20, now) }, (byte)9)).Single();
Check(NoRefund(Restart(abandoned, now, time + 1)), "abandon cannot refund");
var final = (CharRow)Invoke(db, "ReserveRaidCard", Debit(22, now), (byte)9, "raid-final:abc",
    new (uint, uint)[] { (10313058, 1) }, 5, now, false);
Check(State(final)["raid_pending"] != null && NoRefund(Restart(final, now, time + 1)), "pending final excludes refund");
object[] reroll = [final, (byte)9, "raid-final:abc", new (uint, uint)[] { (10313058, 9) }, 15, now, false];
var refused = (CharRow)Invoke(db, "ReserveRaidCard", reroll);
Check(!(bool)reroll[^1] && refused.StateJson == final.StateJson, "reserved final cannot be rerolled");
var oldPending = State(final);
oldPending["raid_pending"] = new JsonObject
{
    ["raid-final:corrupt"] = new JsonObject { ["gold"] = 1, ["items"] = new JsonArray((JsonNode)null) },
    ["raid-final:invalid"] = "old",
    ["raid-final:abc"] = oldPending["raid_pending"]!["raid-final:abc"]!.DeepClone()
};
var recoveredFinal = (CharRow)Invoke(db, "RecoverRaidCards", Save(final, oldPending), null);
reroll[0] = recoveredFinal;
refused = (CharRow)Invoke(db, "ReserveRaidCard", reroll);
Check(!(bool)reroll[^1] && Quantity(refused, 10313058) == 1 && CharStore.GetGold(refused) == 4000005 &&
    State(refused)["raid_pending"]!["raid-final:abc"] == null,
    "bad legacy record does not block a later final or allow a claimed final to be reserved again");
var disconnected = Debit(23, now);
Guid token = State(disconnected)["raid_entry_debit"]!["Run"]!.GetValue<Guid>();
var held = (CharRow)Invoke(db, "SetRaidSeatWindow", disconnected, token, time + 300);
var rejoined = (CharRow)Invoke(db, "SetRaidSeatWindow", held, token, 0L);
Check(rejoined.StateJson == disconnected.StateJson && NoRefund(rejoined), "rejoin restores original debit");
held = (CharRow)Invoke(db, "SetRaidSeatWindow", rejoined, token, time + 300);
Check(NoRefund(Restart(held, now.AddMinutes(6), time + 301)), "expired seat cannot refund");
Check(NoRefund(Restart(Debit(24, now), now.AddHours(3), time + 10800)), "expired run cannot refund");
var invalidState = Debit(25, now);
var bad = State(invalidState);
bad["raid_entry_debit"]!["Count"] = 100;
Check(NoRefund(Restart(Save(invalidState, bad), now, time + 1)), "invalid ticket quantity rejected");

using (var process = System.Diagnostics.Process.GetCurrentProcess())
{
    var entry = Debit(26, new DateTimeOffset(process.StartTime).AddSeconds(-10));
    var previous = State(entry);
    previous["raid_entry_debit"]!["Process"] = Guid.NewGuid();
    Save(entry, previous);
    await Call("RestoreDungeonDeliveriesAsync", Connect(26));
    await Call("RestoreDungeonDeliveriesAsync", Connect(26));
    var ticketMail = Mailbox().Single(m => m!["ToCharId"]!.GetValue<int>() == 26)!;
    Check(ticketMail["Items"]![0]!["ItemId"]!.GetValue<long>() == PreyRun.EntryCostItem &&
        ticketMail["Items"]![0]!["Count"]!.GetValue<long>() == 1, "login restores earlier process ticket exactly once");
}
var stale = Debit(28, now);
var concurrent = State(stale);
concurrent["raid_entry_debit"]!["Process"] = Guid.NewGuid();
stale = Save(stale, concurrent);
concurrent["audit_keep"] = true;
Save(stale, concurrent);
var retried = (CharRow)Invoke(db, "RecoverRaidAtStart", stale, now.AddHours(3), time + 2);
var staleRetry = (CharRow)Invoke(db, "RecoverRaidAtStart", stale, now.AddHours(3), time + 2);
Check(retried != null && staleRetry.StateJson == retried.StateJson && State(retried)["audit_keep"]!.GetValue<bool>() &&
    State(retried)["dungeon_pending_mail"]!.AsObject().Count == 1,
    "startup within deadline and delayed login retries stale snapshot once and preserves concurrent writes");
var newer = Restart(Debit(29, now), now.AddMinutes(2), time - 2);
Check(NoRefund(newer) && State(newer)["raid_entry_debit"] != null, "older process cannot consume a newer entry");
var badTime = Debit(30, now);
var corruptTime = State(badTime);
corruptTime["raid_entry_debit"]!["ExpiresAt"] = time + 1000000;
Check(NoRefund(Restart(Save(badTime, corruptTime), now, time + 1)), "invalid raid duration cannot produce a refund");

var group = ((CharRow[])Invoke(db, "StartRaidParty", new[] { db.FindCharacter(31), db.FindCharacter(32) },
    (byte)9, now, new long[]{PreyRun.EntryCostItem,PreyRun.EntryCostItem}));
var changed = State(group[1]);
changed["new_progress"] = 7;
Save(group[1], changed);
var closed = (CharRow[])Invoke(db, "CloseRaidDebits", group, (byte)9);
Check(closed.All(r => State(r)["raid_entry_debit"] == null) &&
    State(closed[1])["new_progress"]!.GetValue<int>() == 7, "abandon retries the entire squad without losing concurrent progress");
typeof(CharStore).GetProperty("UnlimitedEntries")!.SetValue(db,true);
var free=Debit(33,now);
Check(!State(free)["raid_entry_debit"]!["CounterCharged"]!.GetValue<bool>(),"unlimited mode does not mark a debit of attempts");
var freeState=State(free);
freeState["prey_daily"]=1; freeState["prey_weekly"]=1;
var restoredFree=Restart(Save(free,freeState),now,time+2);
Check(State(restoredFree)["prey_daily"]!.GetValue<int>()==1 && State(restoredFree)["prey_weekly"]!.GetValue<int>()==1,
    "unlimited ticket recovery leaves unrelated attempts intact");
typeof(CharStore).GetProperty("UnlimitedEntries")!.SetValue(db,false);
var brokenMail = db.FindCharacter(42);
var oldOutbox = State(brokenMail);
oldOutbox["dungeon_pending_mail"] = new JsonObject
{
    ["bad-entry"] = "old",
    ["bad-items"] = new JsonObject { ["title"] = "旧邮件", ["items"] = "unknown" }
};
Save(brokenMail, oldOutbox);
Restart(Debit(42, now), now.AddSeconds(2), time + 1);
var mails = Connect(42);
await Call("RestoreDungeonDeliveriesAsync", mails);
await Call("RestoreDungeonDeliveriesAsync", mails);
Check(Mailbox().Count(m => m!["ToCharId"]!.GetValue<int>() == 42) == 1 &&
    State(mails.Selected)["dungeon_pending_mail"]!.AsObject().Count == 2,
    "unreadable legacy mail is retained but no longer blocks a later valid interruption refund");

var guild = new Guild();
for (int i = 0; i < 55; i++) guild.RecordCargo(1, "仓库管理员", 10313058, (uint)i);
var log = GuildClientPackets.CargoHistory(JsonSerializer.Deserialize<Guild>(JsonSerializer.Serialize(guild)));
Check(log.Length == 5 + 50 * 57 && ToUInt32(log, 1) == 50 && log[9] == 1 &&
    ToUInt32(log, 40) == 10313058 && ToUInt32(log, 44) == 54 && ToUInt32(log, 44 + 49 * 57) == 5,
    "C262 newest first, fixed record size and 50-entry limit");
var seal = new Guild.CargoSeal([1, 2, 3], [11, 12, 13], [21, 22, 23]);
guild.RecordCargo(1, "装备", 100060745, 1, seal);
var options = new byte[] { 1, 11, 21, 2, 12, 22, 3, 13, 23, 0, 0, 0, 0, 0 };
Check(GuildClientPackets.CargoHistory(guild).AsSpan(48, 14).SequenceEqual(options), "C262 option column order");
guild.CargoHistory.Insert(0, null!);
Check(GuildClientPackets.CargoHistory(guild).AsSpan(48, 14).SequenceEqual(options) &&
    GuildClientPackets.CargoHistory(JsonSerializer.Deserialize<Guild>("{}")).Length == 5, "C262 ignores missing old history rows");
if (postgres)
{
    var master = Connect(4);
    var created = db.CreateGuildClient(master.Selected, "仓库测试", "");
    var deposit = db.GuildCargoDeposit(created.Row, 0, 65, 10313058, 5, 0);
    try { db.GuildCargoSwap(deposit.Row, 0, 10313058, ushort.MaxValue, 0); throw new Exception("bad cargo destination accepted"); }
    catch (GuildOpException) { }
    Check(db.ReadGuildCargo(deposit.Row).Guild.CargoItems.ContainsKey(0), "cargo swap outside the unlocked storage area is rejected");
    var withdrawal = db.GuildCargoWithdraw(deposit.Row, 0, 10313058, 3, 0);
    master.Selected = withdrawal.Row;
    try { db.GuildCargoWithdraw(master.Selected, 0, 10313058, 9, 0); throw new Exception("bad withdrawal accepted"); }
    catch (GuildOpException) { }
    var saved = fixture.Open().ReadGuildCargo(master.Selected).Guild;
    Check(saved.CargoHistory.Count == 2 && saved.CargoHistory[0].Kind == 2 && saved.CargoHistory[1].Count == 5,
        "guild transaction persists successful transfers only");
    await Op(master, 262);
    Check(Read(master).Single(f => f.Op == 262).Body.SequenceEqual(GuildClientPackets.CargoHistory(saved)), "C262 dispatch");
    var stranger = Connect(5);
    await Op(stranger, 262);
    Check(Read(stranger).Single(f => f.Op == 262).Body[0] == 0, "C262 non-member denied");
    var gear = db.SetUnsealed(master.Account, 4, 9, 3, seal.Ids, seal.W1, seal.W2);
    var stored = db.GuildCargoDeposit(gear, 0, 9, 100060745, 1, 1);
    var taken = db.GuildCargoWithdraw(stored.Row, 1, 100060745, 1, 0);
    Check(!CharStore.GetUnsealed(stored.Row).ContainsKey(9) &&
        CharStore.GetUnsealed(taken.Row)[taken.DestinationSlot].W2.SequenceEqual(seal.W2) &&
        taken.Guild.CargoHistory.Take(2).All(h => h.Options.SequenceEqual(options)),
        "guild gear deposit, withdrawal and both history rows preserve seals");
}

var a = Connect(6);
var b = Connect(7);
var other = Connect(8);
var raid = new OzmaRun(1, now);
GameSession[] players = [a, b, other];
foreach (var s in players)
{
    s.PartyId = hub.Join(s == b ? a.PartyId : 0, s.Account, (uint)s.Selected.Id).PartyId;
    s.Ozma = raid;
    s.SpecialRunKind = 8;
    s.SpecialRunPartyId = s.PartyId;
    s.SpecialRunMembers = (byte)(s == other ? 1 : 2);
    s.Phase = "Dungeon";
    s.DungeonId = 100000593;
    s.MapId = s.SpecialPeerReadyMap = s.SpecialPeerPublishedMap = 100002217;
    s.DungeonEnteredAt = now;
}
Invoke(Field<object>(raid, "Link"), "Start", players, hub);
foreach (var s in players) await Call("SyncOzmaMeterAsync", s, "enter", 0);
int Sanity(GameSession s)
{
    byte[] data = (byte[])Invoke(raid, "MeterSnapshot");
    for (int i = 4; i < data.Length; i += 13)
        if (ToInt32(data, i) == s.Selected.Id) return ToInt32(data, i + 4);
    return -1;
}
byte[] Move(GameSession target, byte x, byte y, bool back = false) =>
    [..GetBytes((ushort)target.Selected.Id), x, y, 1, ..GetBytes(back ? 0u : 401u), ..GetBytes(back ? 0u : 250u)];
foreach (var s in players) Read(s);
await Op(a, 1900, Move(b, 0, 1));
Check(Read(a).Single(f => f.Op == 1900).Body[0] == 0, "ordinary ego requires zero sanity");
await Op(b, 1898, 0);
await Op(other, 1900, Move(b, 0, 1));
Check(Read(other).Single(f => f.Op == 1900).Body[0] == 0, "other squad isolated");
await Op(a, 1900, Move(b, 1, 0));
Check(Read(a).Single(f => f.Op == 1900).Body[0] == 0, "ordinary room cannot be used as ego");
Read(b);
await Op(a, 1900, Move(b, 0, 1));
var enter = Read(b).Single(f => f.Op == 29).Body;
var peer = Read(a).Where(f => f.Op is 29 or 30).ToArray();
Check(ToUInt32(enter, 14) == 100002200 && enter[18] == 0 && enter[^1] == 255 &&
    peer.Length == 2 && peer[0].Body[^1] == 1 && peer[1].Op == 30 && peer[1].Body.Length == 5 &&
    a.MapId == b.MapId && b.MapId == 100002217, "target-only ego and ready peer N29/N30");
await Op(a, 1900, Move(b, 0, 1));
Check(Read(b).Count == 0 && Read(a).Single().Op == 1900, "duplicate entry ACK only");
await Op(b, 1900, Move(b, 0, 0, true));
Check(Read(b).Single(f => f.Op == 1900).Body[0] == 0 && Read(a).Count == 0 && Sanity(b) == 0,
    "late return from a previous scene cannot close a loading ego room");
await Op(b, 37);
Read(b);
await Op(b, 39, GetBytes(999u));
await Op(a, 45, 1, 0);
Check(Read(a).Single(f => f.Op == 45).Body[0] == 0 && b.KilledByMap.Count == 0 &&
    Sanity(b) == 0, "personal deaths and party room movement isolated");
await Op(b, 1900, Move(b, 1, 0, true));
Check(Read(b).Single(f => f.Op == 1900).Body[0] == 0, "wrong saved parent rejected");
await Op(b, 1900, Move(b, 0, 0, true));
Check(Sanity(b) == 50 && Read(b).Single(f => f.Op == 29).Body.Length == 16 &&
    Read(a).Count(f => f.Op == 29) == 1, "parent resumed without spawning monsters");
await Op(b, 1900, Move(b, 0, 0, true));
await Op(b, 37);
var returned = Read(b).Where(f => f.Op is 29 or 30).ToArray();
Check(Sanity(b) == 50 && returned.Length == 3 && returned[1].Body[^1] == 0 && returned[2].Op == 30 &&
    Read(a).All(f => f.Op != 29), "return replay grants once and restores peers before N30");
await Op(b, 1898, 0);
Check(Sanity(b) == 50, "return mercy blocks stale sanity reports");
await Op(a, 1898, 0);
await Op(a, 1900, Move(a, 1, 1));
await Op(a, 37);
Read(a);
await Call("TickOzmaPersonalAsync", a, DateTimeOffset.UtcNow.AddMinutes(1));
await Op(a, 1900, Move(a, 0, 0, true));
Check(Sanity(a) == 0 && Read(a).Count(f => f.Op == 29) == 2, "timeout and delayed return never grant sanity");
await Op(a, 37);
Read(a);
Read(b);
await Op(a, 45, 0, 1);
Check(Read(a).Single(f => f.Op == 45).Body[0] == 0 && a.MapId == 100002217, "C45 cannot bypass ego entry");
foreach (var s in new[] { a, b })
{
    s.DungeonEnteredAt = now.AddSeconds(1);
    await Call("SyncOzmaMeterAsync", s, "enter", 0);
    await Op(s, 1898, 0);
    await Op(s, 1900, Move(s, (byte)(s == a ? 0 : 1), 2));
    await Op(s, 37);
}
Read(a);
Read(b);
var actor = Field<object>(a, "OzmaPersonal").GetType().GetProperty("Victim")!;
var victim = (ushort)actor.GetValue(Field<object>(a, "OzmaPersonal"))!;
await Op(a, 39, GetBytes((uint)victim));
await Op(b, 1900, Move(b, 0, 0, true));
Check(Read(a).Count(f => f.Op == 29) == 1 && Read(b).Count(f => f.Op == 29) == 1 &&
    a.KilledByMap.Count == 0 && Sanity(a) == 50 && Sanity(b) == 50, "isolated C39 fallback and simultaneous return");
await Op(a, 37);
Check(Read(a).All(f => f.Op != 29), "first returning member waits for peer");
await Op(b, 37);
var late = Read(a).Where(f => f.Op is 29 or 30).ToArray();
var restored = Read(b).Where(f => f.Op is 29 or 30).ToArray();
Check(late.Length == 2 && late[0].Body[^1] == 1 && late[1].Op == 30 &&
    restored.Length == 2 && restored[0].Body[^1] == 0 && restored[1].Op == 30, "late return synchronizes both slots once");
Console.WriteLine(postgres ? "PASS DungeonPortChecks postgres" : "PASS DungeonPortChecks files");
}
catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}
