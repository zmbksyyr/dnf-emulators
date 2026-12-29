using System.Buffers.Binary;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

public static class ArmoryTests
{
    private static byte[] Request(int group, params (int Slot, uint Item)[] items)
    {
        var body = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), group);
        body.AsSpan(5, 48).Fill(0xff);
        foreach (var (slot, item) in items)
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5 + (slot - 14) * 4), item);
        return body;
    }

    private static void Check(bool ok, string scenario)
    {
        if (!ok) throw new InvalidOperationException("C2266: " + scenario);
    }

    public static void Run(string client, string cache)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var live = new PvfGameContent(PvfContentSource.OpenAsync(client, cache).GetAwaiter().GetResult());
        live.Install();
        var temp = Directory.CreateTempSubdirectory("armory-create-");
        var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "test.db"));
        try
        {
            new SqliteBootstrapStore(db).Migrate();
            var owner = new SqliteAccountStore(db).CreateAccount("ArmoryTest", Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"), 100000)!.AccountId;
            var characters = new SqliteCharacterStore(db);
            var store = new SqliteInventoryStore(db);
            var opts = new Cn115BootstrapOptions { EquipmentBagLastSlot = 9, SelectionStorageCapacity = 24 };
            var inventory = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
            var service = new Cn115ArmoryCreation(store, inventory, new Cn115ShopInventory(live.Items, inventory, opts), opts);
            CharacterRecord Seed(string name, IEnumerable<uint> items)
            {
                var who = characters.Create(owner, name, Encoding.ASCII.GetBytes(name), 0, 0, 24).Character!;
                Check(store.InitializeArmory(owner, who.Id, items.Select(i => new ArmoryItemRecord(i, 1)).ToArray()), "seed");
                return who with { Level = 115 };
            }

            const uint coat = 100051317, stone = 100391202, soul = 10361513, fragment = 10401346;
            var hero = Seed("Mixed", [coat, stone]);
            store.SetGold(owner, hero.Id, 60000);
            store.SetSharedMaterial(owner, soul, 1);
            var mixed = Request(1, (14, coat), (25, stone));
            void Reject(string key, byte[] body)
            {
                try { service.Create(hero, key, body); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("C2266 accepted " + key);
            }
            Reject("wrong-part", Request(1, (14, stone)));
            Reject("unknown-payment", Request(3, (25, stone)));
            Reject("missing-fragments", Request(2, (25, stone)));
            Reject("bag-full", mixed);
            Check(store.Gold(owner, hero.Id) == 60000 && store.SharedMaterials(owner)[soul] == 1 &&
                store.Armory(owner, hero.Id).Count(i => i.Quantity == 1) == 2 &&
                store.List(owner, hero.Id).Count == 0, "rejections leave costs, stock and bag intact");
            opts.EquipmentBagLastSlot = 64;
            Check(service.Create(hero, "mixed", mixed).Response[0] == 1 && service.Create(hero, "mixed", mixed).Replayed,
                "mixed creation and replay");
            Check(store.Gold(owner, hero.Id) == 0 && store.SharedMaterials(owner).GetValueOrDefault(soul) == 0 &&
                store.List(owner, hero.Id).Select(i => i.Item).Order().SequenceEqual(new[] { coat, stone }) &&
                !store.Armory(owner, hero.Id).Any(i => i.Quantity > 0), "mixed charge and delivery exactly once");

            var catalog = live.GetPvfEquipmentArmory();
            var targets = catalog.Rules.GetProperty("categories").GetProperty("amalgamation group")
                .EnumerateArray().Select(j => j.GetUInt32()).Where(id => catalog.CreationCost(id, 1) != null).ToArray();
            Check(targets.Length == 102, "current fusion recipe count");
            int fixture = 0;
            foreach (int payment in new[] { 1, 2 })
            foreach (var chunk in targets.Chunk(51))
            {
                var who = Seed("Stone" + (char)('A' + fixture++), chunk);
                uint cost = checked((uint)chunk.Sum(id => (long)catalog.CreationCost(id, payment)!.Single().Count));
                if (payment == 1) store.SetGold(owner, who.Id, cost);
                else
                {
                    byte[] state = new byte[212];
                    BinaryPrimitives.WriteInt16LittleEndian(state, 121);
                    BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), fragment);
                    BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), cost);
                    Check(store.Grant(owner, who.Id, "fragments", fragment, new(0, 121), state, [], []), "grant fragments");
                }
                foreach (uint id in chunk)
                {
                    var part = inventory.Equipment(id)!.Sections.GetProperty("[amalgamation part]")[0][0].GetString();
                    var slot = Enumerable.Range(14, 12).Single(s => Cn115EquipmentSlots.Type((short)s) == part);
                    var result = service.Create(who, $"stone:{id}", Request(payment, (slot, id)));
                    Check(result.Response[0] == 1 && !result.Replayed, "fresh delivery");
                }
                var received = store.List(owner, who.Id);
                Check(received.Select(i => i.Item).Order().SequenceEqual(chunk.Order()) &&
                    received.All(i => PvfPackageResultFlags.BansTradableSoul(i.State)) &&
                    store.Gold(owner, who.Id) == 0 && !store.Armory(owner, who.Id).Any(i => i.Quantity > 0),
                    "exact cost, marked items and exhausted stock");
            }
            Console.WriteLine($"PASS C2266: {targets.Length} fusion recipes x 2 payments, mixed batch, replay and rollback");
        }
        finally
        {
            db.ClearPool();
            temp.Delete(true);
        }
    }
}
