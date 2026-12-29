using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DNFOrigin.Consumable;

/// <summary>
/// 一个 <c>[action type]</c> 在服务端该怎么落地。取值只描述「效果写到哪一类状态」，
/// 不描述具体数值——数值一律来自脚本参数（见 <see cref="ConsumableActionPlan"/>）。
/// </summary>
public enum ConsumableActionEffect
{
    /// <summary>不在 206 行表里（脚本没有 [action type] 或拼写未见）。</summary>
    Unmapped = 0,

    /// <summary>效果由客户端演算（坐骑、变身、投掷…），服务端只扣件/扣料。</summary>
    ClientSide = 1,

    /// <summary>把 delta 加到某个计数（scope 见 plan.Counter）。</summary>
    CounterAdd = 2,

    /// <summary>按脚本参数改计数：参数个数不同语义不同（当前只有 [legion enter count]）。</summary>
    CounterModify = 3,

    /// <summary>把计数清零（作用对象来自参数或由动作本身决定）。</summary>
    CounterReset = 4,

    /// <summary>把 id 加进单调集合（故事簿、图鉴条目、时装仓库页…）。</summary>
    Unlock = 5,

    /// <summary>已由别的发放通道实现（礼盒/合成），本表只登记归属。</summary>
    LegacyGrant = 6,

    /// <summary>已由别的解锁通道实现（选角背景）。</summary>
    LegacyUnlock = 7,

    /// <summary>已由等级通道实现（升级胶囊）。</summary>
    LegacyLevel = 8,

    /// <summary>需要另一件物品/时装/装备作为目标，目标选择回包未取证。</summary>
    RequiresTarget = 9,

    /// <summary>需要客户端窗口（兑换/变换/制作），窗口提交包未取证。</summary>
    RequiresUi = 10,

    /// <summary>需要服务端没有的子系统（自定义词条、转职、绝望之塔层数…）。</summary>
    RequiresSubsystem = 11,

    /// <summary>脚本只有 [action type] 字面，参数语义未证，一律不猜。</summary>
    Unproven = 12,
}

public enum ConsumableActionStatus
{
    /// <summary>既有代码已经按这个 action type 分派。</summary>
    Implemented = 0,

    /// <summary>本处理器新增（效果落独立计数表或宿主端口）。</summary>
    NewlyImplemented = 1,

    /// <summary>缺证据/缺子系统，拒绝而不是猜。</summary>
    Blocked = 2,
}

/// <summary>206 行之一。<see cref="Note"/> 是可审计的依据或缺什么。</summary>
public sealed record ConsumableActionRow(
    string Action,
    int Items,
    ConsumableActionEffect Effect,
    ConsumableActionStatus Status,
    string Scope,
    string Note);

/// <summary>[need material] 的一项，行号用于取证。</summary>
public sealed record ActionMaterial(uint Item, int Count, int Line);

/// <summary>
/// 一次使用的动作决策。<see cref="Counter"/>+<see cref="Key"/>+<see cref="Key2"/> 是把效果
/// 落库的唯一键；<see cref="Resets"/> 只给「按参数列表清零」的动作（次元副本）。
/// </summary>
public sealed record ConsumableActionPlan(
    string Action,
    ConsumableActionEffect Effect,
    ConsumableActionStatus Status,
    string Counter,
    long Key,
    long Key2,
    long Delta,
    uint UnlockId,
    bool Reset,
    IReadOnlyList<long> Resets,
    IReadOnlyList<ActionMaterial> Materials,
    bool Consume,
    string Detail,
    string Evidence,
    string Blocked)
{
    /// <summary>拒绝码；空串表示不是拒绝。<see cref="ConsumableActionStatus.Blocked"/> 的计划一定有码。</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>
    /// 只有「本批新实现」的计划由本层写出状态。已实现族（Legacy*）无论表里写的是什么 effect，
    /// 都必须交回既有通道，否则会出现「同一个解锁写两遍」。
    /// </summary>
    public bool Applied => Status == ConsumableActionStatus.NewlyImplemented
        && Effect is ConsumableActionEffect.CounterAdd or ConsumableActionEffect.CounterReset
            or ConsumableActionEffect.Unlock or ConsumableActionEffect.ClientSide;
}

/// <summary>灰度开关。全部默认关：关着的时候调用方保持既有行为。</summary>
public sealed record ConsumableActionOptions(
    bool EnableCounters = false,
    bool EnableUnlocks = false,
    bool EnableClientSide = false,
    bool EnableMaterials = false)
{
    public static ConsumableActionOptions Disabled => new();

    public static ConsumableActionOptions AllEnabled => new(true, true, true, true);

    public static ConsumableActionOptions FromEnvironment() => new(
        Flag("DFO_CONSUMABLE_ACTION_COUNTERS"),
        Flag("DFO_CONSUMABLE_ACTION_UNLOCKS"),
        Flag("DFO_CONSUMABLE_ACTION_CLIENTSIDE"),
        Flag("DFO_CONSUMABLE_ACTION_MATERIALS"));

    private static bool Flag(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return value is not null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// <c>[action type]</c> 的分类与参数解析。只读脚本，不碰宿主状态，同一输入永远同一结果。
/// 表在 <c>ConsumableActionTable.g.cs</c>（由 tools/gen_action_table.py 从 tsv 生成）。
/// </summary>
/// <summary>
/// 本层新增的三个拒绝码（既有 <c>ConsumableReasons</c> 没有对应语义，故单列，不改老文件）。
/// </summary>
public static class ConsumableActionReasons
{
    /// <summary>需要客户端窗口（兑换/变换/制作）而窗口提交包未取证。</summary>
    public const string RequiresUiPacket = "REJECT_REQUIRES_UI_PACKET";

    /// <summary>需要服务端不存在的子系统。</summary>
    public const string RequiresSubsystem = "REJECT_REQUIRES_SUBSYSTEM";

    /// <summary>该 action type 由既有通道（礼盒/合成/背景/胶囊/时装仓库）实现，本层不接管。</summary>
    public const string OwnedByLegacy = "OWNED_BY_LEGACY";
}

public static class ConsumableActions
{
    public const string ActionTag = "[action type]";
    public const string MaterialTag = "[need material]";

    /// <summary>计数上限：超过即视为脚本坏，拒绝而不是写出一个荒唐的数。</summary>
    public const int MaximumDelta = 1_000_000;

    private static readonly Dictionary<string, ConsumableActionRow> Table = BuildTable();

    /// <summary>无方括号变体（实测 1 行 `add monster collection piece`）与带方括号视为同一个动作。</summary>
    public static string Normalize(string? action)
    {
        var value = PvfValue.Normalize(action ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return string.Empty;
        }
        return value[0] == '[' ? value : "[" + value + "]";
    }

    public static IReadOnlyList<ConsumableActionRow> All => ConsumableActionTable.All;

    public static bool TryRow(string? action, out ConsumableActionRow row) =>
        Table.TryGetValue(Normalize(action), out row!);

    /// <summary>脚本里声明的 action type（归一化后）；没有该段则 null。</summary>
    public static string? ActionOf(PvfScript script)
    {
        var tokens = script.Tokens(ActionTag);
        return tokens.Count == 0 ? null : Normalize(tokens[0]);
    }

    /// <summary>[action type] 段里 action 字面之后的整数参数，按出现顺序。</summary>
    public static IReadOnlyList<long> ParametersOf(PvfScript script)
    {
        var tokens = script.Tokens(ActionTag);
        var values = new List<long>(Math.Max(0, tokens.Count - 1));
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = PvfValue.Normalize(tokens[i]);
            if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                values.Add(value);
            }
        }
        return values;
    }

    /// <summary>[need material] 的 (道具, 数量) 对；结构不成对就抛，绝不半懂。</summary>
    public static IReadOnlyList<ActionMaterial> MaterialsOf(PvfScript script)
    {
        var section = script.First(MaterialTag);
        if (section is null)
        {
            return Array.Empty<ActionMaterial>();
        }
        var tokens = section.Tokens();
        if (tokens.Count == 0)
        {
            return Array.Empty<ActionMaterial>();
        }
        if (tokens.Count % 2 != 0)
        {
            throw new ConsumableFormatException($"{MaterialTag} has an odd token count ({tokens.Count})", script.Path, section.Line);
        }
        var materials = new List<ActionMaterial>(tokens.Count / 2);
        for (var i = 0; i < tokens.Count; i += 2)
        {
            if (!uint.TryParse(PvfValue.Normalize(tokens[i]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var item) || item == 0)
            {
                throw new ConsumableFormatException($"{MaterialTag} item at token {i} is not a positive id", script.Path, section.Line);
            }
            if (!int.TryParse(PvfValue.Normalize(tokens[i + 1]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count <= 0)
            {
                throw new ConsumableFormatException($"{MaterialTag} count for {item} is not positive", script.Path, section.Line);
            }
            materials.Add(new ActionMaterial(item, count, section.Line));
        }
        return materials;
    }

    /// <summary>
    /// 把一件 <c>[waste]</c> 的 action type 解析成计划。返回 null 表示「脚本没有 action type」，
    /// 调用方保持既有 ConsumeOnly 行为。Blocked 的计划不消费、不写任何状态。
    /// </summary>
    public static ConsumableActionPlan? Plan(PvfScript script, ConsumableUseRequest request)
    {
        ArgumentNullException.ThrowIfNull(script);

        var action = ActionOf(script);
        if (action is null)
        {
            return null;
        }
        var section = script.First(ActionTag)!;
        var evidence = $"{script.Path}:{section.Line}";
        var parameters = ParametersOf(script);
        var materials = MaterialsOf(script);

        if (!TryRow(action, out var row))
        {
            return BlockedPlan(action, ConsumableActionEffect.Unmapped, evidence,
                materials, ConsumableReasons.UnknownType, "action type 不在 206 行表内");
        }

        switch (row.Status)
        {
            case ConsumableActionStatus.Blocked:
                return BlockedPlan(action, row.Effect, evidence, materials, BlockReason(row.Effect), row.Note);

            case ConsumableActionStatus.Implemented:
                // 已由别的通道（礼盒/合成/背景/胶囊）实现：本处理器不接管，也不消费。
                return new ConsumableActionPlan(action, row.Effect, row.Status, "-", 0, 0, 0, 0, false,
                    Array.Empty<long>(), materials, false, row.Note, evidence, string.Empty)
                {
                    Code = ConsumableActionReasons.OwnedByLegacy,
                };
        }

        switch (action)
        {
            // ---- 计数：一条参数就是增量 ----
            case "[add mileage]":
                return Counter(action, row, "mileage", 0, 0, Single(script, section.Line, parameters), materials, evidence, "里程点数 +delta（账号维度）");

            case "[add fatigue mileage]":
                return Counter(action, row, "fatigue", 0, 0, Single(script, section.Line, parameters), materials, evidence, "疲劳点数 +delta（角色维度）");

            case "[battle pass exp up]":
                return Counter(action, row, "pass_exp", 0, 0, Single(script, section.Line, parameters), materials, evidence, "探险日志经验 +delta（账号维度）");

            // ---- 计数：param0 是键，param1 是增量（缺省 1） ----
            case "[add dungeon special reward count]":
                return Counter(action, row, "dungeon", First(script, section.Line, parameters), 0, SecondOrOne(parameters), materials, evidence,
                    $"副本 {First(script, section.Line, parameters)} 特殊奖励次数 +{SecondOrOne(parameters)}");

            case "[add raid weekly count]":
                if (parameters.Count > 1 && parameters[1] != 0)
                {
                    // 10316229 实测 `6 0`：第二参出现但恒 0，语义未定 ⇒ 非 0 时拒绝而不是猜。
                    return BlockedPlan(action, row.Effect, evidence, materials, ConsumableReasons.UnknownStructure,
                        $"param1={parameters[1]} 非 0，raid 次数第二参语义未证（实测样本恒 0）");
                }
                return Counter(action, row, "raid_week", First(script, section.Line, parameters), 0, 1, materials, evidence,
                    $"raid {First(script, section.Line, parameters)} 每周次数 +1");

            case "[add monster collection piece]":
            {
                var entry = First(script, section.Line, parameters);
                var pieces = SecondOrOne(parameters);
                return new ConsumableActionPlan(action, ConsumableActionEffect.CounterAdd, row.Status,
                    "monster_collection", entry, 0, pieces, 0, false, Array.Empty<long>(), materials, true,
                    $"图鉴条目 {entry} 碎片 +{pieces}", evidence, string.Empty);
            }

            // ---- 计数：按参数个数区分重置/追加 ----
            case "[legion enter count]":
                if (parameters.Count >= 3)
                {
                    return new ConsumableActionPlan(action, ConsumableActionEffect.CounterAdd, row.Status,
                        "legion", parameters[0], parameters[1], parameters[2], 0, false, Array.Empty<long>(), materials, true,
                        $"军团 {parameters[0]} 类别 {parameters[1]} 次数 +{parameters[2]}（10335295 `0 3 1`）", evidence, string.Empty);
                }
                return new ConsumableActionPlan(action, ConsumableActionEffect.CounterReset, row.Status,
                    "legion", parameters.Count > 0 ? parameters[0] : 0, 0, 0, 0, true, Array.Empty<long>(), materials, true,
                    "军团入场/奖励次数清零（10335283 `0 0`，名称即「初始化券」）", evidence, string.Empty);

            case "[outrage of storm add reward count]":
                return new ConsumableActionPlan(action, ConsumableActionEffect.CounterReset, row.Status,
                    "storm", 0, 0, 0, 0, true, Array.Empty<long>(), materials, true,
                    "风暴逆鳞角色奖励次数清零（10335644 名「角色奖励初始化券」，段内无参数）", evidence, string.Empty);

            case "[init dimension dungeon count]":
            {
                if (parameters.Count == 0)
                {
                    return BlockedPlan(action, row.Effect, evidence, materials, ConsumableReasons.UnknownStructure,
                        "参数为空：没有要清零的副本 id");
                }
                var resets = parameters.Where(p => p > 0).Distinct().ToArray();
                if (resets.Length == 0)
                {
                    return BlockedPlan(action, row.Effect, evidence, materials, ConsumableReasons.UnknownStructure,
                        "参数里没有正的副本 id");
                }
                return new ConsumableActionPlan(action, ConsumableActionEffect.CounterReset, row.Status,
                    "dungeon", 0, 0, 0, 0, true, resets, materials, true,
                    $"次元副本次数清零：{string.Join(",", resets)}", evidence, string.Empty);
            }

            // ---- 单调解锁 ----
            case "[story book]":
            {
                var book = First(script, section.Line, parameters);
                if (book <= 0 || book > uint.MaxValue)
                {
                    return BlockedPlan(action, row.Effect, evidence, materials, ConsumableReasons.UnknownStructure,
                        $"故事簿 id {book} 越界");
                }
                return new ConsumableActionPlan(action, ConsumableActionEffect.Unlock, row.Status,
                    "story_book", 0, 0, 0, (uint)book, false, Array.Empty<long>(), materials, true,
                    $"故事簿 {(uint)book} 解锁", evidence, string.Empty);
            }

            // ---- 纯客户端表现，但服务端必须扣件（必要时扣料） ----
            case "[riding]":
            case "[ridable item]":
            {
                var ride = First(script, section.Line, parameters);
                var duration = parameters.Count > 1 ? parameters[1] : 0;
                return new ConsumableActionPlan(action, ConsumableActionEffect.ClientSide, row.Status,
                    "-", ride, 0, duration, 0, false, Array.Empty<long>(), materials, true,
                    duration > 0 ? $"坐骑 {ride} 持续 {duration}ms（客户端表现）" : $"坐骑 {ride} 启用（客户端表现）",
                    evidence, string.Empty);
            }
        }

        // 表说「新实现」但没有分支 = 生成器与解析器不同步，必须响而不是静默通过。
        return BlockedPlan(action, row.Effect, evidence, materials, ConsumableReasons.UnknownStructure,
            "表标记为新实现但解析器没有分支（生成器/解析器不同步）");
    }

    private static ConsumableActionPlan Counter(
        string action, ConsumableActionRow row, string counter, long key, long key2, long delta,
        IReadOnlyList<ActionMaterial> materials, string evidence, string detail) =>
        new(action, ConsumableActionEffect.CounterAdd, row.Status, counter, key, key2, delta, 0, false,
            Array.Empty<long>(), materials, true, detail, evidence, string.Empty);

    private static ConsumableActionPlan BlockedPlan(
        string action, ConsumableActionEffect effect, string evidence, IReadOnlyList<ActionMaterial> materials,
        string reason, string detail) =>
        new(action, effect, ConsumableActionStatus.Blocked, "-", 0, 0, 0, 0, false, Array.Empty<long>(),
            materials, false, $"{reason}: {detail}", evidence, $"{reason}: {detail}")
        {
            Code = reason,
        };

    private static string BlockReason(ConsumableActionEffect effect) => effect switch
    {
        ConsumableActionEffect.RequiresTarget => ConsumableReasons.RequiresTarget,
        ConsumableActionEffect.RequiresUi => ConsumableActionReasons.RequiresUiPacket,
        ConsumableActionEffect.RequiresSubsystem => ConsumableActionReasons.RequiresSubsystem,
        _ => ConsumableReasons.UnknownStructure,
    };

    private static long Single(PvfScript script, int line, IReadOnlyList<long> parameters)
    {
        if (parameters.Count == 0)
        {
            throw new ConsumableFormatException("action type needs a delta parameter", script.Path, line);
        }
        var delta = parameters[0];
        if (delta <= 0 || delta > MaximumDelta)
        {
            throw new ConsumableFormatException($"delta {delta} outside 1..{MaximumDelta}", script.Path, line);
        }
        return delta;
    }

    private static long First(PvfScript script, int line, IReadOnlyList<long> parameters)
    {
        if (parameters.Count == 0)
        {
            throw new ConsumableFormatException("action type needs a key parameter", script.Path, line);
        }
        return parameters[0];
    }

    private static long SecondOrOne(IReadOnlyList<long> parameters) =>
        parameters.Count > 1 && parameters[1] > 0 ? parameters[1] : 1;

    /// <summary>
    /// 宿主唯一入口：先让既有的胶囊/增幅券分支决策，再落到 action type 层。
    /// 顺序不能反——胶囊走 SetProgress，增幅券必须「不消费只提示」，两者都不能被计数层截走。
    /// </summary>
    public static ConsumableActionDecision Route(
        PvfScript script,
        ConsumableUseRequest request,
        ConsumableOptions specialOptions,
        IConsumableLevelFacts facts,
        DateTimeOffset now,
        ConsumableActionOptions actionOptions)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(specialOptions);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(actionOptions);

        var special = ConsumableDispatcher.Dispatch(script, request, specialOptions, facts, now);
        if (special.Route != ConsumableRoute.Original)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Original, special, null, special.Detail);
        }

        ConsumableActionPlan? plan;
        try
        {
            plan = Plan(script, request);
        }
        catch (ConsumableFormatException ex)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Blocked, special, null, ex.Message);
        }
        if (plan is null)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Original, special, null, "no [action type]");
        }
        if (plan.Status == ConsumableActionStatus.Blocked)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Blocked, special, plan, plan.Detail);
        }
        if (!plan.Applied)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Legacy, special, plan, plan.Detail);
        }
        var enabled = plan.Effect switch
        {
            ConsumableActionEffect.CounterAdd or ConsumableActionEffect.CounterReset => actionOptions.EnableCounters,
            ConsumableActionEffect.Unlock => actionOptions.EnableUnlocks,
            ConsumableActionEffect.ClientSide => actionOptions.EnableClientSide,
            _ => false,
        };
        if (!enabled)
        {
            return new ConsumableActionDecision(ConsumableActionRoute.Original, special, plan, "action layer switch is off");
        }
        return new ConsumableActionDecision(ConsumableActionRoute.Action, special, plan, plan.Detail);
    }

    private static Dictionary<string, ConsumableActionRow> BuildTable()
    {
        var table = new Dictionary<string, ConsumableActionRow>(ConsumableActionTable.All.Length, StringComparer.Ordinal);
        foreach (var row in ConsumableActionTable.All)
        {
            // 无方括号变体与带方括号的语义相同，归一化后只保留先出现（件数更大）的一行。
            table.TryAdd(Normalize(row.Action), row);
        }
        return table;
    }
}

/// <summary>一个 op44 请求该归谁处理。</summary>
public enum ConsumableActionRoute
{
    /// <summary>不是 action type 类，或开关全关：调用方保持既有行为。</summary>
    Original = 0,

    /// <summary>由本层写出（计数/解锁/纯客户端 + 扣料）。</summary>
    Action = 1,

    /// <summary>已由既有通道实现（礼盒/合成/背景/胶囊/时装仓库），交回原路径。</summary>
    Legacy = 2,

    /// <summary>缺证据/缺子系统：拒绝，不消费。</summary>
    Blocked = 3,
}

/// <summary><see cref="ConsumableActions.Route"/> 的结果：既有特殊分支与本层一次性给出。</summary>
public sealed record ConsumableActionDecision(
    ConsumableActionRoute Route,
    ConsumableDispatch Special,
    ConsumableActionPlan? Plan,
    string Detail)
{
    public bool Consume => Route == ConsumableActionRoute.Action && Plan?.Consume == true;
}

/// <summary>
/// 效果写出的唯一出口。宿主用独立 SQLite 实现（见 ConsumableActions.sql），
/// 离线自测用 <see cref="InMemoryConsumableActionPort"/>。
/// </summary>
public interface IConsumableActionPort
{
    /// <summary>加计数并返回加完之后的值；同 idempotencyKey 重放必须返回原值且不再累加。</summary>
    long AddCounter(string counter, long accountId, long characterId, long key, long key2, long delta, string idempotencyKey);

    /// <summary>清零；<paramref name="key"/> 为 0 表示该 counter 下该角色的全部键。</summary>
    long ResetCounter(string counter, long accountId, long characterId, long key, string idempotencyKey);

    /// <summary>把一个 id 加进单调集合，返回是否是新解锁。</summary>
    bool Unlock(string counter, long accountId, long characterId, uint id, string idempotencyKey);

    /// <summary>扣 [need material]；不足时返回 false，调用方必须整体放弃。</summary>
    bool TryConsumeMaterials(IReadOnlyList<ActionMaterial> materials, long accountId, long characterId, string idempotencyKey);
}

public sealed record ConsumableActionOutcome(
    ConsumableStatus Status,
    string Reason,
    string Detail,
    string Evidence,
    bool Consumed,
    bool NewUnlock = false,
    long CounterValue = 0);

/// <summary>
/// 计划 → 端口写入。顺序固定：先校验（已由 Plan 完成），再扣料，再写计数/解锁。
/// 任一步失败返回 Rejected，不留半截状态（扣料失败时计数尚未写）。
/// </summary>
public sealed class ConsumableActionApplier
{
    private readonly IConsumableActionPort _port;
    private readonly ConsumableActionOptions _options;

    public ConsumableActionApplier(IConsumableActionPort port, ConsumableActionOptions options)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public ConsumableActionOutcome Apply(ConsumableActionPlan plan, ConsumableUseRequest request)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);

        if (plan.Status == ConsumableActionStatus.Blocked)
        {
            return new ConsumableActionOutcome(ConsumableStatus.Rejected,
                plan.Code.Length > 0 ? plan.Code : ConsumableReasons.UnknownStructure,
                plan.Detail, plan.Evidence, Consumed: false);
        }
        if (!plan.Applied)
        {
            // 已实现族或纯登记：本层不接管，交给既有通道（不消费、不写状态）。
            return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableActionReasons.OwnedByLegacy,
                plan.Detail, plan.Evidence, Consumed: false);
        }
        if (plan.Effect == ConsumableActionEffect.CounterAdd && !_options.EnableCounters)
        {
            return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.FeatureDisabled,
                "DFO_CONSUMABLE_ACTION_COUNTERS is off", plan.Evidence, Consumed: false);
        }
        if (plan.Effect == ConsumableActionEffect.CounterReset && !_options.EnableCounters)
        {
            return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.FeatureDisabled,
                "DFO_CONSUMABLE_ACTION_COUNTERS is off", plan.Evidence, Consumed: false);
        }
        if (plan.Effect == ConsumableActionEffect.Unlock && !_options.EnableUnlocks)
        {
            return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.FeatureDisabled,
                "DFO_CONSUMABLE_ACTION_UNLOCKS is off", plan.Evidence, Consumed: false);
        }
        if (plan.Effect == ConsumableActionEffect.ClientSide && !_options.EnableClientSide)
        {
            return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.FeatureDisabled,
                "DFO_CONSUMABLE_ACTION_CLIENTSIDE is off", plan.Evidence, Consumed: false);
        }

        if (plan.Materials.Count > 0)
        {
            if (!_options.EnableMaterials)
            {
                // 有料不扣就等于白送，宁可不做。
                return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.FeatureDisabled,
                    "item needs [need material] but DFO_CONSUMABLE_ACTION_MATERIALS is off", plan.Evidence, Consumed: false);
            }
            if (!_port.TryConsumeMaterials(plan.Materials, request.AccountId, request.CharacterId, request.IdempotencyKey))
            {
                return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.GrantFailed,
                    "material cost not covered by the inventory", plan.Evidence, Consumed: false);
            }
        }

        switch (plan.Effect)
        {
            case ConsumableActionEffect.Unlock:
            {
                var fresh = _port.Unlock(plan.Counter, request.AccountId, request.CharacterId, plan.UnlockId, request.IdempotencyKey);
                return new ConsumableActionOutcome(ConsumableStatus.Applied, ConsumableReasons.Applied,
                    plan.Detail, plan.Evidence, Consumed: true, NewUnlock: fresh);
            }

            case ConsumableActionEffect.CounterReset:
            {
                if (plan.Resets.Count == 0)
                {
                    _port.ResetCounter(plan.Counter, request.AccountId, request.CharacterId, plan.Key, request.IdempotencyKey);
                }
                else
                {
                    foreach (var key in plan.Resets)
                    {
                        _port.ResetCounter(plan.Counter, request.AccountId, request.CharacterId, key, request.IdempotencyKey);
                    }
                }
                return new ConsumableActionOutcome(ConsumableStatus.Applied, ConsumableReasons.Applied,
                    plan.Detail, plan.Evidence, Consumed: true);
            }

            case ConsumableActionEffect.CounterAdd:
            {
                var value = _port.AddCounter(plan.Counter, request.AccountId, request.CharacterId,
                    plan.Key, plan.Key2, plan.Delta, request.IdempotencyKey);
                return new ConsumableActionOutcome(ConsumableStatus.Applied, ConsumableReasons.Applied,
                    plan.Detail, plan.Evidence, Consumed: true, CounterValue: value);
            }

            case ConsumableActionEffect.ClientSide:
                // 表现由客户端完成；服务端只完成扣件（+扣料），不再写状态。
                return new ConsumableActionOutcome(ConsumableStatus.Applied, ConsumableReasons.ClientSide,
                    plan.Detail, plan.Evidence, Consumed: true);

            default:
                return new ConsumableActionOutcome(ConsumableStatus.Rejected, ConsumableReasons.UnknownStructure,
                    $"effect {plan.Effect} has no writer", plan.Evidence, Consumed: false);
        }
    }
}

/// <summary>离线自测用的内存端口：每个 counter 一张表，重放键去重。</summary>
public sealed class InMemoryConsumableActionPort : IConsumableActionPort
{
    private readonly Dictionary<string, SortedDictionary<(long Character, long Key, long Key2), long>> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<uint>> _unlocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _replies = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, long> _stock = new();

    public int MaterialCalls { get; private set; }

    public void Give(uint item, long count) => _stock[item] = _stock.TryGetValue(item, out var have) ? have + count : count;

    public long StockOf(uint item) => _stock.TryGetValue(item, out var have) ? have : 0;

    public IReadOnlyCollection<uint> Unlocked(string counter) =>
        _unlocks.TryGetValue(counter, out var set) ? set : Array.Empty<uint>();

    public long CounterOf(string counter, long character, long key, long key2 = 0) =>
        _counters.TryGetValue(counter, out var map) && map.TryGetValue((character, key, key2), out var value) ? value : 0;

    public long AddCounter(string counter, long accountId, long characterId, long key, long key2, long delta, string idempotencyKey)
    {
        var replayKey = $"add:{counter}:{characterId}:{key}:{key2}:{idempotencyKey}";
        if (_replies.TryGetValue(replayKey, out var remembered))
        {
            return remembered;
        }
        if (!_counters.TryGetValue(counter, out var map))
        {
            _counters[counter] = map = new SortedDictionary<(long, long, long), long>();
        }
        var id = (characterId, key, key2);
        var value = checked((map.TryGetValue(id, out var have) ? have : 0) + delta);
        map[id] = value;
        _replies[replayKey] = value;
        return value;
    }

    public long ResetCounter(string counter, long accountId, long characterId, long key, string idempotencyKey)
    {
        var replayKey = $"reset:{counter}:{characterId}:{key}:{idempotencyKey}";
        if (_replies.TryGetValue(replayKey, out var remembered))
        {
            return remembered;
        }
        if (_counters.TryGetValue(counter, out var map))
        {
            var targets = key == 0
                ? map.Keys.Where(k => k.Character == characterId).ToArray()
                : map.Keys.Where(k => k.Character == characterId && k.Key == key).ToArray();
            foreach (var target in targets)
            {
                map[target] = 0;
            }
        }
        _replies[replayKey] = 0;
        return 0;
    }

    public bool Unlock(string counter, long accountId, long characterId, uint id, string idempotencyKey)
    {
        if (!_unlocks.TryGetValue(counter, out var set))
        {
            _unlocks[counter] = set = new HashSet<uint>();
        }
        return set.Add(id);
    }

    public bool TryConsumeMaterials(IReadOnlyList<ActionMaterial> materials, long accountId, long characterId, string idempotencyKey)
    {
        MaterialCalls++;
        foreach (var material in materials)
        {
            if (StockOf(material.Item) < material.Count)
            {
                return false;
            }
        }
        foreach (var material in materials)
        {
            _stock[material.Item] = StockOf(material.Item) - material.Count;
        }
        return true;
    }
}
