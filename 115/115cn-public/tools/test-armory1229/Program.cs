using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidDataException(name);
    Console.WriteLine("PASS " + name);
}

var temp = Directory.CreateTempSubdirectory("armory1229-");
var db = new SqliteConnectionFactory(Path.Combine(temp.FullName, "test.db"));
try
{
    new SqliteBootstrapStore(db).Migrate();
    using var connection = db.Open();
    using var command = connection.CreateCommand();
    command.CommandText = """
        INSERT INTO account(account_name,salt_hex,hash_hex,iterations,created_at) VALUES('fixture','','',1,'');
        INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at) VALUES(1,0,'test',X'74657374',0,0,'');
        WITH RECURSIVE rows(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM rows WHERE i<800)
        INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
        SELECT 1,'bag-'||i,100061187,0,i,zeroblob(212),zeroblob(48),zeroblob(32) FROM rows;
        INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES
        (1,'before',100061187,3,13,X'01',X'',X''),(1,'first',100061187,3,14,X'01',X'',X''),
        (1,'ordinary',123,3,16,X'01',X'',X''),(1,'last',100261130,3,18,X'01',X'',X''),
        (1,'after',100061187,3,19,X'01',X'',X'');
        """;
    command.ExecuteNonQuery();
    var store = new SqliteInventoryStore(db);
    Check(store.ArmoryHolyPartSet(1, 1) == 0, "未启封时套装为零");
    ArmoryItemRecord[] initial = [new(100, 1), new(110, 3)];
    Check(!store.InitializeArmory(2, 1, initial) && store.InitializeArmory(1, 1, initial), "归属校验和首次初始化");
    command.CommandText = "UPDATE character_armory_state SET holy_part_set = 16201; UPDATE character_armory_item SET quantity=2 WHERE item_id=110";
    command.ExecuteNonQuery();
    Check(store.InitializeArmory(1, 1, initial) && store.Armory(1, 1).Last().Quantity == 2, "重复初始化不覆盖已消费库存");
    Check(!store.InitializeArmory(2, 1, initial) && store.ArmoryEquipmentView(2, 1) is { Set: 0, Equipped.Count: 0 },
        "跨账号不能读取已启封角色的装备库");
    var view = store.ArmoryEquipmentView(1, 1);
    var worn = store.List(1, 1).Where(x => x.Address.Space == 3 && x.Address.Slot is >= 14 and <= 18)
        .Select(x => (x.Address, x.Item)).ToArray();
    Check(view.Set == 16201 && view.Equipped.OrderBy(x => x.Address.Slot).SequenceEqual(worn), "五槽查询与原全背包筛选结果相同");
    bool before;
    Task<bool> read;
    using (var tx = connection.BeginTransaction(deferred: false))
    {
        using var pending = connection.CreateCommand();
        pending.Transaction = tx;
        pending.CommandText = "UPDATE character_armory_state SET holy_part_set=0; DELETE FROM character_item WHERE space=3";
        pending.ExecuteNonQuery();
        read = Task.Run(() => store.InitializeArmory(1, 1, initial) &&
            store.ArmoryEquipmentView(1, 1) is { Set: 16201, Equipped.Count: 3 });
        before = read.Wait(TimeSpan.FromMilliseconds(1500));
        tx.Rollback();
    }
    Check(read.GetAwaiter().GetResult(), "持写锁测试后仍可用");
    Console.WriteLine("initialized while another writer holds lock: " + before);
    if (args.Length == 2)
    {
        using var source = await PvfContentSource.OpenAsync(args[0], args[1]);
        var live = new PvfGameContent(source);
        var armory = new Cn115EquipmentArmory(store, new(), live.GetPvfEquipmentArmory());
        var second = new PvfMichaelaEquipmentUpgradeCatalog(live.Source.ReadRaw);
        var first = new PvfDiregieEquipmentUpgradeCatalog(live.Source.ReadRaw);
        armory.ConfigureStages(second, first);
        var character = new CharacterRecord(1, 1, 0, "fixture", [], 0, 0, 115);
        var c = new GameConnectionState(1, 0, null!, new LogicalSessionStore().Attach("local")) { Cn115KeyMaterial = new byte[334] };
        byte[] wire = armory.Build(c, character);
        byte[] compressed = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2610, wire.AsSpan(16), false);
        using var zip = new ZLibStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        zip.CopyTo(plain);
        byte[] ext = new byte[84];
        BinaryPrimitives.WriteInt32LittleEndian(ext.AsSpan(60), 16201);
        BinaryPrimitives.WriteInt32LittleEndian(ext.AsSpan(64), 2);
        BinaryPrimitives.WriteInt32LittleEndian(ext.AsSpan(80), 2);
        byte[] expected = EquipmentArmoryCn115.Build([new(100,1),new(110,2)],ext);
        Check(wire[0]==0 && BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(1))==2610 && wire[15]==1 && plain.ToArray().SequenceEqual(expected),
            "整包 N2610 与预期逐字节一致：五槽阶段、空槽、非防具、包内和边界隔离");
        for (int i = 0; i < 3; i++) armory.Build(c, character);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 50; i++) armory.Build(c, character);
        timer.Stop();
        Console.WriteLine($"N2610 x50: {timer.Elapsed.TotalMilliseconds:F1} ms, {(GC.GetAllocatedBytesForCurrentThread()-start)/50} bytes/op");
    }
    Check(before, "已初始化装备库不再申请第二把 SQLite 写锁");
    command.CommandText = "DELETE FROM character_item WHERE space=3";
    command.ExecuteNonQuery();
    Check(store.ArmoryEquipmentView(1, 1) is { Set: 16201, Equipped.Count: 0 }, "脱下全部防具仍保留启封记录");
    command.CommandText = """
        INSERT INTO character(account_id,slot,name,name_bytes,job,growth,created_at) VALUES(1,1,'test2',X'7465737432',0,0,'');
        """;
    command.ExecuteNonQuery();
    var started = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => store.InitializeArmory(1, 2, initial))));
    Check(started.All(ok => ok) && store.Armory(1, 2).SequenceEqual(initial), "并发首次初始化仅播种一次");
}
finally
{
    db.ClearPool();
    temp.Delete(true);
}
