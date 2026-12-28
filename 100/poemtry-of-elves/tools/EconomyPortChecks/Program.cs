using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FreshRoot;
using TestSupport;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var storage = new StorageFixture(args.Contains("--postgres"), "economy_port");
const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
}
long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
long expires = now + 3600;
string path = storage.State;
string auction = Path.Combine(path, "auction.json"), inbox = Path.Combine(path, "mails.json");
string pending = Path.Combine(path, "economy.pending.json");
CharRow Hero(int id) => new(id, $"buyer{id}", 0, $"hero{id}", 50, 0,
    JsonSerializer.Serialize(new { job = 0, level = 50, gold = 2000000, inventory = id == 2 ?
        Enumerable.Range(121, 24).Select(slot => new[] { slot, 490023247, 1 }).ToArray() : Array.Empty<int[]>() }));
var veteran = new CharRow(4, "buyer4", 0, "hero4", 100, 0, CharStore.NewState(0, 100, 49));
var store = storage.Seed([Hero(1), Hero(2), Hero(3), veteran]);
var goods = new { Id = 1UL, SellerCharId = 2, SellerAccount = "buyer2", ItemId = 3037,
    Count = 8, UnitPrice = 100, TotalPrice = 800, ListedAt = now, ExpiresAt = expires };
var listings = Enumerable.Range(1, 66).Select(n => (object)(goods with { Id = (ulong)n })).ToList();
const ulong high = (1ul << 32) + 1;
listings.Add(goods with { Id = high });
listings.Add(new { Id = 70, SellerCharId = 2, SellerAccount = "buyer2", Count = 1, ExpiresAt = expires,
    IsConsignment = true, ConsignDir = 0, GoldAmount = 500000, CeraAmount = 100 });
listings.Add(new { Id = 71, SellerCharId = 2, SellerAccount = "buyer2", Count = 1, ExpiresAt = expires,
    IsConsignment = true, ConsignDir = 1, GoldAmount = 500000, CeraAmount = 100 });
// Two real jade rows with the same template, one with a repeated option.
for (int n = 1; n <= 2; n++)
{
    var raw = JadeInventory.Create(400410174, 15);
    raw[13] = 1;
    Array.Clear(raw, 128, 8);
    raw[128] = 6;
    raw[132] = 3;
    if (n == 2) { raw[129] = 6; raw[133] = 4; }
    listings.Add(new { Id = 80 + n, SellerCharId = 2, SellerAccount = "buyer2", ItemId = 400410174,
        Count = 1, UnitPrice = 400, TotalPrice = 400, ExpiresAt = expires, RawItem = raw });
}
var virtualJade = JadeInventory.Create(400410000, 15);
virtualJade[13] = 1;
Array.Clear(virtualJade, 128, 8);
virtualJade[128] = 19; // dark element is code 35 on the wire
virtualJade[132] = 5;
listings.Add(new { Id = 83, SellerCharId = 2, SellerAccount = "buyer2", ItemId = 400410000, Count = 1,
    UnitPrice = 400, TotalPrice = 400, ExpiresAt = expires, RawItem = virtualJade });
File.WriteAllText(auction, JsonSerializer.Serialize(new { NextId = 9000, Listings = listings }));
var mail = Enumerable.Range(100, 255).Select(id => (object)new { Id = id, ToCharId = 1, ToAccount = "buyer1",
    CreatedAt = now, ExpiresAt = expires, Gold = 1 }).ToList();
mail.Add(new { Id = 400, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires,
    Gold = 17, Cera = 5, Items = new[] { new { ItemId = 3033L, Count = 2 },
        new { ItemId = MiangCatalog.Current.Data.OddDefinitions.Keys.First(), Count = 2 } } });
mail.Add(new { Id = 401, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires,
    Gold = 45, Cera = 10, Items = new[] { new { ItemId = 3034L, Count = 1 } } });
mail.Add(new { Id = 402, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires,
    Gold = 73, Cera = 50, Items = new[] { new { ItemId = 3035L, Count = 3 } } });
mail.Add(new { Id = 403, ToCharId = 3, ToAccount = "buyer3", CreatedAt = now, ExpiresAt = expires,
    GmDelivery = new { RequestId = "keep-promotion", Name = "hero3", Content = new { ItemId = 3035, Count = 3 } } });
mail.Add(new { Id = 404, ToCharId = 2, ToAccount = "buyer2", CreatedAt = now, ExpiresAt = expires,
    Items = new[] { new { ItemId = 3166, Count = 1 } } });
File.WriteAllText(inbox, JsonSerializer.Serialize(mail));
GameServer game = null!;
ConcurrentDictionary<int,GameSession> sessions = null!;
void Start()
{
    game = new GameServer(storage.Cfg, store, storage.Log);
    sessions = (ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online", Hidden)!.GetValue(game)!;
    for (int i = 1; i <= 4; i++) sessions[i] = new GameSession { Authed = true, Phase = "Town", GamePort = 20000,
        Account = $"buyer{i}", Selected = store.FindCharacter(i), Stream = new MemoryStream() };
}
Start();
int Gold(int id = 1) => CharStore.GetGold(store.FindCharacter(id)!);
long Held(long id) => CharStore.GetInventory(store.FindCharacter(1)!).Where(i => i.ItemId == id).Sum(i => i.Count);
JsonElement[] Letters() => JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(inbox))!;
int Stock(ulong id) => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(auction)).GetProperty("Listings")
    .EnumerateArray().Single(i => i.GetProperty("Id").GetUInt64() == id).GetProperty("Count").GetInt32();
async Task<byte[]> Call(int id, string method, byte[] body, ushort? seq = null)
{
    var s = sessions[id];
    typeof(GameSession).GetField("EconomySequence", Hidden)!.SetValue(s, seq);
    using var output = new MemoryStream();
    await (Task)typeof(GameServer).GetMethod(method, Hidden)!.Invoke(game, [output, s, body])!;
    var bytes = output.ToArray();
    return bytes[16..ToInt32(bytes, 3)];
}
Task<byte[]> Page(int id, int offset = 0, ushort? seq = null)
{
    byte[] q = new byte[195];
    q[7] = 1;
    GetBytes(offset).CopyTo(q, 1);
    GetBytes(3037).CopyTo(q, 10);
    return Call(id, "HandleAuctionSearchByItemAsync", q, seq);
}
Task<byte[]> Buy(int id, ushort seq, ulong key, int count = 1, int price = 100, int item = 3037) =>
    Call(id, "HandleAuctionBuyAsync", [..GetBytes(price), ..GetBytes(count), ..GetBytes(key), ..GetBytes(item)], seq);
Task<byte[]> Bid(int id, ushort seq, ulong key, int price, int item = 3037) => Call(id, "HandleAuctionBidAsync",
    [0, ..GetBytes(price), ..GetBytes(key), ..GetBytes(item)], seq);
Task<byte[]> Claim(params ulong[] ids) => Call(1, "HandleMailboxExtractAsync",
    [..GetBytes(ids.Length), ..ids.SelectMany(GetBytes)]);
await LegacyStartup();
if (args.Contains("--audit")) { await Audit(); return; }
var virtualFilter = new byte[195];
virtualFilter[7] = 1;
GetBytes(400410000).CopyTo(virtualFilter, 10);
virtualFilter[31] = 1;
virtualFilter[35] = JadeWire.ForClient(virtualJade)[128];
virtualFilter[39] = 5;
Check(virtualFilter[35] != virtualJade[128] &&
    ToUInt32(await Call(1, "HandleAuctionSearchByItemAsync", virtualFilter), 2) == 1,
    "C186 virtual jade client option differs from storage index");
Check((await Buy(1, 65532, 1))[0] == 0, "wire C334 without search");
foreach (int length in new[] { 191, 195 })
{
    var options = new byte[length];
    options[7] = 1;
    GetBytes(400410174).CopyTo(options, 10);
    int start = 27;
    options[start + 4] = 2;
    options[start + 8] = options[start + 9] = 6;
    options[start + 12] = 3;
    options[start + 13] = 4;
    var match = await Call(1, "HandleAuctionSearchByItemAsync", options);
    Check(ToUInt32(match, 2) == 1 && ToUInt64(match, 8) == 82, "distinct jade option matching");
    options[start + 13] = 5;
    Check(ToUInt32(await Call(1, "HandleAuctionSearchByItemAsync", options), 2) == 0, "jade minimum");
}
Check(ToUInt16(await Page(1, 0, 65531), 6) == 60 && ToUInt16(await Page(1, 60, 65532), 6) == 7, "page sizes");
Check((await Buy(1, 65530, 1))[0] == 0 && (await Buy(1, 65532, 1))[0] == 0, "order not newer than search");
int gold = Gold(), letters = Letters().Length;
Check((await Buy(1, 65533, 1))[0] == 1 && (await Buy(1, 65533, 1))[0] == 1, "replayed success");
Check((await Buy(1, 65533, 2))[0] == 0 && (await Bid(1, 65533, 2, 300))[0] == 0, "sequence conflicts");
Check(Gold() == gold - 100 && Stock(1) == 7 && Letters().Length == letters + 2, "one debit and one delivery");
Check((await Buy(1, 65534, 1))[0] == 1 && (await Buy(1, 65535, 61))[0] == 1 &&
    (await Buy(1, 0, 1))[0] == 1 && Stock(1) == 5, "split continuation, other page and sequence wrap");
await Page(3);
Check((await Buy(3, 1, 1))[0] == 1 && (await Buy(1, 1, 1))[0] == 0, "stale quantity rejected");
await Page(1);
Check((await Buy(1, 2, 61))[0] == 0 && (await Buy(1, 2, 1, 2, 199))[0] == 0, "reset and wrong total");
Check((await Bid(1, 3, high, 200))[0] == 1 && (await Bid(1, 3, high, 200))[0] == 1, "bid replay");
var bids = await Call(1, "HandleAuctionMyBidsAsync", []);
Check(ToUInt16(bids, 2) == 1 && ToUInt64(bids, 4) == high && ToUInt32(bids, 12) == 200, "real C189 high ID");
Check((await Bid(3, 2, high, 300))[0] == 1 && (await Bid(3, 3, high, 800))[0] == 1 &&
    ToUInt16(await Call(1, "HandleAuctionMyBidsAsync", []), 2) == 0, "outbid, escrow then buyout");
Check(Letters().Count(m => m.GetProperty("ToCharId").GetInt32() == 1 && m.GetProperty("Gold").GetInt32() == 200) == 1,
    "escrow refund exactly once");
Console.WriteLine("PASS cross-page quotes, split buys, replay, stale purchase, bid ownership, 64-bit C189");
store.SetCera("buyer1", 1, 400);
store.SetCera("buyer2", 2, int.MaxValue - 50);
gold = Gold();
Check((await Buy(1, 4, 70, item:0))[0] == 0 && Gold() == gold && store.GetAccountCera("buyer1") == 400,
    "seller credit overflow rolls back both accounts");
store.SetCera("buyer2", 2, 0);
Check((await Buy(1, 4, 70, item:0))[0] == 1 && (await Buy(1, 4, 70, item:0))[0] == 1 &&
    Gold() == gold + 500000 && store.GetAccountCera("buyer1") == 300 && store.GetAccountCera("buyer2") == 100,
    "consignment settled once");
Check((await Buy(1, 5, 71, item:0))[0] == 1 && Gold() == gold && store.GetAccountCera("buyer1") == 400 &&
    Gold(2) == 2500000 && CharStore.GetGold(sessions[2].Selected!) == Gold(2), "seller wallet and online snapshot");
Console.WriteLine("PASS atomic consignment in both directions and seller overflow rollback");
var all = Enumerable.Range(100, 255).Select(i => (ulong)i).ToArray();
Check((await Claim(100, 100))[0] == 0 && (await Claim([..all, 400]))[0] == 0 &&
    (await Call(1, "HandleMailboxExtractAsync", [..GetBytes(1), ..GetBytes(100UL), 0]))[0] == 0 &&
    Gold() == gold, "invalid C95 rejected before delivery");
Check(ToInt32(await Claim(all), 1) == 255 && Gold() == gold + 255 && ToInt32(await Claim(all), 1) == 0,
    "all 255 summary rows, replay");
var mixed = await Claim(400, 401001);
Check(ToInt32(mixed, 1) == 2 && ToUInt32(mixed, 21) == 4 && ToUInt32(mixed, 41) == 0 &&
    Held(3033) == 2 && Held(3034) == 1 && Gold() == gold + 300 && store.GetAccountCera("buyer1") == 410,
    "partially delivered letter, mixed statuses and currencies");
Check((await Claim(400))[0] == 0 && Held(3033) == 2, "partial retry does not grant again");
Check(Letters().Single(m => m.GetProperty("Id").GetInt32() == 403).GetProperty("GmDelivery")
    .GetProperty("RequestId").GetString() == "keep-promotion", "GM delivery retained");
Check(await Call(2, "HandleMailboxExtractAsync", [..GetBytes(1), ..GetBytes(404001UL)]) is [0,4,0] &&
    CharStore.GetInventory(store.FindCharacter(2)!).All(x => x.ItemId != 3166), "locked expansion capacity");
Console.WriteLine("PASS C95 255-row limit, malformed bodies, mixed delivery, GM envelope preservation");

// Fail after the character commit but before one of the staged files is installed.
// Only the disposable fixture is used. The replacement cannot overwrite a directory.
async Task FailRename(string file, Func<Task<byte[]>> work)
{
    string prior = file + ".before";
    bool lockFile = file == inbox && OperatingSystem.IsWindows();
    if (file == inbox && !lockFile)
    {
        // Unix rename ignores FileShare.Delete. Restore the pre-crash layout
        // after an ordinary successful character commit instead.
        File.Copy(file, prior);
        await work();
        File.Move(file, file + ".next");
        File.Move(prior, file);
        string stamp = JsonDocument.Parse(store.FindCharacter(1)!.StateJson).RootElement.GetProperty("economy_commit").GetString()!;
        File.WriteAllText(pending, JsonSerializer.Serialize(new { Receipt = stamp, Character = 1,
            Account = "buyer1", Postgres = store.PostgresUp, Auction = false }));
    }
    else
    {
        using var locked = lockFile ? File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        if (!lockFile)
        {
            File.Move(file, prior);
            Directory.CreateDirectory(file);
        }
        try
        {
            bool blocked = false;
            try { await work(); }
            catch (IOException) { blocked = true; }
            catch (UnauthorizedAccessException) { blocked = true; }
            Check(blocked && File.Exists(pending), "durable recovery intent");
        }
        finally
        {
            if (!lockFile) { Directory.Delete(file); File.Move(prior, file); }
        }
    }
    store = storage.Open();
    if (file == auction)
    {
        File.Move(file + ".next", file + ".recover");
        try
        {
            Start();
            bool blocked = false;
            try { await Page(1); }
            catch (InvalidDataException) { blocked = true; }
            Check(blocked && File.Exists(pending), "stale snapshot cannot stand in for a missing committed stage");
        }
        finally { File.Move(file + ".recover", file + ".next"); }
    }
    Start();
    await Page(1);
    Check(!File.Exists(pending), "intent retired after recovery");
}
gold = Gold();
await FailRename(inbox, () => Claim(402));
Check(Gold() == gold + 73 && Held(3035) == 3 && store.GetAccountCera("buyer1") == 460 &&
    ToInt32(await Claim(402), 1) == 0, "claim recovered exactly once after character credit");
gold = Gold();
letters = Letters().Length;
await FailRename(auction, () => Buy(1, 7, 2));
Check(Stock(2) == 7 && Gold() == gold - 100 && Letters().Length == letters + 2, "sale recovered after mail rename");
if (!store.PostgresUp)
{
    string file = Path.Combine(path, "store.json");
    File.Move(file, file + ".before");
    Directory.CreateDirectory(file);
    try
    {
        Check((await Buy(1, 8, 3))[0] == 0 && !File.Exists(pending) && Gold() == gold - 100 &&
            Stock(3) == 8 && Letters().Length == letters + 2, "wallet failure leaves stock and mail alone");
    }
    finally { Directory.Delete(file); File.Move(file + ".before", file); }
}
Console.WriteLine("PASS restart recovery after wallet commit, after mailbox replacement and before wallet rename");

gold = Gold();
var listed = await Call(1, "HandleAuctionRegisterAsync", [..GetBytes(3035), ..GetBytes(2), ..GetBytes(100)]);
Check(listed[0] == 1 && Held(3035) == 1 && Gold() == gold - 2, "listing fee and items");
ulong key = ToUInt64(listed, 1);
Check((await Bid(3, 20, key, 100, 3035))[0] == 1, "escrow before cancellation");
Check((await Call(1, "HandleAuctionCancelAsync", [0, ..GetBytes(key)]))[0] == 1 && Held(3035) == 3,
    "cancel returned inventory");
Check((await Call(1, "HandleAuctionCancelAsync", [0, ..GetBytes(key)]))[0] == 0 && Held(3035) == 3 &&
    Letters().Count(m => m.GetProperty("ToCharId").GetInt32() == 3 && m.GetProperty("Gold").GetInt32() == 100) == 1,
    "cancellation cannot duplicate inventory or escrow refund");
letters = Letters().Length;
File.WriteAllText(inbox + ".next", "[]");
File.WriteAllText(auction + ".next", "{}");
File.WriteAllText(pending, JsonSerializer.Serialize(new { Receipt = Guid.NewGuid().ToString("N"), Character = 1,
    Account = "buyer1", Postgres = store.PostgresUp, Auction = true }));
Start();
await Page(1);
Check(!File.Exists(pending) && !File.Exists(inbox + ".next") && !File.Exists(auction + ".next") &&
    Letters().Length == letters && Stock(2) == 7, "uncommitted intent discarded");
Console.WriteLine("PASS C183, C184, escrow refund and uncommitted journal recovery");

await Audit();

async Task Audit()
{
    var errors = new List<string>();
    void Expect(bool ok, string label)
    {
        if (!ok) errors.Add(label);
        Console.WriteLine((ok ? "PASS " : "FAILED ") + label);
    }
    File.WriteAllText(auction, JsonSerializer.Serialize(new { NextId = 15000, Listings = new[] { goods } }));
    File.WriteAllText(inbox, JsonSerializer.Serialize(new object[] {
        new { Id = 9, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now + 2, ExpiresAt = expires,
            Items = new[] { new { ItemId = 3037, Count = 3 } } },
        new { Id = 9001, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now + 1, ExpiresAt = expires, Gold = 22 },
        new { Id = 807, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires, Gold = 125 },
        new { Id = 808, ToCharId = 2, ToAccount = "buyer2", CreatedAt = now, ExpiresAt = expires, Gold = 256 },
        new { Id = 805, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires, Gold = 333,
            Items = new[] { new { ItemId = 0, Count = 0 } } },
        new { Id = 806, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires,
            Items = new[] { new { ItemId = 3036, Count = 8 } } }
    }));
    Start();
    await Page(1, seq:10);
    await Page(3, seq:10);
    Check((await Buy(3, 11, 1, 2, 200))[0] == 1, "prepare stale bid");
    int balance = Gold();
    Expect((await Bid(1, 11, 1, 700))[0] == 0 && Gold() == balance,
        "C185 stale stack cannot turn a bid into a buyout");
    balance = Gold();
    await Claim(805);
    await Claim(805);
    Expect(Gold() == balance + 333, "existing empty-item raid dividend credited once");
    ulong dividend = await game.GmSendMailAsync(1, "buyer1", 0, 0, 99, "raid", "deposit");
    balance = Gold();
    await Claim(dividend);
    Expect(Gold() == balance + 99 && Letters().Single(m => m.GetProperty("Id").GetUInt64() == dividend)
        .GetProperty("Items").GetArrayLength() == 0, "new raid deposit is money-only");
    await Claim(806);
    balance = Gold();
    long held = Held(3036);
    byte[] submit = [..GetBytes(3036), ..GetBytes(2), ..GetBytes(100)];
    var ticket = await Call(1, "HandleAuctionRegisterAsync", submit, 12);
    var duplicate = await Call(1, "HandleAuctionRegisterAsync", submit, 12);
    Expect(ticket[0] == 1 && ticket.SequenceEqual(duplicate) && Held(3036) == held - 2 && Gold() == balance - 2,
        "C183 replay returns original listing without a second debit");
    var cancelled = await Call(1, "HandleAuctionCancelAsync", ticket[1..], 13);
    var again = await Call(1, "HandleAuctionCancelAsync", ticket[1..], 13);
    Expect(cancelled[0] == 1 && cancelled.SequenceEqual(again) && Held(3036) == held,
        "C184 replay returns original reply without a second return");

    async Task<(bool Sent, CharRow? Row)> Highest() =>
        await (Task<(bool, CharRow?)>)typeof(GameServer).GetMethod("TrySendLevel100HighestMailAsync", Hidden)!
            .Invoke(game, ["buyer4", 4])!;
    int before = Letters().Length;
    Directory.CreateDirectory(inbox + ".next");
    try
    {
        var attempt = await Highest();
        Expect(!attempt.Sent && !CharStore.HasLevel100HighestMail(store.FindCharacter(4)!) && Letters().Length == before,
            "failed level-100 mail is retryable and unmarked");
    }
    finally { Directory.Delete(inbox + ".next"); }
    var success = await Highest();
    var repeat = await Highest();
    Expect(success.Sent && !repeat.Sent && CharStore.HasLevel100HighestMail(store.FindCharacter(4)!) &&
        Letters().Length == before + 1, "level-100 letter and flag committed once");
    balance = Gold();
    long cubes = Held(3037);
    Expect((await Claim(9001))[0] == 0 && balance == Gold() && cubes == Held(3037), "ambiguous legacy key is rejected");
    using (var stream = new MemoryStream())
    {
        await (Task)typeof(GameServer).GetMethod("HandleMailboxOpenAsync", Hidden)!.Invoke(game,
            [stream, sessions[1], Array.Empty<byte>()])!;
        var data = stream.ToArray();
        int cursor = ToInt32(data, 3) + 18;
        int rowCount = data[cursor - 2];
        var summaries = new Dictionary<ulong, ulong>();
        for (int i = 0; i < rowCount; i++)
        {
            int width = 8 + 4 + 4 + ToInt32(data, cursor + 12) + 4 + 4 + 16 + 153 + 4 + 8 + 1;
            summaries[ToUInt64(data, cursor + width - 9)] = ToUInt64(data, cursor);
            cursor += width;
        }
        ulong a = summaries[9], b = summaries[9001];
        Expect(a != b && a != 9001 && b != 9001 && ToInt32(await Claim(a, b),1) == 2 &&
            Gold() == balance + 22 && Held(3037) == cubes + 3, "N97 resolves both conflicting letter and attachment");
    }
    balance = Gold();
    var gate = typeof(GameServer).GetField("_auctionLock", Hidden)!.GetValue(game)!;
    Task Enter() => (Task)gate.GetType().GetMethod("WaitAsync")!.Invoke(gate, [])!;
    void Leave() => gate.GetType().GetMethod("Release")!.Invoke(gate, []);
    await Enter();
    var one = Claim(807);
    var two = Claim(807);
    Leave();
    var responses = await Task.WhenAll(one, two);
    Expect(responses.Sum(x => ToInt32(x,1)) == 1 && Gold() == balance + 125, "concurrent claims pay once");
    var actor = sessions[1];
    var replacement = sessions[2];
    balance = Gold(2);
    await Enter();
    var blockedClaim = Claim(808);
    actor.Account = replacement.Account;
    actor.Selected = replacement.Selected;
    sessions[2] = actor;
    Leave();
    Expect((await blockedClaim)[0] == 0 && Gold(2) == balance, "queued C95 cannot move to another character");
    Start();
    await Page(1);
    balance = Gold();
    File.Move(inbox, inbox + ".saved");
    try
    {
        Expect((await Claim(805))[0] == 0, "missing independent mailbox stops live claims");
        Start();
        Expect((await Claim(805))[0] == 0 && Gold() == balance && !File.Exists(inbox),
            "missing independent mailbox cannot replay the legacy snapshot after restart");
        bool rejected = false;
        try { await game.GmSendMailAsync(1, "buyer1", 0, 0, 55, "raid", "deposit"); }
        catch (IOException) { rejected = true; }
        Expect(rejected && !File.Exists(inbox), "missing receipts block new delivery");
    }
    finally { File.Move(inbox + ".saved", inbox); }
    Start();
    Expect(ToInt32(await Claim(805),1) == 0 && Gold() == balance, "restored mailbox remains claimed");
    Check(errors.Count == 0, string.Join(", ", errors));
}

async Task LegacyStartup()
{
    string witness = Path.Combine(path, "mails.authoritative");
    File.Move(inbox, inbox + ".seed");
    File.Move(auction, auction + ".seed");
    try
    {
        File.WriteAllText(auction, JsonSerializer.Serialize(new { NextId = 2, Mails = new[]
        {
            new { Id = 17, ToCharId = 1, ToAccount = "buyer1", CreatedAt = now, ExpiresAt = expires, Gold = 0 }
        }}));
        Start();
        Task<bool> SendReward() => (Task<bool>)typeof(GameServer).GetMethod("GrantGrowthBoosterMailAsync", Hidden)!
            .Invoke(game, [sessions[1], 1, "legacy-growth", "items", 3034L, 1])!;
        Directory.CreateDirectory(inbox + ".tmp");
        try { Check(!await SendReward() && !File.Exists(witness) && !File.Exists(inbox), "failed first delivery left no witness"); }
        finally { Directory.Delete(inbox + ".tmp"); }
        Check(await SendReward() && File.Exists(witness) && Letters().Length == 2 &&
            Letters().Any(m => m.GetProperty("Id").GetUInt64() == 17), "legacy-only mailbox migrated intact");
        ulong id = Letters().Last().GetProperty("Id").GetUInt64();
        await Claim(id);
        byte[] remove = [..GetBytes(1), ..GetBytes(id), ..GetBytes((ushort)0)];
        Directory.CreateDirectory(inbox + ".tmp");
        try { Check((await Call(1, "HandleMailboxChangeStateAsync", remove))[0] == 0, "failed C134 must reject"); }
        finally { Directory.Delete(inbox + ".tmp"); }
        Check(ToInt32(await Call(1, "HandleMailboxChangeStateAsync", remove), 1) == 1, "C134 can retry");
        Start();
        Check(await SendReward() && Letters().Length == 2 && Held(3034) == 1, "reward receipt survives delete and restart");
        Console.WriteLine("PASS old-only mailbox, failed first delivery and C134, growth reward after restart");
    }
    finally
    {
        File.Move(inbox + ".seed", inbox, true);
        File.Move(auction + ".seed", auction, true);
        store = storage.Seed([Hero(1), Hero(2), Hero(3), veteran]);
        Start();
    }
}
