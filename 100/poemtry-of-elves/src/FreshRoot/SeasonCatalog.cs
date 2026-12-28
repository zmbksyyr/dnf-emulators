using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// CN V34 Script.pvf. Per-maze coordinates are intentional: the same map is
// placed at different positions on different floors of the courtyard.
public static class SeasonCatalog
{
    public const uint Destiny = 400001963;
    public sealed record Offer(int Item, int Currency, int Cost, string Period, int Limit, int Stack, uint Shop, uint Npc)
    {
        public string Key => (Period switch { "weekly" => "w/", "daily" => "d/", _ => "all/" }) + "shop/" + Item;
        public ushort Activity => Shop switch { 400000232 => 4182, 100000330 => 2552, _ => 4171 };
    }
    public sealed record Room(uint Id, byte X, byte Y, uint[][] Enemies);
    public sealed record Dungeon(uint Id, byte Maze, uint First, uint Boss, Room[] Rooms, int Min, byte Level, int Timeout, int Fatigue, string Grid, int Width)
    {
        public Room At(uint id) => Rooms.FirstOrDefault(r => r.Id == id);
        public Room Move(Room from, int x, int y)
        {
            if (from == null) return null;
            int bit = (x - from.X, y - from.Y) switch { (1, 0) => 1, (0, -1) => 2, (-1, 0) => 4, (0, 1) => 8, _ => 0 };
            int ix = from.Y * Width + from.X;
            if (ix >= Grid.Length || ((Grid[ix] - 'A') & bit) == 0) return null;
            return Rooms.FirstOrDefault(r => r.X == x && r.Y == y);
        }
        public ushort Activity => Id switch
        {
            Destiny => 4171,
            400002062 or 400002063 => Festival.Road,
            >=100000734 and <=100000739 => Festival.Other,
            >= 500000002 and <= 500000021 => 4188,
            >= 400002101 and <= 400002104 => 2107,
            100002511 or 100002512 => 0,
            _ => 2552
        };
        public int Floor => Id is >= 400000897 and <= 400000916 ? (int)Id - 400000896 : 0;
        public bool NoCards => Floor != 0 || Activity is 4188 or 4171 or 2107 or Festival.Road or Festival.Other;
    }
    public sealed record Node(int Kind, int Count, int[] Next);
    public sealed record Phase(int[] Normal, int[] Named, int[] Boss, int[] MapPhaseList);
    public sealed record Catalog(Dungeon[] Dungeons, Offer[] Shop, int[][] Forest, int[][] Tree, int[][] Milestones,
        int[] Gems, Dictionary<string, int> Recipes, Dictionary<int, int> Buffs, Dictionary<int, int[]> Research, HashSet<long> Materials,
        Dictionary<int, int[][]> Waves, Phase[] Phases, Dictionary<int, Node>[] Grids,
        int DefenseTries, int DefenseResearch, int[] DefenseStages);
    public static readonly Catalog Data = Load();
    public static readonly HashSet<long> Materials = Data.Materials;
    private static readonly Dictionary<(uint, int), Dungeon> Index = Data.Dungeons.ToDictionary(d => (d.Id, (int)d.Maze));
    private static Catalog Load()
    {
        using var stream = typeof(SeasonCatalog).Assembly.GetManifestResourceStream("FreshRoot.season-events.json");
        return JsonSerializer.Deserialize<Catalog>(stream);
    }
    // V34 maze chance rate, in millionths. Roll once per entry.
    public static int WatcherMaze(int roll) => roll switch
    {
        < 0 or >= 1000000 => throw new ArgumentOutOfRangeException(nameof(roll)),
        < 303704 => 0, < 607408 => 1, < 911111 => 2, _ => 3
    };
    public static Dungeon Find(uint id, int maze = 0) => Index.GetValueOrDefault((id, maze));
    public static bool Purchased(long item) => FestivalShop.Offers.Any(o=>o.Item==item) || Data.Shop.Any(o => o.Item == item) || BladeSongShopCatalog.FindOffer(item) != null;
    // Saturday and Sunday 08:00-23:09 plus each following midnight.
    public static bool DarkHunt(DateTimeOffset now)
    {
        var cn = now.ToOffset(TimeSpan.FromHours(8));
        return cn.Minute < 10 && (cn.Hour >= 8 && cn.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
            || cn.Hour == 0 && cn.DayOfWeek is DayOfWeek.Sunday or DayOfWeek.Monday);
    }
    public static bool ProofQuest(uint id) => id is 12483 or 8886 or 12213 or 12214 or 12216 or 12217 or >= 12443 and <= 12445 or >= 12450 and <= 12461;
    public static uint ClearQuest(uint dungeon, uint map)
    {
        if (dungeon == 100002576 && map == 100003512) return 12483;
        if (dungeon == 100000286) return map switch { 100000980 => 12213u, 100000987 => 12214u, _ => 0u };
        if (dungeon == 100000287 && map == 100000995) return 12216;
        if (dungeon == Destiny) return 8886;
        if (BladeSongDungeons.Find(dungeon) is not { } blade || !BladeSongDungeons.IsBossRoom(dungeon,map)) return 0;
        if (blade.Kind == "activity") return (uint)(12443 + blade.Area);
        return dungeon switch { 100002458 => 12450, >= 100002459 and <= 100002468 => dungeon - 100002459 + 12452, _ => 0 };
    }
}

public static partial class Packets
{
    public static bool SeasonRecommended(CharRow row, uint id)
    {
        if (row == null || id == 0 || IsTrainingRoom(id) || TutorialCatalog.IsTutorial(id)) return false;
        if (BladeSongDungeons.Find(id) is { } blade)
            return blade.Kind == "activity" && BladeSongCatalog.RecommendLevelByStage.Any(s => s.Stage == blade.Stage && row.Level >= s.MinLevel && row.Level <= s.MaxLevel);
        if (IsStorm(id) || id is 100000177 or 100000151 or 100002511 or 100002512 or >= 400002101 and <= 400002104 or 9650 or 100000285) return row.Level >= 96;
        return DungeonBasisLevel.TryGetValue(id, out int level) && level > 0 && Math.Abs(row.Level - Math.Min(level, 100)) <= 10;
    }
}

public sealed partial class SeasonRun
{
    public readonly SeasonCatalog.Dungeon Dungeon;
    public SeasonCatalog.Room Current;
    public DateTimeOffset Started;
    public (ushort, uint, byte, byte, byte, byte)[] Monsters = [];
    public int Phase, Node, Points, CompletedBoss;
    public bool InNode;
    private ushort _actor = 402;
    private readonly uint _visitor;
    internal static uint Visitor(uint dungeon, int ring, int roll, bool prionBoosted = false, bool prionPerfect = false)
    {
        // One roll per admission. Re-entering a cleared room never rerolls a visitor.
        if (dungeon == 100002511)
        {
            // 完美的普利昂追击药水：本次进入 100% 出现普利昂。
            if (prionPerfect) return 109013261;
            int bonus = ring == 21 ? 30000 : 0;
            // 普利昂追击药水：普利昂(109013261)出现率 15% -> 30%（+150000），不改变 Sponger 区间宽度。
            int prion = prionBoosted ? 150000 : 0;
            int prionEnd = 150000 + bonus + prion;
            if (roll < prionEnd) return 109013261;
            if (roll < prionEnd + 5500 + bonus) return 109013271;
        }
        if (dungeon == 100002512)
        {
            int bonus = ring == 31 ? 15000 : 0;
            int span = 10500 + bonus;
            if (roll < 5 * span) return 109013265u + (uint)(roll / span);
            if (roll < 5 * span + 5500 + bonus) return 109013271;
        }
        return 0;
    }
    public SeasonRun(SeasonCatalog.Dungeon dungeon, int ring = 0, bool prionBoosted = false, bool prionPerfect = false)
    {
        Dungeon = dungeon;
        _visitor = Visitor(dungeon.Id, ring, Random.Shared.Next(1000000), prionBoosted, prionPerfect);
        Enter(dungeon.At(dungeon.First));
    }
    public void Enter(SeasonCatalog.Room next)
    {
        Current = next;
        Monsters = Dungeon.Id == SeasonCatalog.Destiny ? [] : next.Enemies.Select((e, i) =>
            ((ushort)(402 + i), e[0], Dungeon.Level, (byte)e[1], (byte)0, (byte)255)).ToArray();
        if (_visitor != 0 && next.Id == Dungeon.Boss)
            Monsters = [.. Monsters, ((ushort)(402 + Monsters.Length), _visitor, Dungeon.Level, 1, 0, 255)];
    }
    public bool Expired(DateTimeOffset now) => Dungeon.Timeout > 0 && Started != default && (now - Started).TotalSeconds > Dungeon.Timeout;
    public bool Select(int id)
    {
        if (Dungeon.Id != SeasonCatalog.Destiny || InNode || Phase >= 5) return false;
        var data = SeasonCatalog.Data;
        var grid = data.Grids[Phase];
        if (!grid[Node].Next.Contains(id) || !grid.TryGetValue(id, out var node)) return false;
        var phase = data.Phases[Phase];
        var maps = phase.MapPhaseList;

        // Keys and offsets alternate. Some values are keys too.
        int at = Enumerable.Range(0, maps.Length / 2).Select(i => i * 2).FirstOrDefault(i => maps[i] == node.Kind, -1);
        if (at < 0) return false;
        var pool = node.Kind switch { 2 => phase.Normal, 3 => phase.Boss, 4 => phase.Named, 7 => new[] { 57 }, _ => Array.Empty<int>() };
        var mobs = new List<(ushort, uint, byte, byte, byte, byte)>();
        // Multiple packs occupy a node. Give every actor a unique ID for the run.
        foreach (int wave in pool.OrderBy(_ => Random.Shared.Next()).Take(node.Count))
            foreach (var monster in data.Waves[wave])
                for (int n = 0; n < monster[1]; n++)
                    mobs.Add((_actor++, (uint)monster[0], (byte)monster[2], (byte)(node.Kind == 3 ? 3 : node.Kind == 4 ? 1 : 0), 0, 255));
        Current = new(node.Kind switch { 5 => 400005357u, 7 => 400005358u, _ => 400005147u + (uint)maps[at + 1] }, 0, 0, []);
        Monsters = mobs.ToArray(); Node = id; InNode = true;
        return true;
    }
    public bool FinishNode(HashSet<uint> dead)
    {
        if (!InNode || Monsters.Any(m => dead?.Contains(m.Item1) != true)) return false;
        return CreditNode(SeasonCatalog.Data.Grids[Phase][Node].Kind);
    }
    private bool CreditNode(int kind)
    {
        int award = kind switch { 2 => 100 + 10 * Phase, 3 => 200 + 100 * Phase, 4 => 120 + 30 * Phase, 5 => 50 + 5 * Phase, 6 => 80 + 10 * Phase, 7 => 600, _ => 0 };
        Points += award + (award*DestinyRules.Bonus(SinScore)+99)/100;
        if (kind == 3) { CompletedBoss = Node; Phase++; Node = 0; }
        InNode = false;
        return true;
    }
}


