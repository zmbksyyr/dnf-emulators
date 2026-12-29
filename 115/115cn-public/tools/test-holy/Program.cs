using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;
using static HolyFixture;

if (args.Length != 2) throw new ArgumentException("Holy <client> <cache>");
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
using var live = new PvfGameContent(await PvfContentSource.OpenAsync(args[0], args[1]));
live.Install();
HolyTests.Run(live);
HolyHandlerTests.Run(live);

public static class HolyFixture
{
    // TestArmoryHolySetCN: real 115 templates, no player data.
    public static readonly Dictionary<short, uint> Worn = new()
    {
        [14] = 100051414, [15] = 100151233, [16] = 100101294, [17] = 100251245, [18] = 100201207,
        [19] = 100301826, [20] = 100313529, [21] = 100323419,
        [22] = 100345963, [23] = 100354138, [25] = 100391016
    };

    public static Dictionary<short, uint> Set(int setIndex)
    {
        short[] slots = [14, 16, 15, 18, 17, 19, 20, 21, 22, 23, 25];
        return slots.Zip(Cn115HolyEquipmentCatalog.BaseItems(setIndex)!).ToDictionary(p => p.First, p => p.Second);
    }

    public static void Stages(Cn115Inventory inventory, PvfGameContent live) =>
        inventory.Armory.ConfigureStages(new PvfMichaelaEquipmentUpgradeCatalog(live.Source.ReadRaw),
            new PvfDiregieEquipmentUpgradeCatalog(live.Source.ReadRaw));

    public static void Wear(SqliteInventoryStore store, CharacterRecord hero, short slot, uint item, bool locked = false, bool journalOnly = false)
    {
        byte[] state = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), item);
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(11), 19);
        if (locked) state[96] = 1;
        if (journalOnly) state[123] = 0x10;
        if (!store.Grant(hero.AccountId, hero.Id, $"worn:{slot}", item, new(3, slot), state, [], []))
            throw new InvalidOperationException($"Cannot prepare slot {slot}");
    }

    public static byte[] Body(Dictionary<short, uint> targets, int group = 0)
    {
        byte[] body = new byte[120];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), group);
        for (short slot = 12; slot <= 25; slot++)
        {
            var row = body.AsSpan(5 + (slot - 12) * 7);
            row[0] = 3;
            BinaryPrimitives.WriteInt16LittleEndian(row[1..], slot);
            BinaryPrimitives.WriteUInt32LittleEndian(row[3..], targets.GetValueOrDefault(slot, uint.MaxValue));
        }
        return body;
    }
}

internal sealed class HolyTests
{
    readonly SqliteConnectionFactory db;
    readonly long account;
    readonly SqliteInventoryStore store;
    readonly Cn115Inventory inventory;
    readonly Cn115ArmoryTransform service;
    static readonly int[] Sets = Enumerable.Range(16201, 12).ToArray();
    static readonly uint[] Bases = Sets.SelectMany(set => Set(set).Values).Order().ToArray();

    public static void Run(PvfGameContent live)
    {
        var temp = Directory.CreateTempSubdirectory("holy-");
        var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "holy.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            var owner = new SqliteAccountStore(db).CreateAccount("HolyTest",
                Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), 100000)!.AccountId;
            var tests = new HolyTests(live, db, owner);
            tests.Eligibility();
            tests.StockGuards(live);
            tests.DirectSwitch();
            tests.Paid();
            var hero = tests.UnsealAndCycle();
            db.ClearPool();
            var reboot = new HolyTests(live, new SqliteConnectionFactory(db.DatabasePath), owner);
            reboot.Reload(hero.Id);
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }

    HolyTests(PvfGameContent live, SqliteConnectionFactory db, long account)
    {
        this.db = db;
        this.account = account;
        store = new SqliteInventoryStore(db);
        var options = new Cn115BootstrapOptions
        {
            EquipmentBagLastSlot = 64, SelectionStorageCapacity = 24, LocalPermanentItems = true
        };
        inventory = new Cn115Inventory(store, live.Items, options, stackables: live.Items);
        Stages(inventory, live);
        service = new Cn115ArmoryTransform(store, inventory, new Cn115ShopInventory(live.Items, inventory, options), options);
    }

    static void Check(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("Holy: " + scenario);
    }

    void Sql(string sql)
    {
        using var connection = db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    CharacterRecord Seed(string name, Dictionary<short, uint>? worn = null, int level = 115,
        short locked = -1, short journalOnly = -1, ArmoryItemRecord[]? initial = null)
    {
        var characters = new SqliteCharacterStore(db);
        var created = characters.Create(account, name, Encoding.ASCII.GetBytes(name), 0, 0, 24).Character!;
        Sql($"UPDATE character SET level={level}, equipment_slot_flags=63 WHERE character_id={created.Id}");
        var hero = characters.Find(account, created.Id)!;
        if (initial == null) inventory.Armory.Initialize(hero);
        else Check(store.InitializeArmory(account, hero.Id, initial), "initial stock");
        foreach (var (slot, id) in worn ?? Worn) Wear(store, hero, slot, id, locked == slot, journalOnly == slot);
        return hero;
    }

    Dictionary<uint, uint> Stock(CharacterRecord hero) =>
        store.Armory(account, hero.Id).ToDictionary(i => i.Item, i => i.Quantity);

    Dictionary<short, InventoryItemRecord> Equipped(CharacterRecord hero) =>
        store.List(account, hero.Id).Where(i => i.Address.Space == 3).ToDictionary(i => i.Address.Slot);

    string Before(CharacterRecord hero) => System.Text.Json.JsonSerializer.Serialize(new
    {
        WornAndBag = store.List(account, hero.Id), Gold = store.Gold(account, hero.Id),
        Stock = store.Armory(account, hero.Id), Set = store.ArmoryHolyPartSet(account, hero.Id)
    });

    InventoryUseResult Unseal(CharacterRecord hero, string key = "unseal") => service.Unseal(hero, key, [1], [1]);

    void Reject(CharacterRecord hero, string name, Action action)
    {
        string before = Before(hero);
        try { action(); }
        catch (InvalidDataException)
        {
            Check(before == Before(hero), "failed operation changed state: " + name);
            return;
        }
        throw new InvalidOperationException("Accepted " + name);
    }

    // Fail at the final receipt, after set, stock, equipment and costs have been applied.
    void Rollback(CharacterRecord hero, string key, byte[] body, bool unseal = false)
    {
        string before = Before(hero);
        Sql($"""
            CREATE TRIGGER fail_receipt BEFORE INSERT ON character_item_use
            WHEN NEW.character_id={hero.Id} AND NEW.operation_key='{key}'
            BEGIN SELECT RAISE(ABORT, 'holy-final-receipt'); END;
            """);
        try
        {
            if (unseal) service.Unseal(hero, key, body, [1]);
            else service.Transform(hero, key, body);
            throw new InvalidOperationException("Missing receipt");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19 && ex.Message.Contains("holy-final-receipt")) { }
        finally { Sql("DROP TRIGGER fail_receipt"); }
        Check(before == Before(hero) && store.FindUse(account, hero.Id, key, body) == null, "rollback " + key);
    }

    static void Twice(Func<InventoryUseResult> apply, string name)
    {
        var first = apply();
        var replay = apply();
        Check(!first.Replayed && replay.Replayed && first.Response[0] == 1 &&
            first.Response.SequenceEqual(replay.Response), "commit/replay " + name);
    }

    void Snapshot(CharacterRecord hero, int expectedSet, uint extra = 0)
    {
        var c = new GameConnectionState(1, 0, null!, new LogicalSessionStore().Attach("local"))
            { Cn115KeyMaterial = new byte[334] };
        byte[] wire = inventory.Armory.Build(c, hero);
        Check(wire[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(1)) == 2610 && wire[15] == 1,
            "N2610 header");
        byte[] compressed = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2610, wire.AsSpan(16), false);
        using var zip = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        zip.CopyTo(plain);
        var snapshot = EquipmentArmoryCn115.Parse(plain.ToArray());
        Check(BinaryPrimitives.ReadInt32LittleEndian(snapshot.Extension.AsSpan(60)) == expectedSet &&
            store.ArmoryHolyPartSet(account, hero.Id) == expectedSet, "N2610 selected set");
        for (int i = 0; i < 5; i++)
            Check(BinaryPrimitives.ReadInt32LittleEndian(snapshot.Extension.AsSpan(64 + i * 4)) == 2,
                "N2610 armor stage " + i);
        Check(snapshot.Items.Select(i => new ArmoryItemRecord(i.Item, i.Quantity)).SequenceEqual(store.Armory(account, hero.Id)),
            "N2610 vs persistent stock");
        var bases = snapshot.Items.Where(i => Cn115HolyEquipmentCatalog.IsBaseItem(i.Item)).ToArray();
        Check(expectedSet == 0 ? bases.Length == 0 :
            bases.Select(i => i.Item).SequenceEqual(Bases) && bases.All(i => i.Quantity == (i.Item == extra ? 3 : 1)),
            "N2610 permanent copies");
    }

    void Eligibility()
    {
        Check(Bases.Distinct().Count() == 132, "12 distinct sets");
        foreach (int set in Sets)
        foreach (var (slot, id) in Set(set))
        {
            var item = inventory.Equipment(id)!;
            var rule = inventory.Rule(id)!;
            Check(rule.MinimumLevel == 115 && rule.Type == Cn115EquipmentSlots.Type(slot) &&
                PvfNpcShopCatalog.Scalar(item, "[part set index]") == set &&
                PvfEquipmentArmory.Rarity(item) == (slot is >= 19 and <= 21 ? "primeval" : "epic"),
                $"PVF set {set} slot {slot}");
        }

        // Find real, correctly fitted, level-115 items below the eligibility cutoffs.
        uint Example(short slot, string rarity, uint family) =>
            inventory.Armory.Catalog.Rules.GetProperty("categories").EnumerateObject()
                .SelectMany(p => p.Value.EnumerateArray()).Select(n => n.GetUInt32())
                .First(id => id / 10000 == family && inventory.Rule(id) is { MinimumLevel: 115 } rule &&
                    rule.Type == Cn115EquipmentSlots.Type(slot) && PvfEquipmentArmory.Rarity(inventory.Equipment(id)!) == rarity);
        void Ineligible(string name, short slot, uint replacement)
        {
            var worn = new Dictionary<short, uint>(Worn) { [slot] = replacement };
            var invalid = Seed(name, worn);
            Reject(invalid, name, () => Unseal(invalid));
        }
        Ineligible("OtherSet", 14, 100051415);
        Ineligible("BaseMix", 14, Set(16203)[14]);
        Ineligible("EpicNeck", 19, Example(19, "epic", 10030));
        Ineligible("LowSpecial", 25, Example(25, "legendary", 10039));
        var low = Seed("Low", level: 114);
        Reject(low, "level 114", () => Unseal(low));
        Reject(low, "persistent level 114", () => Unseal(low with { Level = 115 }));
        var bases = Seed("Bases", Set(16203));
        Reject(bases, "base armor before unlocking", () => Unseal(bases));
        Snapshot(bases, 0);
        var locked = Seed("Locked", locked: 18);
        Reject(locked, "locked armor", () => service.Transform(locked, "locked", Body(Set(16203))));
        Console.WriteLine("PASS PVF: 12 x 11, level, rarity, mixed and locked armor, no auto-grant on login");
    }

    void StockGuards(PvfGameContent live)
    {
        var full = Seed("Full", initial: Enumerable.Range(1, 1917)
            .Select(i => new ArmoryItemRecord((uint)i, 1)).ToArray());
        Reject(full, "unseal exceeds N2610 capacity", () => Unseal(full));
        var hero = Seed("Guard", initial: [new(Worn[14], 99)]);
        Rollback(hero, "fail-unseal", [1], unseal: true);
        Twice(() => Unseal(hero), "retry unseal");
        Reject(hero, "return exceeds stock limit", () => service.Transform(hero, "full", Body(Set(16203))));
        var view = store.ArmoryEquipmentView(account, hero.Id);
        Check(!store.ReconcileHolyArmory(account, hero.Id, 16203, 16204, Bases,
            Set(16204).Where(p => p.Key <= 18).Select(p => (new ItemAddress(3, p.Key), p.Value)).ToArray())
            && store.ArmoryHolyPartSet(account, hero.Id) == view.Set, "reject stale equipped snapshot");

        var options = new Cn115BootstrapOptions();
        var delivery = new Cn115ShopInventory(live.Items, inventory, options);
        var create = new Cn115ArmoryCreation(store, inventory, delivery, options);
        byte[] request = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(1), 1);
        request.AsSpan(5, 48).Fill(255);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(5), Set(16203)[14]);
        Reject(hero, "permanent base cannot be crafted", () => create.Create(hero, "create", request));
        var extract = new Cn110ArmoryExtraction(store, new Cn110ArmoryTransactions(db), inventory, delivery, options,
            new Cn110ExtractionCatalog(inventory.Armory.Catalog.Rules, false), false);
        byte[] source = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(source, Set(16203)[14]);
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(4), 1);
        Reject(hero, "permanent base cannot be extracted", () => extract.Extract(hero, "extract", source));
        Console.WriteLine("PASS stock guards: capacity, return limit, unseal rollback, stale snapshot, creation and extraction");
    }

    void DirectSwitch()
    {
        var hero = Seed("Direct", journalOnly: 14);
        Reject(hero, "different first set", () => service.Transform(hero, "wrong", Body(Set(16204))));
        var body = Body(Set(16203));
        Rollback(hero, "direct", body);
        Twice(() => service.Transform(hero, "direct", body), "C2260 direct unlock");
        Snapshot(hero, 16203);
        Check(Equipped(hero).All(kv => kv.Value.Item == Set(16203)[kv.Key]), "direct switch");
        Check(Equipped(hero)[14].State[123] == 0x90 && Stock(hero).GetValueOrDefault(Worn[14]) == 0,
            "journal-only restriction preserved, no extra credit");
        Console.WriteLine("PASS C2260: direct same-set unlock, rollback at receipt, retry");
    }

    void Paid()
    {
        const uint source = 100051414, target = 100051415, epic = 100051286, fragment = 10401346;
        var coat = new Dictionary<short, uint> { [14] = source };
        var pay = Body(new() { [14] = target }, 1);
        var reverse = Body(new() { [14] = source }, 2);
        var hero = Seed("Paid", coat, initial: [new(epic, 1)]);
        var original = Equipped(hero)[14];
        Reject(hero, "insufficient gold", () => service.Transform(hero, "paid", pay));
        store.SetGold(account, hero.Id, 41000);
        Reject(hero, "downgrade", () => service.Transform(hero, "plain", Body(new() { [14] = epic }, 1)));
        Rollback(hero, "paid", pay);
        Twice(() => service.Transform(hero, "paid", pay), "paid");
        var stock = Stock(hero);
        var changed = Equipped(hero)[14];
        Check(stock.Count == 2 && stock[epic] == 0 && stock[source] == 1 &&
            store.ArmoryHolyPartSet(account, hero.Id) == 0 && store.Gold(account, hero.Id) == 1000 &&
            changed.Instance == original.Instance && changed.Item == target && changed.State[123] == 0x80,
            "same-set epic debit, gold and returned ascended armor");
        Reject(hero, "missing fragments", () => service.Transform(hero, "back", reverse));
        byte[] state = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state, 121);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), fragment);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), 9);
        Check(store.Grant(account, hero.Id, "fragments", fragment, new(0, 121), state, [], []), "grant fragments");
        Twice(() => service.Transform(hero, "back", reverse), "reverse");
        var left = store.List(account, hero.Id).Single(i => i.Item == fragment);
        stock = Stock(hero);
        Check(stock[source] == 0 && stock[epic] == 0 && stock[target] == 1 &&
            store.Gold(account, hero.Id) == 1000 && Equipped(hero)[14].Item == source &&
            BinaryPrimitives.ReadUInt32LittleEndian(left.State.AsSpan(6)) == 1, "reverse costs eight fragments");

        var baseOnly = Seed("NotDebit", coat, initial: [new(Set(16204)[14], 1), new(epic, 0)]);
        store.SetGold(account, baseOnly.Id, 41000);
        Reject(baseOnly, "permanent base cannot pay", () => service.Transform(baseOnly, "paid", pay));
        var locked = Seed("PaidLock", coat, locked: 14, initial: [new(epic, 1)]);
        store.SetGold(account, locked.Id, 41000);
        Reject(locked, "locked paid armor", () => service.Transform(locked, "paid", pay));
        Console.WriteLine("PASS paid ascended: epic substitution, 40000 gold / 8 fragments, rollback, replay and stage protection");
    }

    CharacterRecord UnsealAndCycle()
    {
        var missing = new Dictionary<short, uint>(Worn);
        missing.Remove(25);
        var hero = Seed("Cycle", missing);
        Reject(hero, "missing earring", () => Unseal(hero));
        Wear(store, hero, 25, Worn[25]);
        var original = Equipped(hero);
        var expected = Stock(hero);
        Twice(() => Unseal(hero), "unseal");
        foreach (uint id in Bases) expected[id] = 1;
        Check(Stock(hero).OrderBy(kv => kv.Key).SequenceEqual(expected.OrderBy(kv => kv.Key)),
            "unlock grants 132 bases before N2610");
        Snapshot(hero, 16203);
        Reject(hero, "conflicting replay", () => service.Unseal(hero, "unseal", [2], [1]));
        string before = Before(hero);
        Check(Unseal(hero, "again").Response[0] == 1 && Before(hero) == before, "new key does not multiply stock");

        var partial = Body(new() { [14] = Set(16203)[14] });
        Reject(hero, "partial armor", () => service.Transform(hero, "partial", partial));
        var mixed = Set(16204);
        mixed[25] = Set(16203)[25];
        Reject(hero, "mixed sets", () => service.Transform(hero, "mixed", Body(mixed)));
        mixed[25] = Worn[25];
        Reject(hero, "mixed free/ordinary", () => service.Transform(hero, "mixed", Body(mixed)));
        var bag = Body(Set(16204));
        bag[5 + (14 - 12) * 7] = 0;
        Reject(hero, "non-worn free source", () => service.Transform(hero, "bag", bag));

        var current = new Dictionary<short, uint>(Worn);
        foreach (int set in Sets.Skip(2).Concat(Sets.Take(2)))
        {
            var targets = Set(set);
            if (set == 16203) targets = targets.Where(kv => kv.Key <= 18).ToDictionary();
            byte[] body = Body(targets);
            Twice(() => service.Transform(hero, $"switch:{set}", body), "switch " + set);
            foreach (var (slot, id) in targets)
            {
                if (current[slot] == Worn[slot]) expected[Worn[slot]] = expected.GetValueOrDefault(Worn[slot]) + 1;
                current[slot] = id;
            }
            Check(Stock(hero).OrderBy(kv => kv.Key).SequenceEqual(expected.OrderBy(kv => kv.Key)),
                $"unchanged bases and single return of originals {set}");
            var items = store.List(account, hero.Id);
            Check(items.Count == 11 && store.Gold(account, hero.Id) == 0, "no extra items or payment");
            foreach (var item in items)
            {
                short slot = item.Address.Slot;
                var prior = original[slot];
                var state = prior.State.ToArray();
                BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), current[slot]);
                if (current[slot] != prior.Item) state[123] |= 0x80;
                Check(item.Address == prior.Address && item.Instance == prior.Instance &&
                    item.Item == current[slot] && item.State.SequenceEqual(state), $"instance and growth {set}/{slot}");
            }
            Snapshot(hero, set);
        }
        var other = Seed("Isolated");
        Snapshot(other, 0);
        Console.WriteLine("PASS C2474 + C2260: eligibility, replay, all 12 sets, 132 permanent entries and character isolation");
        return hero;
    }

    void Reload(long id)
    {
        var hero = new SqliteCharacterStore(db).Find(account, id)!;
        var final = Set(16202);
        Check(Equipped(hero).All(kv => kv.Value.Item == final[kv.Key]) &&
            store.ArmoryHolyPartSet(account, id) == 16202, "selection and worn equipment survive reload");
        Snapshot(hero, 16202);
        var old = Body(Set(16204));
        string before = Before(hero);
        Check(service.Transform(hero, "switch:16204", old).Replayed && before == Before(hero),
            "stale replay after reboot does not revert the set");
        // Repair missing/zero inventory and stale selection without overwriting stock above the floor.
        Sql($"""
            DELETE FROM character_armory_item WHERE character_id={id} AND item_id IN ({Bases[0]},{Bases[1]});
            UPDATE character_armory_item SET quantity=0 WHERE character_id={id} AND item_id={Bases[2]};
            UPDATE character_armory_item SET quantity=3 WHERE character_id={id} AND item_id={Bases[3]};
            UPDATE character_armory_state SET holy_part_set=16211 WHERE character_id={id};
            """);
        Snapshot(hero, 16202, Bases[3]);
        Snapshot(hero, 16202, Bases[3]);
        Console.WriteLine("PASS relog N2610: persisted set and stages, replay, idempotent legacy repair");
    }
}
