#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using static DNF115CN.Game.Protocol.PvfAzureMainCatalog;

namespace DNF115CN.Game.Protocol;

// One immutable catalog per authored dungeon. A reconnect resolves the paid run, not today's rotation.
public sealed class PvfNightmareRotation : ITimedSoloCatalog
{
    public const ushort UnlockQuest = 22600;
    public bool Challenge { get; }
    public int Slot { get; }
    public string StorageKey => (Challenge ? "nightmare-challenge-" : "nightmare-normal-") + Dungeon.ToString(CultureInfo.InvariantCulture);
    public uint StartContent => Challenge ? 32u : 31u;
    public byte PartyMode => Challenge ? (byte)36 : (byte)35;
    public int ChannelType => Challenge ? 109 : 108;
    public int Dungeon { get; }
    public int CounterDungeon { get; }
    public int MinimumLevel { get; }
    public int Fatigue { get; }
    public int TimeLimitSeconds { get; }
    public int StartSeconds { get; }
    public int WeeklyEntries { get; }
    public int WeeklyRewards { get; }
    public int SoloCoins { get; }
    public int Boss { get; }
    public int DisconnectSeconds { get; }
    public int Capacity { get; }
    public uint MinimumFame { get; }
    public PvfLegionCatalog.Area Recruiting { get; }
    public PvfLegionCatalog.Area Waiting { get; }
    public Maze[] Mazes { get; }
    public Kraken[] Krakens => Array.Empty<Kraken>();
    public string RulesHash { get; }
    private readonly QuestAdventureProfile scene;
    private readonly DateTime anchor;
    private readonly (uint item, int weight)[][] pools;
    public Maze SelectMaze(Random random) => Mazes.Single();
    public QuestAdventureProfile Scene(int maze) => maze == 0 ? scene : throw Bad("maze");
    private static InvalidDataException Bad(string why) => new("Nightmare: " + why);

    // [SERVER_POLICY] The pinned service uses UTC+8, 06:00. The PVF epoch is a rotation anchor, not an expiry.
    public (int Slot, string Period) Rotation(DateTimeOffset now)
    {
        var local = now.ToOffset(TimeSpan.FromHours(8)).DateTime;
        int cycles;
        DateTime boundary;
        if (Challenge)
        {
            cycles = (local.Year - anchor.Year) * 12 + local.Month - anchor.Month;
            if (local < anchor.AddMonths(cycles)) cycles--;
            boundary = anchor.AddMonths(cycles);
        }
        else
        {
            cycles = checked((int)Math.Floor((local - anchor).TotalDays / 7));
            boundary = anchor.AddDays(7L * cycles);
        }
        return (((cycles % 2) + 2) % 2, boundary.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
    public bool Active(DateTimeOffset now) => Rotation(now).Slot == Slot;
    public string Period(DateTimeOffset now) => Active(now) ? Rotation(now).Period : throw Bad("inactive slot");

    // A single real roll per selected table. Neither ranking nor disconnection rewards belong to this path.
    public PvfContentRewardRecipe.Selection[] Roll(Random random) => pools.Select(rows =>
    {
        long ticket = random.NextInt64(rows.Sum(x => (long)x.weight));
        return new PvfContentRewardRecipe.Selection(rows.First(x => (ticket -= x.weight) < 0).item, 1u, null);
    }).ToArray();

    public PvfNightmareRotation(PvfGameContent live, PvfAdventureEnvelope envelope, bool challenge, int slot)
    {
        if (slot is not (0 or 1)) throw Bad("slot");
        Challenge = challenge; Slot = slot;
        var data = live.Source.ReadRaw("contents/2025/unshacklednightmare/etc/" + (challenge ? "challenge.ctp" : "normal.ctp"));
        var ctp = new PvfCtpTable(data);
        PvfCtpTable.Value[] Values(string key, int count)
        {
            var rows = ctp.Records.Where(x => x.Parent < 0 && x.Key == "[" + key + "]").ToArray();
            if (rows.Length != 1 || rows[0].Values.Length != count) throw Bad(key);
            return rows[0].Values;
        }
        int[] Numbers(string key, int count) => Values(key, count).Select(v => v.Number is double n &&
            n >= int.MinValue && n <= int.MaxValue && n == Math.Truncate(n) ? (int)n : throw Bad(key)).ToArray();
        int N(string key) => Numbers(key, 1)[0];
        PvfLegionCatalog.Area Area(string key)
        {
            var v = Numbers(key, 4);
            if (v.Any(z => z is < 0 or > ushort.MaxValue)) throw Bad(key);
            return new(v[0], v[1], v[2], v[3]);
        }
        anchor = DateTime.ParseExact(Values("rotation start time",1)[0].Text ?? throw Bad("rotation"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        int[] ids = Numbers(challenge ? "monthly dungeon info" : "weekly dungeon info", 2);
        var slots = Numbers("dungeon slot info list", 6);
        Dungeon = ids[slot]; Boss = slots[slot * 3 + 2]; CounterDungeon = N("incount dungeon index");
        if (ids[0] != CounterDungeon || ids[0] != (challenge ? 100004530 : 100004520) || ids[1] != ids[0] + 1 ||
            ids[0] != slots[0] || ids[1] != slots[3] || Boss != 109018231 + slot || anchor != new DateTime(2025,5,1,6,0,0)) throw Bad("rotation or dungeon");
        var path = live.Documents.Index("dungeon")[Dungeon];
        if (!path.StartsWith("contents/2025/unshacklednightmare/dungeon/", StringComparison.OrdinalIgnoreCase)) throw Bad("map family");
        var dgn = live.Source.Read(path);
        MinimumLevel = PvfSpecialFields.Integer(dgn, "minimum required level");
        Capacity = N("member limit for client");
        Fatigue = N("need fatigue"); TimeLimitSeconds = N("dungeon clear limit time");
        StartSeconds = N("start time"); DisconnectSeconds = N("disconnect wait time");
        Recruiting = Area("recruiting area"); Waiting = Area("party waiting area");
        // No weekly counter is authored for challenge. Only its first monthly clear issues an item.
        WeeklyEntries = challenge ? 0 : N("weekly max dungeon incount");
        WeeklyRewards = challenge ? 0 : N("weekly max reward count");
        // No solo coin allowance is declared for normal; challenge explicitly declares zero.
        SoloCoins = challenge ? PvfSpecialFields.Integer(dgn,"coin limit") : 0;
        var channels = live.GetPvfSpecialChannels();
        if (N("need quest party join") != UnlockQuest || Capacity != (challenge ? 1 : 4) || PvfSpecialFields.Integer(dgn, "limit party count") != Capacity ||
            N("recommand level for client") != MinimumLevel || MinimumLevel != 115 || DisconnectSeconds != 300 || StartSeconds != 3 ||
            Waiting.Town != (challenge ? 221 : 220) || Waiting.Index != 1 || Recruiting != Waiting || SoloCoins != 0 ||
            !channels.Entries.TryGetValue(ChannelType,out var gate) || gate.MinimumLevel != MinimumLevel || gate.UnlockQuest != null ||
            !channels.ChannelMinimumFame.TryGetValue(ChannelType, out var fame) || fame != 71179 ||
            TimeLimitSeconds != (challenge ? 3600 : 600) || Fatigue != (challenge ? 0 : 30) ||
            (!challenge && (WeeklyEntries != 1 || WeeklyRewards != 2))) throw Bad("admission");
        MinimumFame = fame;
        var builder = new PvfAdventureBuilder(live, new PvfAdventureTemplates(envelope,envelope,new Dictionary<string,int[]>()));
        scene = builder.BuildLegacyRaid(Dungeon,0,0,envelope).Profile with {
            HuntMonster = checked((uint)Boss), DisableCardReward = true, NoClearGold = true, DisableDrop = true,
            DisableExperience = true, NoFatigue = true };
        var cells = scene.Rooms.Select(r => new Cell(r.Map.MapId == scene.ClearMap ? "boss" : "map",
            new Position(r.Map.Prefix[0],r.Map.Prefix[1]), checked((int)r.Map.MapId))).ToArray();
        var terminal = scene.Rooms.Single(r => r.Map.MapId == scene.ClearMap);
        if (scene.Id != Dungeon || scene.Quest != 0 || cells[0].Position != new Position(0,0) ||
            cells.Single(r => r.Kind == "boss").Position != new Position(1,0) || (scene.Rooms[0].Doors & 1) == 0 || (terminal.Doors & 4) == 0 ||
            !terminal.Map.Records.Any(m => m.Length >= 14 && m[13] == 3 && BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(8)) == Boss)) throw Bad("terminal");
        Mazes = [new Maze(0,1,cells[0].Position,new Position(1,0),cells)];
        var lists = PvfSpecialFields.Blocks(dgn,"difficulty dropitem group list").SelectMany(t=>PvfSpecialFields.Blocks(t,"group info"))
            .Select(t=>PvfSpecialFields.Integers(t,"normal group index")).ToArray();
        int[] expected = challenge ? [1,21353] : [2,21251,3,1,21352];
        if (lists.Length==0 || lists.Any(list => !list.SequenceEqual(expected))) throw Bad("source groups");
        var table = PvfSpecialFields.Blocks(live.Source.Read("etc/dungeondroptablebygroup.etc"),"table").ToLookup(t=>PvfSpecialFields.Integer(t,"group"));
        (uint item,int weight)[] Pool(int key, bool gear)
        {
            var sections=table[key].Select(t=>PvfSpecialFields.Integers(t,gear?"smart drop item":"drop item")).Where(v=>v.Length!=0).ToArray();
            if(sections.Length==0 || sections[0].Length%2!=0 || sections.Skip(1).Any(v=>!v.SequenceEqual(sections[0]))) throw Bad("ambiguous pool");
            return sections[0].Chunk(2).Select(row=>{
                if(row[0]<=0 || row[1]<=0 || (gear ? live.Items.FindEquipment(row[0])==null : live.Items.FindStackable((uint)row[0])==null))throw Bad("award row");
                return ((uint)row[0],row[1]);
            }).ToArray();
        }
        pools = challenge ? [Pool(21353,false)] : [Pool(21251,true),Pool(21352,false)];
        if (challenge && (pools[0].Length!=1 || pools[0][0].item!=10408166)) throw Bad("challenge prize");
        RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            StorageKey, content=Convert.ToHexString(SHA256.HashData(data)), dungeon=live.Source.ScriptSha256(path), MinimumFame,
            Dungeon, Boss, Slot, StartContent, PartyMode, ChannelType, pools=pools.Select(p=>p.Select(r=>new {r.item,r.weight}))
        })));
    }
}
