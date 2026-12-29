#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record MichaelaPvfLocation(
    int LocId,
    int DungeonIndex,
    int X,
    int Y,
    int[] ApplyPhases,
    int PolarRadius = -1,
    int PolarAngleSlot = -1);

public sealed record MichaelaPvfPresetNode(
    int Phase,
    int PresetIndex,
    int ObjectIndex,
    string ObjectType,
    int LocId,
    int DungeonId,
    int StaticHp,
    int FaceImageIndex = 0,
    int StateSymbolId = 0,
    int HpLock = 0,
    bool ChainTargetable = false,
    bool IsReserveDummy = false);

public sealed record MichaelaSingleRoute(int WeekIndex, int DungeonId, int StartSavePoint, int BossLocId, MichaelaPvfPresetNode BossNode);

public sealed class MichaelaPvfWorldData
{
    public IReadOnlyList<MichaelaPvfLocation> Locations { get; init; } = Array.Empty<MichaelaPvfLocation>();
    public IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> PhaseNodes { get; init; } = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>();
    public IReadOnlyDictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>> PhasePresetVariants { get; init; } = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>();
    public IReadOnlyList<MichaelaPvfLocation> HardLocations { get; init; } = Array.Empty<MichaelaPvfLocation>();
    public IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> HardPhaseNodes { get; init; } = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>();
    public IReadOnlyDictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>> HardPhasePresetVariants { get; init; } = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>();
    public IReadOnlyDictionary<string, MichaelaPvfPresetNode> HardNamedObjects { get; init; } = new Dictionary<string, MichaelaPvfPresetNode>(StringComparer.Ordinal);
    public IReadOnlyDictionary<int, int> HardMemberRetryTimes { get; init; } = new Dictionary<int, int>();
    public IReadOnlyList<MichaelaPvfLocation> MatchLocations { get; init; } = Array.Empty<MichaelaPvfLocation>();
    public IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> MatchPhaseNodes { get; init; } = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>();
    public IReadOnlyList<MichaelaPvfLocation> SingleLocations { get; init; } = Array.Empty<MichaelaPvfLocation>();
    public IReadOnlyList<MichaelaSingleRoute> SingleRoutes { get; init; } = Array.Empty<MichaelaSingleRoute>();
    public IReadOnlyDictionary<string, int> Symbols { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);
    public int FieldDungeonId { get; init; } = 100005125;
    private readonly Func<int, QuestAdventureProfile?>? buildDungeon;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, QuestAdventureProfile> stageCache = new();

    public MichaelaPvfWorldData(Func<int, QuestAdventureProfile?>? buildDungeon = null)
    {
        this.buildDungeon = buildDungeon;
    }

    public IReadOnlyList<MichaelaPvfLocation> LocationsFor(MichaelaMode mode) => mode switch
    {
        MichaelaMode.Hard => HardLocations.Count > 0 ? HardLocations : Locations,
        MichaelaMode.Match => MatchLocations,
        MichaelaMode.Single => SingleLocations,
        _ => Locations,
    };

    public IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> PhaseNodesFor(MichaelaMode mode) => mode switch
    {
        MichaelaMode.Hard => HardPhaseNodes,
        MichaelaMode.Match => MatchPhaseNodes,
        _ => PhaseNodes,
    };

    public IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>> PresetVariantsFor(MichaelaMode mode, int phase)
    {
        var map = mode == MichaelaMode.Hard ? HardPhasePresetVariants : PhasePresetVariants;
        if (map.TryGetValue(phase, out var variants) && variants.Count > 0)
            return variants;
        var primary = PhaseNodesFor(mode);
        return primary.TryGetValue(phase, out var fallback) && fallback.Count > 0 ? [fallback] : Array.Empty<IReadOnlyList<MichaelaPvfPresetNode>>();
    }

    public MichaelaSingleRoute GetSingleRoute(DateTimeOffset now)
    {
        if (SingleRoutes.Count == 0)
            return DefaultFallback.SingleRoutes[0];
        // Verified from michaelaraid.normal.ctp: [SINGLE ROTATION START TIME] "2026-05-14 06:00:00"
        DateTimeOffset epoch = new(2026, 5, 14, 6, 0, 0, TimeSpan.FromHours(8));
        long weeks = (long)Math.Floor((now - epoch).TotalDays / 7.0);
        int idx = (int)(((weeks % SingleRoutes.Count) + SingleRoutes.Count) % SingleRoutes.Count);
        return SingleRoutes[idx];
    }

    public QuestAdventureProfile? TryGetStageProfile(int dungeonId)
    {
        if (stageCache.TryGetValue(dungeonId, out var cached)) return cached;
        if (buildDungeon == null) return null;
        try
        {
            if (buildDungeon(dungeonId) is { } built)
            {
                stageCache.TryAdd(dungeonId, built);
                return built;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or PvfFormatException or ObjectDisposedException or KeyNotFoundException)
        {
            return null;
        }
        return null;
    }

    public void WarmupAll()
    {
        foreach (var node in PhaseNodes.Values.SelectMany(x => x))
            TryGetStageProfile(node.DungeonId);
        foreach (var node in HardPhaseNodes.Values.SelectMany(x => x))
            TryGetStageProfile(node.DungeonId);
        foreach (var node in MatchPhaseNodes.Values.SelectMany(x => x))
            TryGetStageProfile(node.DungeonId);
        foreach (var route in SingleRoutes)
            TryGetStageProfile(route.DungeonId);
    }

    public static MichaelaPvfWorldData DefaultFallback { get; } = BuildFallback();

    private static MichaelaPvfWorldData BuildFallback()
    {
        var locs = Enumerable.Range(0, 29).Select(i =>
            new MichaelaPvfLocation(i, i >= 2 ? 100005125 : 0, i >= 2 ? i - 2 : -1, 0, [1, 2, 3])).ToList();
        locs.Add(new MichaelaPvfLocation(91, 0, -1, -1, [1, 2, 3]));
        locs.Add(new MichaelaPvfLocation(100, 0, -1, -1, [3]));

        var p1 = new List<MichaelaPvfPresetNode>
        {
            new(1, 11, 171, "1P_REILLUMINED_NARTHEX", 2, 100005134, 10000, -1, 171),
            new(1, 11, 161, "1P_ANGIE", 4, 100005126, 10000, 3, 161),
            new(1, 11, 152, "1P_SARIEL", 5, 100005131, 10000, 10, 152),
            new(1, 11, 172, "1P_DEFILED_SANCTUARY", 7, 100005135, 10000, -1, 172, 10000),
            new(1, 11, 162, "1P_PYTHON", 9, 100005127, 10000, 0, 162),
            new(1, 11, 153, "1P_RAGUEL", 10, 100005132, 10000, 13, 153),
            new(1, 11, 164, "1P_LUCIFERRE", 13, 100005129, 10000, 2, 164),
            new(1, 11, 154, "1P_JIBRIL", 14, 100005133, 10000, 11, 154),
            new(1, 11, 173, "1P_CROSS_HILL", 16, 100005136, 10000, -1, 173, 10000),
            new(1, 11, 163, "1P_ELUMIA", 18, 100005128, 10000, 1, 163),
            new(1, 11, 151, "1P_RAMIEL", 19, 100005130, 10000, 12, 151),
        };
        var p2 = new List<MichaelaPvfPresetNode>
        {
            new(2, 21, 251, "2P_MICHAELA", 2, 100005144, 10000, 24, 251, 1000),
            new(2, 21, 261, "2P_URIEL", 26, 100005142, 10000, 22, 261),
            new(2, 21, 262, "2P_RAPHAEL", 25, 100005143, 10000, 23, 262),
            new(2, 21, 271, "2P_RAMIEL", 4, 100005137, 10000, 8, 271),
            new(2, 21, 272, "2P_SARIEL", 9, 100005138, 10000, 6, 272),
            new(2, 21, 273, "2P_RAGUEL", 13, 100005139, 10000, 9, 273),
            new(2, 21, 274, "2P_JIBRIL", 18, 100005140, 10000, 7, 274),
            new(2, 21, 281, "2P_VESPERA", 22, 100005141, 10000, 4, 281),
        };
        var p3 = new List<MichaelaPvfPresetNode>
        {
            new(3, 31, 350, "3P_MICHAELA_INTRUDE", 100, 100005149, 10000, -1, 350, 8000),
            new(3, 31, 351, "3P_MICHAELA", 2, 100005156, 10000, 24, 351, 2500),
            new(3, 31, 361, "3P_URIEL", 28, 100005153, 10000, 22, 361),
            new(3, 31, 362, "3P_RAPHAEL", 27, 100005154, 10000, 23, 362),
            new(3, 31, 363, "3P_MICHAEL", 21, 100005155, 10000, 21, 363),
            new(3, 31, 371, "3P_LUTARIEL_A", 18, 100005145, 10000, 4, 371),
            new(3, 31, 372, "3P_LUTARIEL_B", 9, 100005145, 10000, 4, 372),
            new(3, 31, 381, "3P_VESPERA", 22, 100005141, 10000, 4, 381),
        };

        var hardPolar = new Dictionary<int, (int R, int A)>
        {
            [2] = (0, 0), [3] = (2, 0), [4] = (3, 5), [5] = (2, 7), [6] = (3, 10), [7] = (1, 15),
            [8] = (2, 15), [9] = (3, 20), [10] = (2, 23), [11] = (3, 25), [12] = (2, 30), [13] = (3, 35),
            [14] = (2, 37), [15] = (3, 40), [16] = (1, 45), [17] = (2, 45), [18] = (3, 50), [19] = (2, 53),
            [20] = (3, 55), [21] = (1, 0), [22] = (3, 15), [23] = (1, 30), [24] = (3, 45), [25] = (2, 11),
            [26] = (2, 41), [27] = (2, 19), [28] = (2, 49),
        };
        var hardLocs = Enumerable.Range(0, 29).Select(i =>
        {
            var polar = hardPolar.TryGetValue(i, out var p) ? p : (-1, -1);
            return new MichaelaPvfLocation(i, i >= 2 ? 100005125 : 0, Cn110MichaelaFieldR32.FieldXForLocation(i), 0, [2, 3, 4], polar.Item1, polar.Item2);
        }).ToList();
        hardLocs.Add(new MichaelaPvfLocation(91, 0, -1, -1, [2, 3, 4]));
        hardLocs.Add(new MichaelaPvfLocation(100, 0, -1, -1, [3, 5]));
        var hardP2 = new List<MichaelaPvfPresetNode>
        {
            new(2, 21, 251, "2P_MICHAELA", 2, 100005144, 10000, 24, 251, 1000, ChainTargetable: true),
            new(2, 21, 261, "2P_URIEL", 24, 100005142, 10000, 22, 261, 0, ChainTargetable: true),
            new(2, 21, 262, "2P_RAPHAEL", 22, 100005143, 10000, 23, 262, 0, ChainTargetable: true),
            new(2, 21, 271, "2P_RAMIEL", 3, 100005137, 10000, 8, 271, 0, ChainTargetable: true),
            new(2, 21, 272, "2P_SARIEL", 12, 100005138, 10000, 6, 272, 0, ChainTargetable: true),
            new(2, 21, 273, "2P_RAGUEL", 11, 100005139, 10000, 9, 273, 0, ChainTargetable: true),
            new(2, 21, 274, "2P_JIBRIL", 20, 100005140, 10000, 7, 274, 0, ChainTargetable: true),
        };
        var hardP3 = new List<MichaelaPvfPresetNode>
        {
            new(3, 31, 350, "3P_MICHAELA_INTRUDE", 100, 100005149, 10000, -1, 350, 8000, ChainTargetable: false),
            new(3, 31, 351, "3P_MICHAELA", 2, 100005156, 10000, 25, 351, 2500, ChainTargetable: true),
            new(3, 31, 361, "3P_URIEL", 26, 100005153, 10000, 22, 361, 0, ChainTargetable: true),
            new(3, 31, 362, "3P_RAPHAEL", 27, 100005154, 10000, 23, 362, 0, ChainTargetable: true),
            new(3, 31, 363, "3P_MICHAEL", 3, 100005155, 10000, 21, 363, 0, ChainTargetable: true),
            new(3, 31, 371, "3P_LUTARIEL_A", 18, 100005145, 10000, 5, 371, 0, ChainTargetable: true),
            new(3, 31, 372, "3P_LUTARIEL_B", 9, 100005145, 10000, 5, 372, 0, ChainTargetable: true),
        };
        var hardP4 = new List<MichaelaPvfPresetNode>
        {
            new(4, 41, 451, "4P_MICHAELA", 2, 100005157, 10000, -1, 451),
        };
        var hardP5 = new List<MichaelaPvfPresetNode>
        {
            new(5, 51, 551, "5P_LAST_SHOW", 100, 100005158, 10000, -1, 551),
        };
        var hardNamedObjects = new Dictionary<string, MichaelaPvfPresetNode>(StringComparer.Ordinal)
        {
            ["3P_URIEL_RESERVE"] = new(3, 0, 931, "3P_URIEL_RESERVE", 26, 0, 10000, 22, 364, 0, ChainTargetable: false, IsReserveDummy: true),
            ["3P_RAPHAEL_RESERVE"] = new(3, 0, 932, "3P_RAPHAEL_RESERVE", 27, 0, 10000, 23, 365, 0, ChainTargetable: false, IsReserveDummy: true),
            ["3P_MICHAEL_RESERVE"] = new(3, 0, 933, "3P_MICHAEL_RESERVE", 3, 0, 10000, 21, 366, 0, ChainTargetable: false, IsReserveDummy: true),
            ["3P_URIEL_REVIVE"] = new(3, 0, 358, "3P_URIEL_REVIVE", 26, 100005153, 10000, 22, 367, 0, ChainTargetable: true),
            ["3P_RAPHAEL_REVIVE"] = new(3, 0, 359, "3P_RAPHAEL_REVIVE", 27, 100005154, 10000, 23, 368, 0, ChainTargetable: true),
            ["3P_MICHAEL_REVIVE"] = new(3, 0, 360, "3P_MICHAEL_REVIVE", 3, 100005155, 10000, 21, 369, 0, ChainTargetable: true),
        };
        var hardRetryTimes = new Dictionary<int, int>
        {
            [100005142] = 180, [100005143] = 180, [100005144] = 180,
            [100005153] = 180, [100005154] = 180, [100005155] = 180,
            [100005156] = 180, [100005149] = 180,
        };

        var matchLocs = new List<MichaelaPvfLocation>
        {
            new(0, 0, -1, -1, [1, 2, 3]),
            new(1, 0, -1, -1, [1, 2, 3]),
            new(2, 100005144, 0, 0, [1, 2, 3]),
            new(101, 100005126, 3, 0, [1, 2, 3]),
            new(111, 100005130, 1, 0, [1, 2, 3]),
            new(102, 100005127, 3, 40, [1, 2, 3]),
            new(112, 100005131, 1, 40, [1, 2, 3]),
            new(103, 100005128, 3, 20, [1, 2, 3]),
            new(113, 100005142, 1, 20, [1, 2, 3]),
        };
        var matchP1 = new List<MichaelaPvfPresetNode>
        {
            new(1, 1, 101, "1P_ANGIE", 101, 100005126, 10000, 3, 161),
            new(1, 1, 102, "1P_PYTHON", 102, 100005127, 10000, 0, 162),
            new(1, 1, 103, "1P_ELUMIA", 103, 100005128, 10000, 1, 163),
        };
        var matchP2 = new List<MichaelaPvfPresetNode>
        {
            new(2, 11, 111, "1P_RAMIEL", 111, 100005130, 10000, 12, 151),
            new(2, 11, 112, "1P_SARIEL", 112, 100005131, 10000, 10, 152),
            new(2, 21, 121, "2P_URIEL", 113, 100005142, 10000, 22, 261),
        };
        var matchP3 = new List<MichaelaPvfPresetNode>
        {
            new(3, 31, 131, "2P_MICHAELA", 2, 100005144, 10000, 24, 251),
        };

        var singleLocs = new List<MichaelaPvfLocation> { new(0, 0, -1, -1, [1]) };
        int[] singleDgns = [100005226, 100005227, 100005228, 100005229];
        for (int w = 0; w < 4; w++)
        {
            int b = 100 + w * 10;
            for (int step = 0; step <= 4; step++)
                singleLocs.Add(new MichaelaPvfLocation(b + step, singleDgns[w], step, 0, [1]));
        }
        var singleRoutes = new List<MichaelaSingleRoute>
        {
            new(0, 100005226, 100, 104, new(1, 1, 262, "2P_RAPHAEL", 104, 100005226, 10000, 12, 262)),
            new(1, 100005227, 110, 114, new(1, 1, 261, "2P_URIEL", 114, 100005227, 10000, 12, 261)),
            new(2, 100005228, 120, 124, new(1, 1, 363, "3P_MICHAEL", 124, 100005228, 10000, 12, 363)),
            new(3, 100005229, 130, 134, new(1, 1, 351, "3P_MICHAELA", 134, 100005229, 10000, 12, 351)),
        };

        var hardP2Branch22 = new List<MichaelaPvfPresetNode>
        {
            new(2, 22, 251, "2P_MICHAELA", 2, 100005144, 10000, 24, 251, 1000, ChainTargetable: true),
            new(2, 22, 261, "2P_URIEL", 22, 100005142, 10000, 22, 261, 0, ChainTargetable: true),
            new(2, 22, 262, "2P_RAPHAEL", 24, 100005143, 10000, 23, 262, 0, ChainTargetable: true),
            new(2, 22, 271, "2P_RAMIEL", 12, 100005137, 10000, 8, 271, 0, ChainTargetable: true),
            new(2, 22, 272, "2P_SARIEL", 3, 100005138, 10000, 6, 272, 0, ChainTargetable: true),
            new(2, 22, 273, "2P_RAGUEL", 20, 100005139, 10000, 9, 273, 0, ChainTargetable: true),
            new(2, 22, 274, "2P_JIBRIL", 11, 100005140, 10000, 7, 274, 0, ChainTargetable: true),
        };
        var hardP3Branch32 = new List<MichaelaPvfPresetNode>
        {
            new(3, 32, 350, "3P_MICHAELA_INTRUDE", 100, 100005149, 10000, -1, 350, 8000, ChainTargetable: false),
            new(3, 32, 351, "3P_MICHAELA", 2, 100005156, 10000, 25, 351, 2500, ChainTargetable: true),
            new(3, 32, 361, "3P_URIEL", 27, 100005153, 10000, 22, 361, 0, ChainTargetable: true),
            new(3, 32, 362, "3P_RAPHAEL", 26, 100005154, 10000, 23, 362, 0, ChainTargetable: true),
            new(3, 32, 363, "3P_MICHAEL", 12, 100005155, 10000, 21, 363, 0, ChainTargetable: true),
            new(3, 32, 371, "3P_LUTARIEL_A", 9, 100005145, 10000, 5, 371, 0, ChainTargetable: true),
            new(3, 32, 372, "3P_LUTARIEL_B", 18, 100005145, 10000, 5, 372, 0, ChainTargetable: true),
        };
        return new MichaelaPvfWorldData
        {
            Locations = locs,
            PhaseNodes = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
            {
                [1] = p1, [2] = p2, [3] = p3,
            },
            PhasePresetVariants = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>
            {
                [1] = [p1], [2] = [p2], [3] = [p3],
            },
            HardLocations = hardLocs,
            HardPhaseNodes = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
            {
                [2] = hardP2, [3] = hardP3, [4] = hardP4, [5] = hardP5,
            },
            HardPhasePresetVariants = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>
            {
                [2] = [hardP2, hardP2Branch22], [3] = [hardP3, hardP3Branch32], [4] = [hardP4], [5] = [hardP5],
            },
            HardNamedObjects = hardNamedObjects,
            HardMemberRetryTimes = hardRetryTimes,
            MatchLocations = matchLocs,
            MatchPhaseNodes = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
            {
                [1] = matchP1, [2] = matchP2, [3] = matchP3,
            },
            SingleLocations = singleLocs,
            SingleRoutes = singleRoutes,
        };
    }
}

public static class Cn110MichaelaFieldR32
{
    private static volatile MichaelaPvfWorldData? cachedWorldData;

    // Official DNF(1).exe sub_147f1d8e0 object [TYPE] string -> client enum table (0..51).
    // Real CN115 client C2468 (sub_145e44760 -> sub_145e12120 -> sub_145e72540) sends this enum
    // at payload offset +4 (e.g. 11 = 2P_MICHAELA, 12 = 2P_URIEL, 19 = 3P_MICHAELA), NOT ObjectIndex (251).
    private static readonly Dictionary<string, int> ClientObjectTypeEnums = new(StringComparer.Ordinal)
    {
        ["1P_RAMIEL"] = 0,
        ["1P_SARIEL"] = 1,
        ["1P_RAGUEL"] = 2,
        ["1P_JIBRIL"] = 3,
        ["1P_ANGIE"] = 4,
        ["1P_PYTHON"] = 5,
        ["1P_ELUMIA"] = 6,
        ["1P_LUCIFERRE"] = 7,
        ["1P_REILLUMINED_NARTHEX"] = 8,
        ["1P_DEFILED_SANCTUARY"] = 9,
        ["1P_CROSS_HILL"] = 10,
        ["2P_MICHAELA"] = 11,
        ["2P_URIEL"] = 12,
        ["2P_RAPHAEL"] = 13,
        ["2P_RAMIEL"] = 14,
        ["2P_SARIEL"] = 15,
        ["2P_RAGUEL"] = 16,
        ["2P_JIBRIL"] = 17,
        ["2P_VESPERA"] = 18,
        ["3P_MICHAELA"] = 19,
        ["3P_URIEL"] = 20,
        ["3P_RAPHAEL"] = 21,
        ["3P_MICHAEL"] = 22,
        ["3P_LUTARIEL_A"] = 23,
        ["3P_LUTARIEL_B"] = 24,
        ["3P_LUTARIEL_C"] = 25,
        ["3P_LUTARIEL_D"] = 26,
        ["3P_VESPERA"] = 27,
        ["1P_DUMMY_DEFAULT"] = 28,
        ["2P_DUMMY_DEFAULT"] = 29,
        ["3P_DUMMY_DEFAULT"] = 30,
        ["2P_VESPERA_INTERACTION"] = 31,
        ["3P_VESPERA_INTERACTION"] = 32,
        ["3P_MICHAELA_INTRUDE"] = 33,
        ["3P_URIEL_RESERVE"] = 34,
        ["3P_RAPHAEL_RESERVE"] = 35,
        ["3P_MICHAEL_RESERVE"] = 36,
        ["3P_URIEL_REVIVE"] = 37,
        ["3P_RAPHAEL_REVIVE"] = 38,
        ["3P_MICHAEL_REVIVE"] = 39,
        ["4P_MICHAELA"] = 40,
        ["4P_DUMMY_DEFAULT"] = 41,
        ["5P_LAST_SHOW"] = 42,
        ["1P_APOSTLE_MICHAELA"] = 43,
        ["1P_INNER_MICHAELA"] = 44,
        ["2P_TRUTH_PIERCER"] = 45,
        ["1P_URIEL"] = 46,
        ["1P_RAPHAEL"] = 47,
        ["1P_MICHAEL"] = 48,
        ["1P_BESPERA"] = 49,
        ["1P_LUTARIEL"] = 50,
        ["1P_SLOT_DUMMY"] = 51,
    };

    public static int ResolveClientObjectTypeEnum(string? objectType) =>
        objectType != null && ClientObjectTypeEnums.TryGetValue(objectType, out int id) ? id : -1;

    public static bool IsKnownClientObjectTypeEnum(int value) => value is >= 0 and <= 51;

    public static MichaelaPvfWorldData GetWorldData() => cachedWorldData ?? MichaelaPvfWorldData.DefaultFallback;

    public static void WarmupWorldDungeons() => cachedWorldData?.WarmupAll();

    // The normal CTP identifies the field. It does not identify summoned bosses as available fights.
    public static QuestAdventureProfile ReadField(PvfGameContent live, PvfAdventureTemplates templates)
    {
        var normal = live.Source.ReadCompiledTable(PvfMichaelaCatalog.NormalPath);
        int Field(string name)
        {
            var cells = normal.Records.Single(r => r.Parent == -1 && r.Name == name).Cells;
            return cells is [var c] && c.Tag is 4 or 5 && c.Number is double n && n >= 1 &&
                n <= int.MaxValue && n == Math.Truncate(n) ? (int)n : throw new InvalidDataException(name);
        }
        int dungeon = Field("[FIELD DUNGEON INDEX]");
        if (dungeon == Field("[HOME DUNGEON INDEX]")) throw new InvalidDataException("Field equals home");
        // Use the complete authored field, including its terminal boss cells.
        var profile = new PvfAdventureBuilder(live, templates).BuildMichaelaLobby(dungeon, templates.Ordinary,field:true);
        if (profile.Id != dungeon || profile.Rooms.Length == 0 || profile.Rooms.Any(r => r.Map.MapId == 0))
            throw new InvalidDataException("Michaela field entrance missing");
        cachedWorldData = ReadWorldData(live, templates, normal, dungeon);
        return profile with { Graph = true, NoFatigue = true, DisableExperience = true, DisableDrop = true,
            DisableCardReward = true, NoClearGold = true, FreeSkillMaterials = true, Experience = 0 };
    }

    private static MichaelaPvfWorldData ReadWorldData(
        PvfGameContent live, PvfAdventureTemplates templates, PvfCompiledTable normal, int fieldDungeonId)
    {
        static int IntCell(PvfCompiledCell c) => checked((int)c.Number!.Value);
        static int? OptInt(PvfCompiledTable t, long p, string name)
        {
            var rec = t.Records.FirstOrDefault(r => r.Parent == p && r.Name == name);
            return rec?.Cells is [var c] && c.Number.HasValue ? checked((int)c.Number.Value) : null;
        }
        static string? OptText(PvfCompiledTable t, long p, string name)
        {
            var rec = t.Records.FirstOrDefault(r => r.Parent == p && r.Name == name);
            return rec?.Cells is [var c] ? c.Text : null;
        }
        static List<MichaelaPvfLocation> ParseLocations(PvfCompiledTable tbl, int[] defaultPhases)
        {
            var list = new List<MichaelaPvfLocation>();
            foreach (var loc in tbl.Records.Where(r => r.Name == "[LOCATION INFO]"))
            {
                if (OptInt(tbl, loc.Index, "[LOCATION INDEX]") is not int locIdx) continue;
                int dgn = OptInt(tbl, loc.Index, "[DUNGEON INDEX]") ?? 0;
                var xy = tbl.Records.FirstOrDefault(r => r.Parent == loc.Index && r.Name == "[LOCATION XY]")?.Cells;
                int x = xy is { Length: >= 2 } && xy[0].Number.HasValue ? IntCell(xy[0]) : 0;
                int y = xy is { Length: >= 2 } && xy[1].Number.HasValue ? IntCell(xy[1]) : 0;
                var specXy = tbl.Records.FirstOrDefault(r => r.Parent == loc.Index && r.Name == "[LOCATION SPECIFIC XY]")?.Cells;
                int polarR = specXy is { Length: >= 2 } && specXy[0].Number.HasValue ? IntCell(specXy[0]) : -1;
                int polarA = specXy is { Length: >= 2 } && specXy[1].Number.HasValue ? IntCell(specXy[1]) : -1;
                int[] phases = tbl.Records.FirstOrDefault(r => r.Parent == loc.Index && r.Name == "[APPLY PHASE]")?
                    .Cells.Where(c => c.Number.HasValue).Select(IntCell).ToArray() ?? defaultPhases;
                list.Add(new MichaelaPvfLocation(locIdx, dgn, x, y, phases, polarR, polarA));
            }
            return list;
        }

        static Dictionary<int, int> ParseMemberRetryTimes(PvfCompiledTable tbl)
        {
            var map = new Dictionary<int, int>();
            foreach (var dgnRec in tbl.Records.Where(r => r.Name == "[DUNGEON INFO]"))
            {
                if (OptInt(tbl, dgnRec.Index, "[INDEX]") is not int dgnId) continue;
                if (OptInt(tbl, dgnRec.Index, "[MEMBER RETRY TIME]") is int retrySec && retrySec > 0)
                    map[dgnId] = retrySec;
            }
            return map;
        }

        var symbolsTable = live.Source.ReadCompiledTable(PvfMichaelaCatalog.SymbolsPath);
        var symbols = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var chunk in symbolsTable.Records.Single(r => r.Parent == -1 && r.Name == "[SYMBOL]").Cells.Chunk(2))
            if (chunk.Length == 2 && chunk[0].Number.HasValue && chunk[1].Text is { } sym)
                symbols[sym] = IntCell(chunk[0]);

        Dictionary<string, (int Index, int DungeonId, int StaticHp, int FaceImage, int StateSym, int HpLock, bool IsDummy, bool ChainTargetable, int[] CreatableLocs)> ParseObjects(PvfCompiledTable objTbl)
        {
            var dict = new Dictionary<string, (int, int, int, int, int, int, bool, bool, int[])>(StringComparer.Ordinal);
            foreach (var obj in objTbl.Records.Where(r => r.Name == "[OBJECT]"))
            {
                string? type = OptText(objTbl, obj.Index, "[TYPE]");
                if (type == null || OptInt(objTbl, obj.Index, "[INDEX]") is not int objIdx) continue;
                int dgn = OptInt(objTbl, obj.Index, "[DUNGEON INDEX]") ?? 0;
                int hp = OptInt(objTbl, obj.Index, "[STATIC HP]") ?? 10000;
                bool dummy = objTbl.Records.Any(r => r.Parent == obj.Index && r.Name is "[DUMMY]" or "[NO ENTRY]");
                bool chainable = objTbl.Records.Any(r => r.Parent == obj.Index && r.Name == "[CHAIN TARGETABLE]");
                int face = OptInt(objTbl, obj.Index, "[FACE IMAGE INDEX]") ?? (dummy ? 0 : -1);
                string? stateSymName = OptText(objTbl, obj.Index, "[STATE SYMBOL]");
                int stateSym = stateSymName != null && symbols.TryGetValue(stateSymName, out int sid) ? sid : objIdx;
                int hpLock = OptInt(objTbl, obj.Index, "[HP LOCK]") ?? 0;
                int[] creatable = objTbl.Records.FirstOrDefault(r => r.Parent == obj.Index && r.Name == "[CREATABLE LOCATION INDEX]")?
                    .Cells.Where(c => c.Number.HasValue).Select(IntCell).ToArray() ?? Array.Empty<int>();
                dict[type] = (objIdx, dgn, hp, face, stateSym, hpLock, dummy, chainable, creatable);
            }
            return dict;
        }

        IReadOnlyList<MichaelaPvfPresetNode> BuildPresetWithLoc(
            PvfCompiledTable objTbl,
            Dictionary<string, (int Index, int DungeonId, int StaticHp, int FaceImage, int StateSym, int HpLock, bool IsDummy, bool ChainTargetable, int[] CreatableLocs)> defs,
            Dictionary<int, int> presets,
            int phase,
            int presetId)
        {
            var nodes = new List<MichaelaPvfPresetNode>();
            if (!presets.TryGetValue(presetId, out int pRec)) return nodes;
            var cells = objTbl.Records.FirstOrDefault(r => r.Parent == pRec && r.Name == "[OBJECT LOCATION]")?.Cells;
            if (cells == null) return nodes;
            for (int i = 0; i + 1 < cells.Length; i += 2)
            {
                if (cells[i].Text is not { } objType || !cells[i + 1].Number.HasValue) continue;
                if (!defs.TryGetValue(objType, out var def) || def.IsDummy || def.DungeonId <= 0) continue;
                nodes.Add(new MichaelaPvfPresetNode(phase, presetId, def.Index, objType, IntCell(cells[i + 1]), def.DungeonId, def.StaticHp, def.FaceImage, def.StateSym, def.HpLock, def.ChainTargetable, IsReserveDummy: false));
            }
            return nodes;
        }

        // Normal (load all authored presets per phase: 11..14, 21..24, 31..34)
        var normalObjects = live.Source.ReadCompiledTable(PvfMichaelaCatalog.ObjectsPath);
        var normalDefs = ParseObjects(normalObjects);
        var normalPresets = normalObjects.Records.Where(r => r.Name == "[OBJECT PRESET]")
            .ToDictionary(r => OptInt(normalObjects, r.Index, "[INDEX]") ?? -1, r => r.Index);
        var locs = ParseLocations(normal, [1, 2, 3]);
        IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>> CollectVariants(
            PvfCompiledTable tbl,
            Dictionary<string, (int Index, int DungeonId, int StaticHp, int FaceImage, int StateSym, int HpLock, bool IsDummy, bool ChainTargetable, int[] CreatableLocs)> defs,
            Dictionary<int, int> presetMap,
            int phase,
            int[] candidateIds)
        {
            var variants = new List<IReadOnlyList<MichaelaPvfPresetNode>>();
            foreach (int pid in candidateIds)
            {
                var built = BuildPresetWithLoc(tbl, defs, presetMap, phase, pid);
                if (built.Count > 0) variants.Add(built);
            }
            return variants;
        }
        var normalVariants = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>
        {
            [1] = CollectVariants(normalObjects, normalDefs, normalPresets, 1, [11, 12, 13, 14]),
            [2] = CollectVariants(normalObjects, normalDefs, normalPresets, 2, [21, 22, 23, 24]),
            [3] = CollectVariants(normalObjects, normalDefs, normalPresets, 3, [31, 32, 33, 34]),
        };
        var normalPhases = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
        {
            [1] = normalVariants[1].Count > 0 ? normalVariants[1][0] : BuildPresetWithLoc(normalObjects, normalDefs, normalPresets, 1, 11),
            [2] = normalVariants[2].Count > 0 ? normalVariants[2][0] : BuildPresetWithLoc(normalObjects, normalDefs, normalPresets, 2, 21),
            [3] = normalVariants[3].Count > 0 ? normalVariants[3][0] : BuildPresetWithLoc(normalObjects, normalDefs, normalPresets, 3, 31),
        };

        // Hard (starts at Phase 2 -> 3 -> 4 -> 5; load opening branches 21/22, 31/32, 41, 51)
        IReadOnlyList<MichaelaPvfLocation> hardLocs = MichaelaPvfWorldData.DefaultFallback.HardLocations;
        IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> hardPhases = MichaelaPvfWorldData.DefaultFallback.HardPhaseNodes;
        IReadOnlyDictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>> hardVariants = MichaelaPvfWorldData.DefaultFallback.HardPhasePresetVariants;
        IReadOnlyDictionary<string, MichaelaPvfPresetNode> hardNamedObjects = MichaelaPvfWorldData.DefaultFallback.HardNamedObjects;
        IReadOnlyDictionary<int, int> hardRetryTimes = MichaelaPvfWorldData.DefaultFallback.HardMemberRetryTimes;
        try
        {
            var hardTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.HardPath);
            var hardObjTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.HardObjectsPath);
            var parsedHardLocs = ParseLocations(hardTbl, [2, 3, 4]);
            if (parsedHardLocs.Count > 0) hardLocs = parsedHardLocs;
            var parsedRetries = ParseMemberRetryTimes(hardTbl);
            if (parsedRetries.Count > 0) hardRetryTimes = parsedRetries;
            var hardDefs = ParseObjects(hardObjTbl);
            var named = new Dictionary<string, MichaelaPvfPresetNode>(StringComparer.Ordinal);
            foreach (var (objType, def) in hardDefs)
            {
                bool isReserve = objType.EndsWith("_RESERVE", StringComparison.Ordinal);
                if (isReserve || objType.EndsWith("_REVIVE", StringComparison.Ordinal))
                {
                    named[objType] = new MichaelaPvfPresetNode(3, 0, def.Index, objType, 0, def.DungeonId, def.StaticHp, def.FaceImage, def.StateSym, def.HpLock, def.ChainTargetable, isReserve);
                }
            }
            if (named.Count > 0) hardNamedObjects = named;
            var hardPresets = hardObjTbl.Records.Where(r => r.Name == "[OBJECT PRESET]")
                .ToDictionary(r => OptInt(hardObjTbl, r.Index, "[INDEX]") ?? -1, r => r.Index);
            var hp2Vars = CollectVariants(hardObjTbl, hardDefs, hardPresets, 2, [21, 22]);
            var hp3Vars = CollectVariants(hardObjTbl, hardDefs, hardPresets, 3, [31, 32]);
            var hp4Vars = CollectVariants(hardObjTbl, hardDefs, hardPresets, 4, [41]);
            var hp5Vars = CollectVariants(hardObjTbl, hardDefs, hardPresets, 5, [51]);
            if (hp2Vars.Count > 0)
            {
                hardVariants = new Dictionary<int, IReadOnlyList<IReadOnlyList<MichaelaPvfPresetNode>>>
                {
                    [2] = hp2Vars, [3] = hp3Vars, [4] = hp4Vars, [5] = hp5Vars,
                };
                hardPhases = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
                {
                    [2] = hp2Vars[0],
                    [3] = hp3Vars.Count > 0 ? hp3Vars[0] : Array.Empty<MichaelaPvfPresetNode>(),
                    [4] = hp4Vars.Count > 0 ? hp4Vars[0] : Array.Empty<MichaelaPvfPresetNode>(),
                    [5] = hp5Vars.Count > 0 ? hp5Vars[0] : Array.Empty<MichaelaPvfPresetNode>(),
                };
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or PvfFormatException or KeyNotFoundException)
        {
            // Keep Hard fallback when optional table absent in synthetic test PVFs.
        }

        // Match (3 lanes 101/102/103 -> 111/112/113 -> center boss loc 2)
        IReadOnlyList<MichaelaPvfLocation> matchLocs = MichaelaPvfWorldData.DefaultFallback.MatchLocations;
        IReadOnlyDictionary<int, IReadOnlyList<MichaelaPvfPresetNode>> matchPhases = MichaelaPvfWorldData.DefaultFallback.MatchPhaseNodes;
        try
        {
            var matchTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.MatchPath);
            var matchObjTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.MatchObjectsPath);
            var parsedMatchLocs = ParseLocations(matchTbl, [1, 2, 3]);
            if (parsedMatchLocs.Count > 0) matchLocs = parsedMatchLocs;
            var matchDefsByIndex = ParseObjects(matchObjTbl).ToDictionary(kv => kv.Value.Index, kv => (Type: kv.Key, Def: kv.Value));
            var matchPresets = matchObjTbl.Records.Where(r => r.Name == "[OBJECT PRESET]")
                .ToDictionary(r => OptInt(matchObjTbl, r.Index, "[INDEX]") ?? -1, r => r.Index);

            List<MichaelaPvfPresetNode> BuildMatchLane(int phase, int presetId, int[] laneLocs)
            {
                var result = new List<MichaelaPvfPresetNode>();
                if (!matchPresets.TryGetValue(presetId, out int pRec)) return result;
                var cells = matchObjTbl.Records.FirstOrDefault(r => r.Parent == pRec && r.Name == "[OBJECT INDEX]")?.Cells;
                if (cells == null) return result;
                int slot = 0;
                foreach (var c in cells)
                {
                    if (!c.Number.HasValue) continue;
                    int objId = IntCell(c);
                    if (!matchDefsByIndex.TryGetValue(objId, out var entry) || entry.Def.DungeonId <= 0) continue;
                    int loc = slot < laneLocs.Length ? laneLocs[slot] : (entry.Def.CreatableLocs.Length > 0 ? entry.Def.CreatableLocs[0] : 2);
                    result.Add(new MichaelaPvfPresetNode(phase, presetId, objId, entry.Type, loc, entry.Def.DungeonId, entry.Def.StaticHp, entry.Def.FaceImage, entry.Def.StateSym, entry.Def.HpLock));
                    slot++;
                }
                return result;
            }

            var mp1 = BuildMatchLane(1, 1, [101, 102, 103]);
            var mp2 = BuildMatchLane(2, 11, [111, 112]);
            mp2.AddRange(BuildMatchLane(2, 21, [113]));
            var mp3 = BuildMatchLane(3, 31, [2]);
            if (mp1.Count > 0 && mp3.Count > 0)
            {
                matchPhases = new Dictionary<int, IReadOnlyList<MichaelaPvfPresetNode>>
                {
                    [1] = mp1, [2] = mp2, [3] = mp3,
                };
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or PvfFormatException or KeyNotFoundException)
        {
            // Keep Match fallback when optional table absent in synthetic test PVFs.
        }

        // Single (weekly rotating 100005226..100005229)
        IReadOnlyList<MichaelaPvfLocation> singleLocs = MichaelaPvfWorldData.DefaultFallback.SingleLocations;
        IReadOnlyList<MichaelaSingleRoute> singleRoutes = MichaelaPvfWorldData.DefaultFallback.SingleRoutes;
        try
        {
            var singleTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.SinglePath);
            var singleObjTbl = live.Source.ReadCompiledTable(PvfMichaelaCatalog.SingleObjectsPath);
            var parsedSingleLocs = ParseLocations(singleTbl, [1]);
            if (parsedSingleLocs.Count > 0) singleLocs = parsedSingleLocs;
            var singleDefs = ParseObjects(singleObjTbl);
            var routes = new List<MichaelaSingleRoute>();
            int[] dgnOrder = [100005226, 100005227, 100005228, 100005229];
            for (int w = 0; w < dgnOrder.Length; w++)
            {
                int dgnId = dgnOrder[w];
                var match = singleDefs.FirstOrDefault(kv => kv.Value.DungeonId == dgnId);
                if (match.Key == null) continue;
                int bossLoc = match.Value.CreatableLocs.Length > 0 ? match.Value.CreatableLocs[0] : 104 + w * 10;
                int startSave = 100 + w * 10;
                var bossNode = new MichaelaPvfPresetNode(1, 1, match.Value.Index, match.Key, bossLoc, dgnId, match.Value.StaticHp, match.Value.FaceImage, match.Value.StateSym, match.Value.HpLock);
                routes.Add(new MichaelaSingleRoute(w, dgnId, startSave, bossLoc, bossNode));
            }
            if (routes.Count > 0) singleRoutes = routes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or PvfFormatException or KeyNotFoundException)
        {
            // Keep Single fallback when optional table absent in synthetic test PVFs.
        }

        var pvfBuilder = new PvfAdventureBuilder(live, templates);
        return new MichaelaPvfWorldData(dungeonId =>
        {
            var stage = pvfBuilder.BuildMichaelaLobby(dungeonId, templates.Ordinary, field: true);
            if (stage.Id != dungeonId || stage.Rooms.Length == 0 || stage.Rooms.Any(r => r.Map.MapId == 0)) return null;
            return stage with
            {
                Graph = true, NoFatigue = true, DisableExperience = true, DisableDrop = true,
                DisableCardReward = true, NoClearGold = true, FreeSkillMaterials = true, Experience = 0
            };
        })
        {
            Locations = locs,
            PhaseNodes = normalPhases,
            PhasePresetVariants = normalVariants,
            HardLocations = hardLocs,
            HardPhaseNodes = hardPhases,
            HardPhasePresetVariants = hardVariants,
            HardNamedObjects = hardNamedObjects,
            HardMemberRetryTimes = hardRetryTimes,
            MatchLocations = matchLocs,
            MatchPhaseNodes = matchPhases,
            SingleLocations = singleLocs,
            SingleRoutes = singleRoutes,
            Symbols = symbols,
            FieldDungeonId = fieldDungeonId,
        };
    }

    public static bool MatchesSelection(byte[] body, uint field) =>
        Cn115DungeonEntry.Parse(body) is { Dungeon: var id, Difficulty: 0, Mode: 0, Quest: 0, Practice: false } && id == field;

    public static int FieldXForLocation(int location)
    {
        if (location >= 2 && location <= 21) return location - 2;
        if (location >= 22 && location <= 28) return location - 1;
        return -1;
    }

    public static int LocationForFieldX(int x)
    {
        if (x >= 0 && x <= 19) return x + 2;
        if (x >= 21 && x <= 27) return x + 1;
        return -1;
    }

    public sealed class Requests
    {
        private readonly Dictionary<long, ushort> lastByConnection = new();

        public bool Accept(long owner, ushort sequence)
        {
            if (lastByConnection.TryGetValue(owner, out ushort last))
            {
                ushort distance = unchecked((ushort)(sequence - last));
                if (distance == 0 || distance >= 32768) return false;
            }
            lastByConnection[owner] = sequence;
            return true;
        }
    }
}
