#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;
using DNF115CN.Game.SpecialDungeons;
using static DNF115CN.Game.Protocol.PvfAzureMainCatalog;

namespace DNF115CN.Game.Protocol;

// The timed, paid solo lifecycle is shared. Content, admission, reward tables, scene identity,
// counters and notifications remain distinct. A client-supplied mode never selects a store key.
public interface ITimedSoloCatalog
{
    string StorageKey { get; }
    uint StartContent { get; }
    byte PartyMode { get; }
    int ChannelType { get; }
    int Dungeon { get; }
    int CounterDungeon { get; }
    int MinimumLevel { get; }
    int Fatigue { get; }
    int TimeLimitSeconds { get; }
    int StartSeconds { get; }
    int WeeklyEntries { get; }
    int WeeklyRewards { get; }
    int SoloCoins { get; }
    int Boss { get; }
    int DisconnectSeconds { get; }
    PvfLegionCatalog.Area Recruiting { get; }
    PvfLegionCatalog.Area Waiting { get; }
    Maze[] Mazes { get; }
    Kraken[] Krakens { get; }
    string RulesHash { get; }
    Maze SelectMaze(Random random);
}

public sealed class PvfLibraryExpedition : ITimedSoloCatalog
{
    public const string RulesPath = "contents/2026/grandconstellationturtlelibrary/etc/grandconstellationturtlelibrary.ctp";
    public const string ScenePath = "contents/2026/grandconstellationturtlelibrary/dungeon/grandconstellationturtlelibrary.dgn";
    public const uint ContentId = 35;
    public const byte Party = 41;
    public const int Channel = 116;
    public const ushort Unlock = 22949;
    public const string Key = "grand-turtle-library";
    public string StorageKey => Key;
    public uint StartContent => ContentId;
    public byte PartyMode => Party;
    public int ChannelType => Channel;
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
    public PvfLegionCatalog.Area Recruiting { get; }
    public PvfLegionCatalog.Area Waiting { get; }
    public Maze[] Mazes { get; }
    public Kraken[] Krakens => Array.Empty<Kraken>();
    public string RulesHash { get; }
    public uint MinimumFame { get; }
    public int BossSeconds { get; }
    private readonly QuestAdventureProfile scene;
    private readonly Lazy<PvfAzureMainRewards> rewards;
    public PvfAzureMainRewards Rewards() => rewards.Value;
    public Maze SelectMaze(Random random) => Mazes.Single();
    public QuestAdventureProfile Scene(int maze) => maze == Mazes.Single().Index ? scene : throw Invalid("maze");
    private static InvalidDataException Invalid(string reason) => new("Library expedition: " + reason);

    public PvfLibraryExpedition(PvfGameContent live, PvfAdventureEnvelope envelope)
    {
        var data = live.Source.ReadRaw(RulesPath);
        var ctp = new PvfCtpTable(data);
        int[] Values(string key, int length)
        {
            var rows = ctp.Records.Where(r => r.Parent < 0 && r.Key.Trim('[', ']') == key).ToArray();
            if (rows.Length != 1 || rows[0].Values.Length != length) throw Invalid(key);
            return rows[0].Values.Select(v => v.Number is double n && n >= int.MinValue && n <= int.MaxValue && n == Math.Truncate(n)
                ? (int)n : throw Invalid(key + " is not an integer")).ToArray();
        }
        int Positive(string key) => Values(key, 1)[0] is > 0 and var number ? number : throw Invalid(key);
        PvfLegionCatalog.Area Area(string key)
        {
            var a = Values(key, 4);
            if (a[0] != 240 || a.Any(n => n < 0 || n > ushort.MaxValue)) throw Invalid(key);
            return new(a[0], a[1], a[2], a[3]);
        }
        CounterDungeon = Positive("incount dungeon index");
        Dungeon = live.Documents.Index("dungeon").Single(kv => kv.Value.Equals(ScenePath, StringComparison.OrdinalIgnoreCase)).Key;
        var dgn = live.Source.Read(ScenePath);
        MinimumLevel = PvfSpecialFields.Integer(dgn, "minimum required level");
        Fatigue = Positive("need fatigue");
        WeeklyEntries = Positive("weekly max dungeon incount");
        WeeklyRewards = Positive("weekly max reward count");
        TimeLimitSeconds = Positive("dungeon clear limit time");
        BossSeconds = Positive("boss limit time");
        StartSeconds = Positive("start time");
        DisconnectSeconds = Positive("disconnect wait time");
        SoloCoins = Positive("coin limit");
        Boss = Positive("last boss monster index");
        Recruiting = Area("recruiting area"); Waiting = Area("party waiting area");
        var channels = live.GetPvfSpecialChannels();
        if (CounterDungeon != Dungeon || Dungeon != 100005013 || Boss != 109013922 || MinimumLevel != 115 ||
            !channels.Entries.TryGetValue(Channel, out var entry) || entry.UnlockQuest != Unlock || entry.MinimumLevel != MinimumLevel ||
            !channels.ChannelMinimumFame.TryGetValue(Channel, out uint fame) || fame != 91582 ||
            Recruiting.Index != 1 || Waiting.Index != 2 || StartSeconds != 3 || Fatigue != 30 || SoloCoins != 5 ||
            WeeklyEntries != 1 || WeeklyRewards != 2 || Values("daily max dungeon incount", 1)[0] != -1 ||
            Positive("member limit for client") != 4 || TimeLimitSeconds != 3600 || BossSeconds != 180 || DisconnectSeconds != 300)
            throw Invalid("inconsistent admission rules");
        MinimumFame = fame;
        // [SERVER_POLICY] Use the authored solo path and its actual map actors. No fabricated branch
        // encounters or random-gate bonuses; the final boss is required, never the entrance alone.
        var builder = new PvfAdventureBuilder(live, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
        scene = builder.BuildLegacyRaid(Dungeon, 0, 0, envelope).Profile with {
            DisableCardReward = true, NoClearGold = true, DisableDrop = true, DisableExperience = true,
            NoFatigue = true, HuntMonster = checked((uint)Boss)
        };
        var cells = scene.Rooms.Select(r => new Cell(r.Map.MapId == scene.ClearMap ? "boss" : "map",
            new Position(r.Map.Prefix[0], r.Map.Prefix[1]), checked((int)r.Map.MapId))).ToArray();
        if (scene.Id != Dungeon || scene.Quest != 0 || cells.Length != 19 || cells[0].Position != new Position(0,3) ||
            cells.Single(t => t.Kind == "boss").Position != new Position(6,3) || scene.ClearMap != 100009928 ||
            !scene.Rooms.Single(r => r.Map.MapId == scene.ClearMap).Map.Records.Any(m => m.Length >= 14 &&
                m[13] == 3 && BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(8)) == Boss)) throw Invalid("terminal actor");
        Mazes = [new Maze(0, 1, cells[0].Position, new Position(6,3), cells)];
        RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            Key, data = Convert.ToHexString(SHA256.HashData(data)), Dungeon, MinimumLevel, MinimumFame, Unlock, Party, ContentId,
            tokens = dgn.Select(t => new { t.Kind, t.Bits, t.Text }).ToArray()
        })));
        rewards = new Lazy<PvfAzureMainRewards>(() => new PvfAzureMainRewards(live.Source.Read,
            id => live.Items.FindEquipment(checked((int)id)), ScenePath));
    }
}
