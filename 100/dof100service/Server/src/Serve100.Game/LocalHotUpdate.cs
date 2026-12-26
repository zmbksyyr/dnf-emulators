using System.Collections.Immutable;
using System.Globalization;

namespace Serve100.Game;

public sealed record LocalHotLuckyBoxEntry(uint ItemId, uint Count, uint Weight);

/// <summary>圣者遗物箱奖励覆盖：奖池 1..4 对应 B/A/S/SS 级，5 为限定奖励；每个奖池道具权重均为池内占比（合计 100000）。GradeWeights 为 B/A/S/SS 奖池概率权重（合计 100000），LimitedWeight 为每抽的限定奖励概率权重（1..100000）。</summary>
public sealed record LocalHotLuckyBoxOverride(
    ImmutableDictionary<int, ImmutableArray<LocalHotLuckyBoxEntry>> Pools,
    ImmutableArray<uint> GradeWeights = default,
    uint LimitedWeight = 0);

/// <summary>智慧引导四项概率：[史诗装备, 神话装备, 智慧产物, 未命中] 的百分比与内部累积阈值。</summary>
public sealed record LocalHotWisdomRates(string ScopeType, string ScopeId, ImmutableArray<double> Rates, ImmutableArray<uint> Thresholds);

public readonly record struct LocalHotSellKey(string ScopeType,string ScopeId,uint ItemId);
public readonly record struct LocalHotUpgradeKey(string ScopeType,string ScopeId,string Mode,int TargetLevel);
public readonly record struct LocalHotLuckyBoxKey(string ScopeType,string ScopeId,uint BoxItemId);

/// <summary>GM 数值热更新快照：物品出售价、强化/增幅成功率、角色史诗掉率、智慧引导概率、圣者遗物箱奖励（均按作用域）。</summary>
public sealed class LocalHotUpdateSnapshot
{
    public static readonly LocalHotUpdateSnapshot Empty = new();
    public ImmutableDictionary<LocalHotSellKey, long> SellPrices { get; init; } = ImmutableDictionary<LocalHotSellKey, long>.Empty;
    public ImmutableDictionary<LocalHotUpgradeKey, int> UpgradeSuccess { get; init; } = ImmutableDictionary<LocalHotUpgradeKey, int>.Empty;
    public ImmutableDictionary<ushort, double> EpicMultipliers { get; init; } = ImmutableDictionary<ushort, double>.Empty;
    public ImmutableDictionary<string, LocalHotWisdomRates> WisdomRates { get; init; } = ImmutableDictionary<string, LocalHotWisdomRates>.Empty;
    public ImmutableDictionary<LocalHotLuckyBoxKey, LocalHotLuckyBoxOverride> LuckyBoxes { get; init; } = ImmutableDictionary<LocalHotLuckyBoxKey, LocalHotLuckyBoxOverride>.Empty;
    public ImmutableDictionary<ushort, string> AccountOfCharacter { get; init; } = ImmutableDictionary<ushort, string>.Empty;
}

public static class LocalHotUpdateRules
{
    public const int UpgradeSuccessBase = 100_000;
    public const int LuckyBoxPoolCount = 5;
    public const int WisdomRateColumns = 4;

    public static string UpgradeKey(string mode, int targetLevel) => $"{mode}:{targetLevel}";

    public static string ScopeKey(string scopeType, string scopeId) => scopeType switch
    {
        "global" => "global:",
        "account" => "account:" + scopeId,
        "character" => "character:" + scopeId,
        _ => throw new InvalidDataException("作用域只能是 global / account / character。")
    };

    public static string NormalizeUpgradeMode(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "reinforce" or "强化" => "reinforce",
        "amplify" or "增幅" => "amplify",
        _ => throw new InvalidDataException("模式只能是强化（reinforce）或增幅（amplify）。")
    };

    public static double NormalizeEpicMultiplier(double multiplier)
    {
        if (double.IsNaN(multiplier) || double.IsInfinity(multiplier) || multiplier <= 0 || multiplier > 100)
            throw new InvalidDataException("史诗掉率倍率必须在 (0, 100] 之间。");
        return multiplier;
    }

    /// <summary>校验智慧引导四项概率（史诗、神话、智慧产物、未命中，百分比之和 100）并换算累积阈值。</summary>
    public static ImmutableArray<double> NormalizeWisdomRates(double[] rates)
    {
        if (rates is null || rates.Length != WisdomRateColumns)
            throw new InvalidDataException("智慧引导概率需要 4 个百分比：史诗装备、神话装备、智慧产物、未命中。");
        double sum = 0;
        foreach (double value in rates)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0 || value > 100)
                throw new InvalidDataException("智慧引导概率的百分比必须在 0 到 100 之间。");
            sum += value;
        }
        if (Math.Abs(sum - 100) > 0.01)
            throw new InvalidDataException("智慧引导四项概率之和必须是 100。");
        return rates.ToImmutableArray();
    }

    /// <summary>按内部掷点顺序 神话 → 史诗 → 智慧产物 → 未命中 计算累积上界（0..1000000）。</summary>
    public static ImmutableArray<uint> WisdomThresholds(ImmutableArray<double> rates)
    {
        if (rates.Length != WisdomRateColumns)
            throw new InvalidDataException("智慧引导概率需要 4 个百分比。");
        double mythic = rates[1], epic = rates[0], product = rates[2];
        static uint Tick(double percent) => (uint)Math.Clamp((long)Math.Round(percent * 10_000d, MidpointRounding.AwayFromZero), 0, 1_000_000);
        uint first = Tick(mythic);
        uint second = Math.Max(first, Tick(mythic + epic));
        uint third = Math.Max(second, Tick(mythic + epic + product));
        return ImmutableArray.Create(first, second, third, 1_000_000u);
    }

    public static ImmutableArray<uint>? ResolveWisdomThresholds(LocalHotUpdateSnapshot snapshot, ushort characterId)
    {
        if (snapshot.WisdomRates.TryGetValue("character:" + characterId, out var own)) return own.Thresholds;
        if (snapshot.AccountOfCharacter.TryGetValue(characterId, out string? account)
            && snapshot.WisdomRates.TryGetValue("account:" + account, out var byAccount)) return byAccount.Thresholds;
        if (snapshot.WisdomRates.TryGetValue("global:", out var global)) return global.Thresholds;
        return null;
    }

    /// <summary>按原始权重比例把若干非负权重缩放到 target 总量（最大余数法保证整数合计精确等于 target）。</summary>
    public static uint[] ScaleWeights(long[] weights, long target)
    {
        if (weights is null || weights.Length == 0) return [];
        long total = 0;
        foreach (long weight in weights) total += Math.Max(0, weight);
        var result = new uint[weights.Length];
        if (total <= 0 || target <= 0) return result;
        long assigned = 0;
        var remainders = new (long Rem, int Index)[weights.Length];
        for (int i = 0; i < weights.Length; i++)
        {
            long numerator = Math.Max(0, weights[i]) * target;
            result[i] = (uint)(numerator / total);
            assigned += result[i];
            remainders[i] = (numerator % total, i);
        }
        long left = target - assigned;
        foreach (var (_, index) in remainders.OrderByDescending(x => x.Rem).ThenBy(x => x.Index))
        {
            if (left <= 0) break;
            result[index]++;
            left--;
        }
        return result;
    }
}

/// <summary>热路径按 1 秒 TTL 刷新快照；本地 GM 写入后调用 Set/Invalidate 立即生效。</summary>
public static class LocalHotUpdateOverrides
{
    private static readonly object Gate = new();
    private static LocalHotUpdateSnapshot _current = LocalHotUpdateSnapshot.Empty;
    private static long _nextCheckTicks;
    private static volatile bool _dirty = true;

    /// <summary>由 Host 启动时注入：从玩家库读取 s9a1_hot_* 表。</summary>
    public static Func<LocalHotUpdateSnapshot>? Loader;

    public static LocalHotUpdateSnapshot Current
    {
        get
        {
            EnsureFresh();
            return _current;
        }
    }

    public static void Set(LocalHotUpdateSnapshot snapshot)
    {
        lock (Gate)
        {
            _current = snapshot;
            _nextCheckTicks = DateTime.UtcNow.Ticks + TimeSpan.TicksPerSecond;
            _dirty = false;
        }
    }

    public static void Invalidate() => _dirty = true;

    private static void EnsureFresh()
    {
        var loader = Loader;
        if (loader is null) return;
        if (!_dirty && DateTime.UtcNow.Ticks < _nextCheckTicks) return;
        lock (Gate)
        {
            if (!_dirty && DateTime.UtcNow.Ticks < _nextCheckTicks) return;
            try { _current = loader(); }
            catch { /* 读取失败沿用上一份快照，不影响交易与掉落主流程 */ }
            _nextCheckTicks = DateTime.UtcNow.Ticks + TimeSpan.TicksPerSecond;
            _dirty = false;
        }
    }

    private static string CharacterKey(ushort characterId)=>characterId.ToString(CultureInfo.InvariantCulture);

    /// <summary>按 角色 > 账号 > 全局 解析物品出售价覆盖；无覆盖返回 fallback。</summary>
    public static long SellPrice(uint itemId, ushort characterId, long fallback)
    {
        var snapshot=Current;
        if(snapshot.SellPrices.TryGetValue(new LocalHotSellKey("character",CharacterKey(characterId),itemId),out long value))return value;
        if(snapshot.AccountOfCharacter.TryGetValue(characterId,out string? account)
            &&snapshot.SellPrices.TryGetValue(new LocalHotSellKey("account",account.Trim(),itemId),out value))return value;
        if(snapshot.SellPrices.TryGetValue(new LocalHotSellKey("global","",itemId),out value))return value;
        return fallback;
    }

    /// <summary>按 角色 > 账号 > 全局 返回覆盖成功率（十万分比 0..100000）；无覆盖返回 -1。</summary>
    public static int UpgradeSuccessWeight(string mode, int targetLevel, ushort characterId)
    {
        var snapshot=Current;
        int level=targetLevel;
        if(snapshot.UpgradeSuccess.TryGetValue(new LocalHotUpgradeKey("character",CharacterKey(characterId),mode,level),out int value))return value;
        if(snapshot.AccountOfCharacter.TryGetValue(characterId,out string? account)
            &&snapshot.UpgradeSuccess.TryGetValue(new LocalHotUpgradeKey("account",account.Trim(),mode,level),out value))return value;
        if(snapshot.UpgradeSuccess.TryGetValue(new LocalHotUpgradeKey("global","",mode,level),out value))return value;
        return -1;
    }

    public static double EpicMultiplier(ushort characterId)
        => Current.EpicMultipliers.TryGetValue(characterId, out double value) ? value : 1d;

    public static ImmutableArray<uint>? WisdomThresholds(ushort characterId)
        => LocalHotUpdateRules.ResolveWisdomThresholds(Current, characterId);

    /// <summary>返回该角色生效的智慧引导四项概率 [史诗, 神话, 智慧产物, 未命中]；无覆盖返回 null。</summary>
    public static double[]? WisdomRatesFor(ushort characterId)
    {
        var snapshot = Current;
        if (snapshot.WisdomRates.TryGetValue("character:" + characterId, out var own)) return own.Rates.ToArray();
        if (snapshot.AccountOfCharacter.TryGetValue(characterId, out string? account)
            && snapshot.WisdomRates.TryGetValue("account:" + account, out var byAccount)) return byAccount.Rates.ToArray();
        if (snapshot.WisdomRates.TryGetValue("global:", out var global)) return global.Rates.ToArray();
        return null;
    }

    /// <summary>按 角色 > 账号 > 全局 返回该角色生效的圣者遗物箱奖励覆盖；无覆盖返回 null。</summary>
    public static LocalHotLuckyBoxOverride? LuckyBox(uint boxItemId, ushort characterId)
    {
        var snapshot=Current;
        if(snapshot.LuckyBoxes.TryGetValue(new LocalHotLuckyBoxKey("character",CharacterKey(characterId),boxItemId),out var value))return value;
        if(snapshot.AccountOfCharacter.TryGetValue(characterId,out string? account)
            &&snapshot.LuckyBoxes.TryGetValue(new LocalHotLuckyBoxKey("account",account.Trim(),boxItemId),out value))return value;
        if(snapshot.LuckyBoxes.TryGetValue(new LocalHotLuckyBoxKey("global","",boxItemId),out value))return value;
        return null;
    }
}
