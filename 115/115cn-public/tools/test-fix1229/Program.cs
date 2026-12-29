using System.Buffers.Binary;
using System.Net;
using System.Reflection;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using DNF115CN.Server.Configuration;
using DNF115CN.Server.Hosting;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    Console.WriteLine("PASS " + name);
    passed++;
}

static bool Rejected(Action call)
{
    try { call(); return false; }
    catch (Exception e) when (e is ArgumentException or InvalidDataException or EquipmentQualityException) { return true; }
}

// Only construct the listener plan: no ports are opened.
var config = new ServerConfig { Servers = [], BindAddress = IPAddress.Any.ToString(), GameBindAddress = IPAddress.Any.ToString() };
config.Game.Bootstrap.RelayPort = 7278;
config.Game.Bootstrap.RelayAddress = "192.0.2.1";
var ctor = typeof(ServerComposition).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
var plan = (ServerComposition)ctor.Invoke([config, null, "", null, null, null, null, null, null]);
foreach (bool relay in new[] { false, true })
{
    config.Game.Bootstrap.PartyWire.PeerRelayEnabled = relay;
    Check(plan.BuildListeners().Count(d => d.Port == 7278) == 1, $"single wildcard listener (relay={relay})");
}
config.GameBindAddress = "127.0.0.2";
config.Game.Bootstrap.RelayAddress = "127.0.0.1";
Check(plan.BuildListeners().Count(d => d.Port == 7278) == 2, "preserve split local addresses");

var temp = Directory.CreateTempSubdirectory("fix1229-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
try
{
    new SqliteBootstrapStore(db).Migrate();
    var accounts = new SqliteAccountStore(db);
    var characters = new SqliteCharacterStore(db);
    var store = new SqliteInventoryStore(db);
    long Account(string name) => accounts.CreateAccount(name, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), 100000)!.AccountId;
    var owner = Account("FixtureA");
    var other = Account("FixtureB");
    CharacterRecord Create(long account, string name) =>
        characters.Create(account, name, Encoding.ASCII.GetBytes(name), 0, 0, 24).Character!;
    var hero = Create(owner, "TestA");
    var alt = Create(owner, "TestB");
    var stranger = Create(other, "TestC");
    void Sql(string sql)
    {
        using var conn = db.Open();
        using var command = conn.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
    Sql($"INSERT INTO character_skin(character_id,skin_id) VALUES({hero.Id},28208);" +
        $"INSERT INTO account_skin(account_id,skin_id) VALUES({owner},28209)");
    var skins = new SqliteSkinStore(db);
    Check(skins.SiblingSkinIds(owner, alt.Id).Contains(28208u) && skins.SelectWeapon(owner, alt.Id, 28208), "legacy weapon collection shared with alt");
    Check(skins.SelectWeapon(owner, hero.Id, 28209) && skins.SelectedWeapon(owner, hero.Id) == 28209 &&
        skins.SelectedWeapon(owner, alt.Id) == 28208, "shared unlock, independent selection");
    Check(!skins.SelectWeapon(other, stranger.Id, 28209) && !skins.SelectWeapon(owner, stranger.Id, 28208) &&
        skins.SiblingSkinIds(other, stranger.Id).Length == 0, "other account cannot access weapon collection");
    Sql($"INSERT INTO account_storage(account_id,capacity,gold) VALUES({owner},24,30000000)");
    store.SetGold(owner, hero.Id, 60000000);
    var preferred = Cn115EquipmentGold.Quote(store, hero, 50000000, true, true);
    Check(preferred.WalletCost == 20000000 && preferred.AccountGold != null, "sole uses vault first and wallet remainder");
    Check(Cn115EquipmentGold.Quote(store, hero, 50000000, true).WalletCost == 50000000, "non-sole keeps wallet priority");
    Check(Rejected(() => Cn115EquipmentGold.Quote(store, hero, 90000001, true, true)), "insufficient combined gold rejected");

    if (args.Length != 2) throw new ArgumentException("Supply client copy and isolated PVF cache");
    using var live = new PvfGameContent(await PvfContentSource.OpenAsync(args[0], args[1]));
    live.Install();
    var opts = new Cn115BootstrapOptions { ShopConsumableLastSlot = 120, EquipmentBagLastSlot = 64,
        EquipmentMoveTrailerHex = "0000000000", ArmoryUseVaultMaterials = true, SelectionStorageCapacity = 24 };
    var inv = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
    inv.Skills = new Cn115Skills(new SqliteSkillStore(db), new PvfSkillCatalog(live.Skills), characters, opts);
    var delivery = new Cn115ShopInventory(live.Items, inv, opts);
    var vault = new Cn115Storage(new SqliteStorageStore(db), inv, delivery, opts);
    inv.EquipmentVault = new Cn110EquipmentVault(new SqliteDungeonGuideStore(db), new Lazy<ushort>(() => 4), vault);
    var events = live.Activities(new PvfStringTable(live.Documents));
    var settings = new Cn115Activities(db.DatabasePath, [877], () => events);
    Check(!settings.ActiveIds().Contains((ushort)877), "old default cannot enable shop lock");
    Check(Rejected(() => settings.Apply(new([new(877, "on", 0)]))) &&
        Rejected(() => settings.Apply(new([new(877, "schedule", 0)]))), "manual and scheduled shop lock denied");
    Check(settings.Read().Activities.Length == 0, "denied GM change leaves file intact");
    var warrior = hero with { Job = 11, Growth = 4, Level = 115, EquipmentSlots = 255 };
    var shield = new ItemMoveCn115.Request(0, 9, 28208, 0, 3, 24, 0, 0);
    Check(!Cn115KnightShields.Handles(warrior, shield) && Cn115KnightShields.Handles(warrior with {Job=12}, shield), "guardian shield stays separate");
    Check(Cn115EquipmentSlots.Type(24, "[weapon]") == "[weapon]" && inv.FitsSubWeapon(warrior, 28208) &&
        !inv.FitsSubWeapon(warrior with {Growth=3}, 28208) && !inv.FitsSubWeapon(warrior, 100323675), "slot 24 allows only female slayer branch 4 beam sword");

    byte[] Grant(uint item, short slot, uint count = 1, byte space = 0, byte quality = 0)
    {
        var state = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
        state[SoleEquipmentCn115.QualityOffset] = quality;
        if (!store.Grant(owner, hero.Id, $"test:{space}:{slot}", item, new(space, slot), state, [], []))
            throw new InvalidOperationException($"fixture grant {slot}");
        return state;
    }
    Grant(28208, 9);
    Check(inv.CanPlace(warrior, store.List(owner, hero.Id).Single(x => x.Item == 28208), new(3,24)), "actual subweapon eligibility");
    Check(inv.MoveWithResponse(warrior, shield, "wear") != null &&
        store.List(owner, hero.Id).Single(x=>x.Item==28208).Address == new ItemAddress(3,24), "subweapon equips through C19");
    Check(inv.RosterAppearance(warrior).Any(x=>x.Slot == 24) &&
        !inv.RosterAppearance(warrior with {Growth=3}).Any(x=>x.Slot == 24), "subweapon only visible in matching roster");
    var takeOff = new ItemMoveCn115.Request(3, 24, 28208, 0, 0, 9, 0, 0);
    Check(inv.MoveWithResponse(warrior, takeOff, "remove") != null &&
        store.List(owner, hero.Id).Single(x=>x.Item==28208).Address == new ItemAddress(0,9), "subweapon unequips");
    Grant(10362564, 76, 7);
    var stack = new Cn115StackableMovement(store, delivery, opts);
    var move = new ItemMoveCn115.Request(0, 91, 0, 0, 0, 76, 10362564, 0);
    byte[]? Drag() => stack.Move(hero, move, "drag", ItemMoveCn115.BuildRequest(move), ItemMoveCn115.BuildSuccess(move, new byte[5]));
    var ack = Drag();
    Check(ack is {Length:24} && BinaryPrimitives.ReadInt16LittleEndian(ack.AsSpan(2)) == 76 &&
        BinaryPrimitives.ReadInt16LittleEndian(ack.AsSpan(9)) == 91 && BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(4)) == 7,
        "whole-stack drag ack has source, quantity, destination");
    Check(Drag()!.SequenceEqual(ack!) && store.List(owner, hero.Id).Single(x=>x.Item==10362564).Address.Slot == 91,
        "drag replay does not swap back");

    var catalog = new PvfSoleEquipmentCatalog(live.SoleEquipment);
    var sole = new Cn115SoleEquipment(store, inv, delivery, opts, catalog, (_,_) => 3);
    const uint ring = 100323675, stone = 100354181, ear = 100391142;
    var ringRule = catalog.Find(ring)!;
    ushort option = checked((ushort)ringRule.Options.First());
    var change = new byte[16];
    change[2] = 10;
    BinaryPrimitives.WriteUInt32LittleEndian(change.AsSpan(6), ring);
    BinaryPrimitives.WriteUInt16LittleEndian(change.AsSpan(10), option);
    Grant(ring, 10, quality:ringRule.Maximum);
    Check(sole.Execute(hero, 2475, "option", change).Response[0] == 1 &&
        SoleEquipmentCn115.Option(store.List(owner,hero.Id).Single(x=>x.Item==ring).State) == option &&
        sole.Execute(hero, 2475, "option", change).Replayed, "ring selection persists and replays");
    change[10] = change[11] = 0;
    Check(Rejected(() => sole.Execute(hero,2475,"bad",change)), "unknown ring option rejected");
    Grant(ear, 25, space:3, quality:catalog.Find(ear)!.Maximum);
    Check(sole.TryTriggerTownChatEffect(hero, "万千气象") is {OpCode:2653, ItemId:ear} &&
        sole.TryTriggerTownChatEffect(hero, "万千气象") == null, "worn max precision effect and cooldown");
    Grant(stone, 11, quality:catalog.Find(stone)!.Maximum);
    Check(sole.TryTriggerTownChatEffect(hero, "膜拜") == null, "unworn effect denied");
    var reseal = new byte[16];
    reseal[0] = 11;
    BinaryPrimitives.WriteUInt32LittleEndian(reseal.AsSpan(2), stone);
    reseal[11] = 1;
    Check(Rejected(()=>sole.TryReseal(hero, "short", reseal)) && store.Gold(owner,hero.Id) == 60000000 &&
        store.AccountVaultGold(owner,hero.Id)!.Gold == 30000000, "missing reseal materials cost nothing");
    Grant(10404807,121,200);
    Grant(10404719,122,500);
    Grant(10361516,123);
    var result = sole.TryReseal(hero, "seal", reseal);
    Check(result.UsedVault && store.Gold(owner,hero.Id) == 40000000 && store.AccountVaultGold(owner,hero.Id)!.Gold == 0 &&
        store.List(owner,hero.Id).Single(x=>x.Item==stone).State[13] == 1, "reseal commits state, materials and split payment");
    Check(sole.TryReseal(hero,"seal",reseal).Use.Replayed && Rejected(()=>sole.TryReseal(hero,"again",reseal)) &&
        store.Gold(owner,hero.Id) == 40000000, "reseal retry charged only once");
    var access = typeof(Cn115Storage).GetMethod("AllowsAccountStorage", BindingFlags.NonPublic | BindingFlags.Static)!;
    var sealedRow = store.List(owner,hero.Id).Single(x=>x.Item==stone);
    var def = live.Items.FindEquipment(stone)!;
    Check((bool)access.Invoke(null, [def, true, sealedRow.State])!, "resealed sole item accepted by account vault");
    var wearStone = new ItemMoveCn115.Request(0, 11, stone, 0, 3, 23, 0, 0);
    Check(inv.MoveWithResponse(warrior, wearStone, "open") != null &&
        store.List(owner,hero.Id).Single(x=>x.Item==stone).State[13] == 0, "wearing stone removes seal");
    Check(!(bool)access.Invoke(null, [def, true, store.List(owner,hero.Id).Single(x=>x.Item==stone).State])!,
        "opened stone no longer accepted by account vault");
    // Use the actual PVF recipes, with one shared vault and a nonzero wallet.
    Sql($"UPDATE account_storage SET gold=105000000 WHERE account_id={owner}");
    Grant(10404718,124);
    Grant(10404807,125,1008);
    Grant(10404719,126,2020);
    Grant(10361516,127,5);
    var craft = new Cn115SoleEquipment(store, inv, delivery, opts, catalog, (lo,hi)=>lo);
    var make = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(make.AsSpan(1),stone);
    make[5]=1;
    var made = craft.Execute(hero,2290,"make",make);
    var newStone = store.List(owner,hero.Id).Single(x=>x.Item==stone && x.Address.Space==0);
    Check(made.Response[0]==1 && store.Gold(owner,hero.Id)==40000000 && store.AccountVaultGold(owner,hero.Id)!.Gold==5000000,
        "real recipe creates one stone from vault gold");
    Check(craft.Execute(hero,2290,"make",make).Replayed &&
        store.List(owner,hero.Id).Count(x=>x.Item==stone && x.Address.Space==0)==1, "creation replay no duplicate");
    var raise = new byte[16];
    BinaryPrimitives.WriteInt16LittleEndian(raise.AsSpan(2),newStone.Address.Slot);
    raise[4]=1;
    Check(craft.Execute(hero,2289,"quality",raise).Response[0]==1 && store.Gold(owner,hero.Id)==40000000 &&
        store.AccountVaultGold(owner,hero.Id)!.Gold==1000000 &&
        SoleEquipmentCn115.Quality(store.List(owner,hero.Id).Single(x=>x.Instance==newStone.Instance).State)==
            SoleEquipmentCn115.Quality(newStone.State)+5, "real recipe raises precision from vault gold");
    Check(craft.Execute(hero,2289,"quality",raise).Replayed &&
        store.AccountVaultGold(owner,hero.Id)!.Gold==1000000, "quality replay no duplicate charge");
    Console.WriteLine($"PASS {passed} repair checks");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}
