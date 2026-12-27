using FreshRoot;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static System.BitConverter;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var channels = Path.GetFullPath(args.FirstOrDefault() ?? "channel_info.etc");
if (!File.Exists(channels)) throw new FileNotFoundException("Pass the path of channel_info.etc", channels);
var original = Environment.CurrentDirectory;
var temp = Directory.CreateTempSubdirectory("WeaponEntry-");
try
{
    Environment.CurrentDirectory = temp.FullName;
    Directory.CreateDirectory("state");
    var cases = new (int Id, int Job, byte Grow, uint Main, uint Off)[]
    {
        (1, 0, 0, CharStore.StarterWeaponForJob(0), 0),
        (513, 11, 52, 101040202, 101040195),
        (514, 11, 53, CharStore.StarterWeaponForJob(11), 0),
        (515, 11, 52, 0, 0),
    };
    var chars = cases.Select(c =>
    {
        var state = JsonNode.Parse(CharStore.NewState(c.Job, 100, c.Grow));
        state["tutorial_finished"] = true;
        state["exp"] = CharStore.TotalExpForLevel(100);
        var equipment = new List<uint[]> { new uint[] { 12, 14400 } };
        if (c.Main != 0)
        {
            equipment.Add([11, c.Main]);
            state["durability"] = new JsonObject { ["65547"] = 39 };
        }
        if (c.Off != 0) equipment.Add([CharStore.OffHandSlot, c.Off]);
        state["equipment"] = JsonSerializer.SerializeToNode(equipment);
        return new CharRow(c.Id, $"entry{c.Id}", 0, $"hero{c.Id}", 100, c.Job, state.ToJsonString());
    }).ToArray();
    File.WriteAllText("state/store.json", JsonSerializer.Serialize(new { Characters = chars }));
    var cfg = new AppConfig();
    cfg.Database.Host = "127.0.0.1";
    cfg.Database.Port = 1;
    var log = new FileLog(temp.FullName);
    var db = new CharStore(cfg, log, temp.FullName);
    if (db.PostgresUp) throw new Exception("Expected isolated JSON store");
    var server = new GameServer(cfg, db, log, table: ChannelTable.Load(channels, log));
    var dispatch = typeof(GameServer).GetMethod("DispatchAsync", BindingFlags.NonPublic | BindingFlags.Instance);
    var failures = new List<string>();
    foreach (var c in cases)
    {
        var row = db.FindCharacter(c.Id) ?? throw new Exception("Missing fixture");
        using var stream = new MemoryStream();
        var session = new GameSession { Account = row.AccountId, Authed = true, Roster = [row],
            GamePort = 20012, Stream = stream };
        await (Task)dispatch.Invoke(server, [stream, session, "fixture", (ushort)4, new byte[2]]);
        stream.Position = 0;
        var packets = new List<(ushort Op, byte[] Body)>();
        while (stream.Position < stream.Length)
        {
            var frame = await Wire.ReadServerFrameAsync(stream, CancellationToken.None);
            if (frame[0] == 0) packets.Add((ToUInt16(frame, 1), frame[16..]));
        }
        void Check(bool ok, string msg) { if (!ok) failures.Add($"hero {c.Id} {msg}"); }
        var summary = packets.FindIndex(p => p.Op == 2 && p.Body[0] == 0);
        var details = packets.FindIndex(p => p.Op == 2 && p.Body[0] == 1);
        var complete = packets.FindIndex(p => p.Op == 124);
        var worn = packets.FindIndex(p => p.Op == 13 && p.Body[0] == 3);
        var area = packets.FindIndex(p => p.Op == 23);
        var town = packets.FindIndex(area + 1, p => p.Op == 2 && p.Body[0] == 1);
        if (!(summary >= 0 && summary < details && details < complete && complete < area &&
              worn >= 0 && worn < area && area < town))
            throw new Exception($"Unexpected selection sequence {summary}/{details}/{complete}/{worn}/{area}/{town}");
        var look = packets[summary].Body;
        var lookWeapon = ToUInt32(look, 157 + ToInt32(look, 147) + 12 * 25 + 1);
        Check(lookWeapon == (c.Main == 0 ? uint.MaxValue : c.Main), "appearance weapon");
        // Fixtures have no seals, sockets or emblems, so the Mode1 equipment rows are fixed width.
        foreach (var index in new[] { details, town })
        {
            var b = packets[index].Body;
            var slots = Enumerable.Range(0, b[133]).ToDictionary(i => (int)b[134 + 115 * i], i => 134 + 115 * i);
            uint Item(int slot) => slots.TryGetValue(slot, out int start) ? ToUInt32(b, start + 1) : 0;
            var stage = index == details ? "select" : "town";
            Console.WriteLine($"CHECK id={c.Id} stage={stage} rows={b[133]} main={Item(12)} off={Item(24)}");
            Check(ToUInt16(b, 26) == c.Id, stage + " character id");
            Check(Item(12) == c.Main && Item(24) == c.Off && Item(15) == 14400, stage + " equipment");
            if (c.Main == 101040202)
                Check(slots.ContainsKey(12) && ToUInt16(b, slots[12] + 10) == 39, stage + " durability");
        }
        var snapshot = packets[worn].Body;
        var first = ToUInt16(snapshot, 3);
        Check(c.Main == 0 ? first == 15 : first == 12 && ToUInt32(snapshot, 5) == c.Main, "worn snapshot");
        Check(CharStore.GetEquipment(db.FindCharacter(c.Id)).FirstOrDefault(i => i.EquipSlot == 11).ItemId == c.Main,
            "persisted weapon");
    }
    if (failures.Count > 0) throw new Exception(string.Join(", ", failures));
    Console.WriteLine("PASS first character entry, all " + cases.Length + " cases");
}
finally
{
    Environment.CurrentDirectory = original;
    temp.Delete(recursive: true);
}
