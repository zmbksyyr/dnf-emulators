using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 特殊副本特殊奖励目录（PVF etc/dungeonspecialreward.etc + booster/smart drop 表）。
// 由 PvfModuleCache 按 PVF 指纹缓存为模块 special-reward；覆盖根特皇宫、德洛斯矿山、
// 冥域时空、启示之夜与冥域时空城周常等普通特殊副本的每日/每周特殊奖励次数与掉落。
public static partial class SpecialRewardCatalog
{
    public const int CacheSchemaVersion = 1;
    public const string CacheModule = "special-reward";

    public sealed record RewardRow(long Item, int Kind, int Difficulty, int Weight, int Flag, int Count);
    public sealed record BoosterPick(long Item, int Weight, long Count);
    public sealed record BoosterPool(int Draws, BoosterPick[] Picks);
    public sealed record BoosterDef(bool SmartDrop, string DungeonType, BoosterPool[] Pools);
    public sealed record SmartTable(int CreationRate, uint[] SmartItems, uint[] DropItems);
    public sealed record Block(uint Id, uint CountId, bool Weekly, bool AccountShared, int Cap, uint[] Links, Dictionary<int, RewardRow[]> Rows);

    public sealed record Payload(
        Dictionary<uint, Block> Blocks,
        Dictionary<uint, BoosterDef> Boosters,
        Dictionary<string, SmartTable> SmartTables,
        Dictionary<uint, string[]> SmartJobs,
        Dictionary<uint, int> FixedFatigue,
        Dictionary<uint, uint> AliasToPrimary);

    private static readonly object Gate = new();
    private static readonly object QueryGate = new();
    private static Lazy<Payload> _data = new(Load, true);
    private static Payload? _current;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static Payload Data => _data.Value;

    public static int Warmup()
    {
        var data = Load();
        return data.Blocks.Count;
    }

    public static void ResetForTests()
    {
        lock (Gate) _current = null;
        _lastBuildReport = "";
        _data = new Lazy<Payload>(Load, true);
    }

    private static Payload Load()
    {
        lock (Gate)
        {
            if (_current != null) return _current;
            Payload? cached = PvfModuleCache.LoadOrBuild<Payload>(CacheModule, CacheSchemaVersion, BuildFromPvf);
            _current = cached ?? new Payload(
                new Dictionary<uint, Block>(), new Dictionary<uint, BoosterDef>(),
                new Dictionary<string, SmartTable>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<uint, string[]>(), new Dictionary<uint, int>(), new Dictionary<uint, uint>());
            if (cached == null && string.IsNullOrEmpty(_lastBuildReport)) _lastBuildReport = "pvf unavailable";
            return _current;
        }
    }

    public static bool TryGet(uint dungeonId, out Block block)
    {
        block = null!;
        var data = Data;
        if (data.Blocks.TryGetValue(dungeonId, out var direct))
        {
            block = direct;
            return true;
        }
        if (data.AliasToPrimary.TryGetValue(dungeonId, out uint primary) && data.Blocks.TryGetValue(primary, out var linked))
        {
            block = linked;
            return true;
        }
        return false;
    }

    public static int FixedFatigue(uint dungeonId) => Data.FixedFatigue.TryGetValue(dungeonId, out int value) && value > 0 ? value : 0;

    public static int DailyCap(uint dungeonId) => TryGet(dungeonId, out var block) && !block.Weekly ? block.Cap : 0;

    public static uint CountKey(uint dungeonId) => TryGet(dungeonId, out var block) ? block.CountId : 0u;

    // 掷出一次特殊奖励物品列表。只取 kind=0（普通特殊奖励；网吧/周计划等 separately gated 渠道不发放）。
    public static List<(long Item, long Count)> Roll(uint dungeonId, int difficulty, int job, Random? random = null)
    {
        var result = new List<(long Item, long Count)>();
        if (!TryGet(dungeonId, out var block) || block.Rows.Count == 0) return result;
        var data = Data;
        if (!block.Rows.TryGetValue(difficulty, out var rows) || rows.Length == 0)
            rows = block.Rows.OrderBy(kv => Math.Abs(kv.Key - difficulty)).ThenByDescending(kv => kv.Key).First().Value;
        var candidates = rows.Where(r => r.Kind == 0 && r.Weight > 0 && r.Count > 0).ToArray();
        if (candidates.Length == 0) return result;
        random ??= Random.Shared;
        long total = candidates.Sum(r => (long)r.Weight);
        long draw = random.NextInt64(total);
        RewardRow picked = candidates[^1];
        foreach (var row in candidates)
        {
            if ((draw -= row.Weight) < 0) { picked = row; break; }
        }
        if (!data.Boosters.TryGetValue((uint)picked.Item, out var booster))
        {
            result.Add((picked.Item, picked.Count));
        }
        else
        {
            foreach (var pool in booster.Pools)
            {
                if (pool.Picks.Length == 0) continue;
                long poolTotal = pool.Picks.Sum(p => (long)p.Weight);
                if (poolTotal <= 0) continue;
                for (int n = 0; n < Math.Max(1, pool.Draws); n++)
                {
                    long pick = random.NextInt64(poolTotal);
                    foreach (var option in pool.Picks)
                    {
                        if ((pick -= option.Weight) < 0)
                        {
                            result.Add((option.Item, option.Count));
                            break;
                        }
                    }
                }
            }
            if (booster.SmartDrop && data.SmartTables.TryGetValue(booster.DungeonType, out var table) && table.CreationRate > 0)
            {
                int rate = Math.Clamp(table.CreationRate, 0, 10000);
                if (random.Next(10000) < rate)
                {
                    uint? equipment = PickSmartDrop(table, data.SmartJobs, job, random);
                    if (equipment.HasValue) result.Add((equipment.Value, 1));
                }
            }
        }
        return result
            .GroupBy(r => r.Item)
            .Select(g => (Item: g.Key, Count: g.Sum(x => x.Count)))
            .Where(r => r.Item > 0 && r.Count > 0)
            .ToList();
    }

    // 副本对应的 [smart drop] 类型：由特殊奖励里的 [smart drop] booster 反查（根特皇宫/记忆之地/无底坑道）。
    public static string? SmartDungeonType(uint dungeonId)
    {
        if (!TryGet(dungeonId, out var block)) return null;
        var data = Data;
        foreach (var rows in block.Rows.Values)
            foreach (var row in rows)
                if (row.Kind == 0 && data.Boosters.TryGetValue((uint)row.Item, out var booster)
                    && booster.SmartDrop && booster.DungeonType.Length > 0)
                    return booster.DungeonType;
        return null;
    }

    // 击杀怪物时的智能掉落（根特皇宫 1.83% 神器 / 记忆之地、无底坑道 0.56% 传说）。
    public static bool TryRollSmartDrop(uint dungeonId, int job, Random random, out uint item)
    {
        item = 0;
        string? type = SmartDungeonType(dungeonId);
        if (type == null || !Data.SmartTables.TryGetValue(type, out var table) || table.CreationRate <= 0)
            return false;
        int rate = Math.Clamp(table.CreationRate, 0, 10000);
        if (random.Next(10000) >= rate) return false;
        uint? picked = PickSmartDrop(table, Data.SmartJobs, job, random);
        if (!picked.HasValue) return false;
        item = picked.Value;
        return true;
    }

    private static uint? PickSmartDrop(SmartTable table, Dictionary<uint, string[]> jobs, int job, Random random)
    {
        string? jobName = job >= 0 && job < AbsoluteAvatarCatalog.JobNames.Length ? AbsoluteAvatarCatalog.JobNames[job] : null;
        bool Usable(uint id)
        {
            if (jobName == null || !jobs.TryGetValue(id, out var allowed) || allowed.Length == 0) return true;
            return allowed.Any(j => j.Equals("all", StringComparison.OrdinalIgnoreCase) || j.Equals(jobName, StringComparison.OrdinalIgnoreCase));
        }
        var pool = new List<uint>();
        foreach (uint id in table.SmartItems) if (Usable(id)) pool.Add(id);
        pool.AddRange(table.DropItems);
        if (pool.Count == 0) pool.AddRange(table.SmartItems.Concat(table.DropItems));
        if (pool.Count == 0) return null;
        return pool[random.Next(pool.Count)];
    }
}
