using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>亡者峡谷 gate100 的高层目录。眩惑之塔首层由真实 map 资源组合成可被通用
/// 副本加载器承载的两房间静态定义;祭坛登记真实静态元数据但因波次生成语法未实现而列为不可进入。</summary>
public sealed partial class LocalDungeonCatalog
{
    // 本地确定性策略:优先使用列表里可被通用解析器完整读取的正常难度变体。
    // 眩惑之塔原生按权重逐层随机变体,这里不做随机,只用其真实房间与怪物。
    private const byte DazzlementSize = 2;

    internal static (ImmutableArray<LocalDungeonDefinition> Enterable, ImmutableArray<LocalValleyTowerEntry> Directory) BuildValleyTowers(
        string world, string dazzlementEtc, ResourceIndex maps, Func<uint, string> readDungeon, Func<uint, string> readMap,
        Func<uint, bool> knownMonster)
    {
        long[] rows = Numbers(Block(world, "dungeon").Split("[in progress]", StringSplitOptions.None)[0]);
        var ordinary = rows.Chunk(2).Where(row => row.Length == 2 && row[1] == -1).Select(row => row[0]).ToHashSet();
        var directory = ImmutableArray.CreateBuilder<LocalValleyTowerEntry>();
        var enterable = ImmutableArray.CreateBuilder<LocalDungeonDefinition>();

        if (ordinary.Contains(LocalValleyTowerRules.Dazzlement))
        {
            var dazzle = BuildDazzlement(dazzlementEtc, maps, readDungeon, readMap, knownMonster);
            enterable.Add(dazzle.Definition);
            directory.Add(dazzle.Entry);
        }
        if (ordinary.Contains(LocalValleyTowerRules.EndlessAltar))
            directory.Add(BuildAltar(LocalValleyTowerRules.EndlessAltar, readDungeon, readMap));
        if (ordinary.Contains(LocalValleyTowerRules.UltimateAltar))
            directory.Add(BuildAltar(LocalValleyTowerRules.UltimateAltar, readDungeon, readMap));

        return (enterable.ToImmutable(), directory.ToImmutable());
    }

    private static (LocalDungeonDefinition Definition, LocalValleyTowerEntry Entry) BuildDazzlement(string etc, ResourceIndex maps,
        Func<uint, string> readDungeon, Func<uint, string> readMap, Func<uint, bool> knownMonster)
    {
        if (Scalar(etc, "max layer", -1) != 7 || Scalar(etc, "base layer dungeon index", -1) != LocalValleyTowerRules.Dazzlement)
            throw new InvalidDataException("Dazzlement parameter lost its seven-layer base tower");
        var listed = Numbers(Block(etc, "dungeon list")).Chunk(3).ToArray();
        if (listed.Any(row => row.Length != 3 || row[0] <= 0 || row[2] <= 0))
            throw new InvalidDataException("Dazzlement variant table has an invalid row");
        if (listed.Count(row => row[0] == LocalValleyTowerRules.Dazzlement && row[1] == 0) != 1
            || listed.Any(row => row[1] is < 0 or > 2))
            throw new InvalidDataException("Dazzlement base variant is not a normal-weight tower entry");
        var allowed = listed.Select(row => row[0]).ToHashSet();

        // 所有 TowerOfDazzlement map 都通过 [dungeon] 声明它服务的变体,[greed] 决定房间格。
        // 与参考实现相同,登记 map 必须反向绑定到 dungeon list 中的某个变体。
        var bound = new Dictionary<long, List<(uint Map, string Greed)>>();
        foreach (var pair in maps.Entries.OrderBy(pair => pair.Key))
        {
            if (!pair.Value.Replace('\\', '/').Contains("towerofdazzlement/", StringComparison.OrdinalIgnoreCase)) continue;
            string mapText = readMap(checked((uint)pair.Key));
            long[] ids = Numbers(Section(mapText, "dungeon", optional: true));
            if (ids.Length != 1 || !allowed.Contains(ids[0]))
                throw new InvalidDataException("Dazzlement map is not bound to one listed variant");
            string greed = Regex.Replace(Section(mapText, "greed", optional: true), @"[\s`,]", "");
            if (!bound.TryGetValue(ids[0], out var list)) bound[ids[0]] = list = [];
            list.Add((checked((uint)pair.Key), greed));
        }

        // 仅从正常难度(类型0)变体里,按 dungeon id 升序选择第一个真实 map 可被通用
        // 解析器完整构造的变体;当前PVF下即基础变体7601(450001/450002)。原生逐层
        // 随机变体与权重不在此处实现。
        foreach (var row in listed.Where(row => row[1] == 0).OrderBy(row => row[0]))
        {
            uint variant = checked((uint)row[0]);
            if (!bound.TryGetValue(variant, out var variantMaps) || variantMaps.Count != DazzlementSize) continue;
            var startMaps = variantMaps.Where(item => item.Greed == "BBBB").ToArray();
            var bossMaps = variantMaps.Where(item => item.Greed == "EEEE").ToArray();
            if (startMaps.Length != 1 || bossMaps.Length != 1) continue;
            string text = readDungeon(variant);
            if (!DazzlementText(text, out string maze)) continue;
            long[] start = Numbers(Section(maze, "start map")), boss = Numbers(Section(maze, "boss map"));
            if (start.Length != 2 || boss.Length != 2 || start[0] != 0 || start[1] != 0 || boss[0] != DazzlementSize - 1 || boss[1] != 0
                || !string.IsNullOrWhiteSpace(Section(maze, "map specification", optional: true))) continue;
            string composed = ComposeDazzlementMaze(text, startMaps[0].Map, bossMaps[0].Map);
            LocalDungeonDefinition? parsed;
            try { parsed = ParseDefinition(LocalValleyTowerRules.Dazzlement, composed, readMap, knownMonster); }
            catch (InvalidDataException) { continue; }
            if (parsed is null || parsed.Rooms.Length != DazzlementSize || parsed.Start.MapId != startMaps[0].Map
                || !parsed.Rooms.Single(room => room.X == parsed.BossX && room.Y == parsed.BossY).Monsters.Any(monster => monster.Type == 3)
                || parsed.Rooms.Any(room => room.Monsters.IsEmpty) || !parsed.QuestConnections.IsEmpty
                || parsed.MinimumLevel != LocalValleyTowerRules.DazzlementMinimumLevel) continue;
            var definition = parsed with { EntryFatigueCost = 0, RoomFatigueCost = 0 };
            LocalMainlineDungeonCatalog.RequireReachable(definition);
            var entry = new LocalValleyTowerEntry(LocalValleyTowerRules.Dazzlement, LocalValleyTowerKind.Dazzlement,
                DazzlementName(text), definition.MinimumLevel, definition.BasisLevel,
                definition.Rooms.OrderBy(room => room.X).Select(room => room.MapId).ToImmutableArray(), LocalValleyTowerRules.DazzlementIssue);
            return (definition, entry);
        }
        throw new InvalidDataException("Dazzlement has no normal variant that the generic dungeon loader can construct");
    }

    private static bool DazzlementText(string text, out string maze)
    {
        maze = string.Empty;
        if (Scalar(text, "minimum required level", -1) != LocalValleyTowerRules.DazzlementMinimumLevel
            || Scalar(text, "basis level", -1) != 95 || Scalar(text, "limit party count", -1) != 1
            || Scalar(text, "enter without fatigue", -1) != 1
            || !Match(text, @"(?im)^\[no fatigue\]\s*$").Success
            || !Match(text, @"(?im)^\[dungeon type\]\s*`tower of dazzlement`").Success) return false;
        var parts = Regex.Split(text, @"(?im)^\[maze info\]\s*$");
        if (parts.Length != 2) return false;
        string selected = parts[1];
        long[] size = Numbers(Section(selected, "size"));
        string grid = Regex.Replace(Section(selected, "greed"), @"[\s`,]", "");
        if (size.Length != 2 || size[0] != DazzlementSize || size[1] != 1 || grid != "BBEE") return false;
        maze = selected;
        return true;
    }

    private static string ComposeDazzlementMaze(string text, uint startMap, uint bossMap)
    {
        int at = text.IndexOf("[start map]", StringComparison.OrdinalIgnoreCase);
        if (at < 0) throw new InvalidDataException("Dazzlement base maze lost its start map");
        // PVF 的眩惑之塔 map 用 [dungeon] 绑定变体,房间图不写在 dungeon 文本里。
        // 通用解析器只读取 [map specification];此处只补写这两条从真实 map 反查出的行。
        return text[..at] + "[map specification]\n`map` 0 0 " + startMap.ToString(CultureInfo.InvariantCulture)
            + " `boss` 1 0 " + bossMap.ToString(CultureInfo.InvariantCulture) + "\n[/map specification]\n" + text[at..];
    }

    private static string DazzlementName(string text)
    {
        string name = Section(text, "name").Trim().Trim('`').Trim();
        if (name.Length == 0) throw new InvalidDataException("Dazzlement has no native display name");
        return name;
    }

    private static LocalValleyTowerEntry BuildAltar(uint id, Func<uint, string> readDungeon, Func<uint, string> readMap)
    {
        string text = readDungeon(id);
        var (kind, name, minimum, basis, maps, dynamicTag) = id switch
        {
            LocalValleyTowerRules.EndlessAltar => (LocalValleyTowerKind.EndlessAltar, "无尽的祭坛", 60L, 60L, new uint[] { 16351, 16352, 16353 }, "[blood monster]"),
            LocalValleyTowerRules.UltimateAltar => (LocalValleyTowerKind.UltimateAltar, "极限的祭坛", 65L, 70L, new uint[] { 17030 }, "[ultimate monster]"),
            _ => throw new InvalidDataException("Unsupported altar directory id"),
        };
        string nativeName = Section(text, "name").Trim().Trim('`').Trim();
        var parts = Regex.Split(text, @"(?im)^\[maze info\]\s*$");
        if (nativeName != name || Scalar(text, "minimum required level", -1) != minimum || Scalar(text, "basis level", -1) != basis
            || parts.Length != 2 || Scalar(text, "blood max round", -1) <= 0 || !Match(text, @"(?im)^\[blood dungeon\]\s*\d+").Success
            || !Match(text, @"(?im)^\[no fatigue\]\s*$").Success)
            throw new InvalidDataException("Altar directory metadata differs from the supported PVF text");
        string maze = parts[1];
        string spec = Block(maze, "map specification");
        var declared = Matches(spec, @"`(map|boss|layered)`\s+(\d+)\s+(\d+)\s+(\d+(?:\s+\d+)*)")
            .SelectMany(m => Numbers(m.Groups[4].Value).Select(map => checked((uint)map))).Distinct().Order().ToArray();
        if (!declared.SequenceEqual(maps)) throw new InvalidDataException("Altar directory maps differ from the supported PVF text");
        foreach (uint map in maps)
        {
            string mapText = readMap(map);
            if (!Match(mapText, @"(?im)^" + Regex.Escape(dynamicTag)).Success
                || !string.IsNullOrWhiteSpace(Block(mapText, "monster", optional: true)))
                throw new InvalidDataException("Altar room lacks its unsupported wave spawn grammar");
        }
        string reason = LocalValleyTowerRules.Issue(id);
        if (!LocalValleyTowerRules.Known(id) || LocalValleyTowerRules.Enterable(id) || reason.Length == 0)
            throw new InvalidDataException("Altar directory entry must not be enterable");
        return new(id, kind, nativeName, checked((byte)minimum), checked((byte)basis), declared.ToImmutableArray(), reason);
    }

    internal static LocalDungeonCatalog ParseValleyTowerResources(string world, string etc, ResourceIndex maps,
        Func<uint, string> readDungeon, Func<uint, string> readMap, Func<uint, bool> knownMonster)
    {
        var built = BuildValleyTowers(world, etc, maps, readDungeon, readMap, knownMonster);
        return new(null!)
        {
            _snapshot = new(ImmutableDictionary<uint, ImmutableArray<LocalDungeonDefinition>>.Empty, ImmutableDictionary<ushort, SkyBranch>.Empty)
            { ValleyTower = built.Enterable, ValleyDirectory = built.Directory },
        };
    }
}
