using System.Buffers.Binary;
using System.Text;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
int passed = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {++passed} {label}");
}
var temp = Directory.CreateTempSubdirectory("linus1229-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "fixture.db"));
try
{
    new SqliteBootstrapStore(db).Migrate();
    var accounts = new SqliteAccountStore(db);
    var characters = new SqliteCharacterStore(db);
    var store = new SqliteInventoryStore(db);
    long Account(string name) => accounts.CreateAccount(name, Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), 100000)!.AccountId;
    var owner = Account("FixtureA");

    var hero = characters.Create(owner, "TestA", Encoding.ASCII.GetBytes("TestA"), 0, 0, 24).Character!;
    var alt = characters.Create(owner, "TestB", Encoding.ASCII.GetBytes("TestB"), 0, 0, 24).Character!;
    var skins = new SqliteSkinStore(db);
    if (args.Length != 2) throw new ArgumentException("Supply client copy and isolated PVF cache");
    using var live = new PvfGameContent(await PvfContentSource.OpenAsync(args[0], args[1]));
    live.Install();
    var opts = new Cn115BootstrapOptions { ShopConsumableLastSlot = 120, EquipmentBagLastSlot = 64,
        EquipmentMoveTrailerHex = "0000000000", ArmoryUseVaultMaterials = true, SelectionStorageCapacity = 24 };
    var inv = new Cn115Inventory(store, live.Items, opts, stackables: live.Items);
    inv.Skills = new Cn115Skills(new SqliteSkillStore(db), new PvfSkillCatalog(live.Skills), characters, opts);

    inv.WeaponSkins = new Cn115Skins(new PvfSkinCatalog(live.SkinStorage), skins, store, live.Items, inv, opts)
        { WeaponRegistration = true };
    var craft = new Cn115WeaponMorph(store, inv, opts, TimeProvider.System);
    InventoryItemRecord Grant(uint id, short slot, uint count = 1)
    {
        byte[] state = new byte[212];
        BinaryPrimitives.WriteInt16LittleEndian(state, slot);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), count);
        if (!store.Grant(owner, hero.Id, Guid.NewGuid().ToString("N"), id, new(0, slot), state, [], []))
            throw new InvalidOperationException("grant");
        return Items().Single(i => i.Address == new ItemAddress(0,slot));
    }
    IReadOnlyList<InventoryItemRecord> Items() => store.List(owner, hero.Id);
    MorphResult Forge(InventoryItemRecord item, CharacterRecord? who = null) =>
        craft.CraftSelected(who ?? hero, item, Cn115WeaponMorph.MoldKind.Premium, () => true);
    uint Molds() => BinaryPrimitives.ReadUInt32LittleEndian(Items().Single(i => i.Item == 490704427).State.AsSpan(6));
    bool Own(uint weapon) => skins.Read(owner, alt.Id).Account.Contains(weapon);
    void Sql(string sql)
    {
        using var conn = db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
    var sword = Grant(28208, 9);
    Grant(490704427,121,3);
    Check(craft.CraftSelected(hero, sword, Cn115WeaponMorph.MoldKind.Premium, () => false) == MorphResult.Rejected &&
        Molds() == 3 && !Own(28208), "stale selection does not consume");
    Sql($"INSERT INTO character_skin(character_id,skin_id) VALUES({alt.Id},28208)");
    Check(Forge(sword) == MorphResult.Rejected && Molds() == 3 && !Own(28208), "legacy sibling owns weapon");
    Sql($"DELETE FROM character_skin WHERE character_id={alt.Id} AND skin_id=28208");
    Sql("""
        CREATE TRIGGER block_mold BEFORE UPDATE OF state ON character_item
        WHEN OLD.item_id=490704427 BEGIN SELECT RAISE(IGNORE); END
        """);
    Check(Forge(sword) == MorphResult.Rejected && Molds() == 3 && !Own(28208) &&
        Items().Any(i => i.Instance == sword.Instance), "failed mold decrement rolls back weapon and unlock");
    Sql("DROP TRIGGER block_mold");
    var result = Forge(sword);
    Check(result == MorphResult.Registered && Own(28208) && Molds() == 2 && Items().Count == 1,
        $"Linus direct account unlock, no product: {result}");
    Check(Forge(sword) == MorphResult.Rejected && Molds() == 2, "replay");
    sword = Grant(28208, 9);
    Check(Forge(sword) == MorphResult.Rejected && Molds() == 2 && Items().Any(i => i.Instance == sword.Instance),
        "already owned, weapon retained");
    Check(Forge(sword, hero with { Job=1 }) == MorphResult.Rejected && Molds() == 2 &&
        Items().Any(i => i.Instance == sword.Instance), "cross-job account-bound duplicate retained");
    Sql($"DELETE FROM account_skin WHERE account_id={owner} AND skin_id=28208");
    Check(Forge(sword, hero with { Job=1 }) == MorphResult.Bag && Molds() == 1 &&
        Items().Any(i => i.Item == 490012391 && EquipmentEnhancementCn115.Read(i.State).Card == 28208),
        "cross-job physical product");
    var request = new byte[80];
    BinaryPrimitives.WriteInt16LittleEndian(request, Items().Single(i => i.Item == 490012391).Address.Slot);
    BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(7), Cn115Skins.RegisterAction);
    request[63] = 1;
    var use = inv.WeaponSkins.Use(hero, "fixture:use", request);
    Check(use.Response[0] == 1 && Own(28208) && Items().All(i => i.Item != 490012391),
        "existing account-bound product still registers via C507");
    Grant(10308836, 122);
    sword = Grant(28208, 9);
    Check(craft.CraftSelected(hero, sword, Cn115WeaponMorph.MoldKind.Basic, () => true) == MorphResult.Bag &&
        Items().Any(i => i.Item == 10308800) && Molds() == 1, "tradeable regular product");
    Grant(10308836, 122);
    sword = Grant(28208, 9);
    opts.ShopConsumableLastSlot = opts.ShopConsumableFirstSlot;
    Check(craft.CraftSelected(hero, sword, Cn115WeaponMorph.MoldKind.Basic, () => true) == MorphResult.Mail &&
        Items().Count(i => i.Item == 10308800) == 1 && Molds() == 1, "tradeable product mailed when bag is full");
    opts.ShopConsumableLastSlot = 120;
    Sql("DELETE FROM character_item WHERE item_id=490704427");
    opts.LocalPermanentItems = true;
    Grant(490714419, 121);
    sword = Grant(28208, 9);
    Check(Forge(sword) == MorphResult.Bag && Items().Any(i => i.Item == 490012391),
        "other premium mold still creates physical product");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}
