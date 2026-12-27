using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using FreshRoot;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
}

var root = Directory.CreateTempSubdirectory("repair-");
try
{
    var cfg = new AppConfig();
    cfg.Database.Port = 0; // force isolated file storage
    var log = new FileLog(root.FullName);
    var item = EquipmentCatalog.Repair.First(x => x.Value[2] > 1 &&
        RepairCatalog.Cost(x.Key, 0, 0, false) is > 0 and < 1000000).Key;
    var max = RepairCatalog.MaxDurability(item);
    var cost = RepairCatalog.Cost(item, 0, 0, false);
    var json = JsonSerializer.Serialize(new {
        gold = 1000000,
        inventory = new int[][] { [9, item, 1], [3, item, 1], [65, 10162253, 2], [66, 10093456, 1], [67, 3037, 10] },
        equipment = new int[][] { [11, item] },
        durability = new Dictionary<int,int> { [9] = 0, [65547] = 0 }
    });
    var row = new CharRow(1, "test", 0, "test", 50, 0, json);
    string path = Directory.CreateDirectory(Path.Combine(root.FullName, "state")).FullName;
    File.WriteAllText(Path.Combine(path, "store.json"), JsonSerializer.Serialize(new { Characters = new[] { row } }));
    var store = new CharStore(cfg, log, root.FullName);
    Check(!store.PostgresUp, "test requires file storage");
    var server = new GameServer(cfg, store, log);
    var s = new GameSession { Authed = true, Account = "test", Selected = row, Phase = "Town" };
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var players = (ConcurrentDictionary<int,GameSession>)typeof(GameServer).GetField("_online", flags)!.GetValue(server)!;
    players[1] = s;
    var handler = typeof(GameServer).GetMethod("HandleRepairAsync", flags)!;
    async Task Repair(byte list, ushort slot, ushort tool, bool success, byte quick = 0)
    {
        var before = store.FindCharacter(1)!;
        using var stream = new MemoryStream();
        byte[] body = [list, (byte)slot, (byte)(slot >> 8), (byte)tool, (byte)(tool >> 8), 0, 0, quick];
        await (Task)handler.Invoke(server, [stream, s, body])!;
        var after = store.FindCharacter(1)!;
        Check(after.StateJson == s.Selected!.StateJson, "session and store must match");
        Check((before.StateJson != after.StateJson) == success, $"unexpected change {slot}/{tool}");
        Check((stream.Length > 0) == success, $"unexpected response {slot}/{tool}");
    }

    await Repair(0, 9, 67, false);
    await Repair(0, 9, 65, false, 1);
    await Repair(0, ushort.MaxValue, 65, false);
    await Repair(0, 9, 66, false);
    await Repair(0, 9, 65, true);
    Check(CharStore.GetDurability(s.Selected)[9] == max, "bag durability");
    Check(CharStore.GetInventory(s.Selected!).Single(i => i.Slot == 65).Count == 1, "one coupon");
    await Repair(0, 9, 65, false);
    s.Phase = "Dungeon";
    s.DungeonId = 3999;
    await Repair(3, 12, 66, false);
    s.DungeonId = 4000;
    await Repair(3, 12, 66, true);
    Check(CharStore.GetDurability(s.Selected)[65547] == max, "worn durability");
    Check(CharStore.GetInventory(s.Selected!).All(i => i.Slot != 66), "last voucher");
    Check(CharStore.GetGold(s.Selected!) == 1000000, "free repair");

    s.Phase = "Town";
    s.Selected = store.SetDurability("test", 1, 9, 0);
    s.Selected = store.SetGold("test", 1, 0);
    await Repair(0, 9, ushort.MaxValue, false);
    s.Selected = store.SetGold("test", 1, 1000000);
    await Repair(0, 9, ushort.MaxValue, true);
    Check(CharStore.GetGold(s.Selected!) == 1000000 - cost, "exact price");
    Check(CharStore.GetDurability(s.Selected)[9] == max, "paid repair");
    s.Selected = store.SetDurability("test", 1, 3, 0);
    s.Selected = store.SetDurability("test", 1, 65547, 0);
    s.Selected = store.SetGold("test", 1, (int)(2 * cost - 1));
    await Repair(0, ushort.MaxValue, ushort.MaxValue, false);
    s.Selected = store.SetGold("test", 1, (int)(2 * cost));
    await Repair(0, ushort.MaxValue, ushort.MaxValue, true);
    var saved = new CharStore(cfg, log, root.FullName).FindCharacter(1)!;
    var durability = CharStore.GetDurability(saved);
    Check(durability[3] == max && durability[65547] == max && CharStore.GetGold(saved) == 0,
        "repair-all persists both items and exact payment");
    Console.WriteLine("Manual repair checks passed");
}
finally
{
    root.Delete(true);
}
