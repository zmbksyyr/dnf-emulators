// DNFOrigin.Consumable — 礼包 / 随机 / 任务 / 传送 / 其他 类 stackable（14 种）
//
// 为什么是一个新文件而不是改 ConsumableTypeTable.g.cs：
//   那张表是生成物（79 行），任何手改都会在下次生成时丢掉；本文件是它的**补充表**，
//   记录 14 个在原表里被判成 Reject / Unknown / ClientSide 但实际语义已经读通的类型。
//   零改动既有文件 ⇒ 与其它 agent 的工作互不冲突。
//
// 证据面（全部来自 PVF 原文，导出件在 work/evidence/pvfx14/，943 份样本）：
//   每个解析器都在类型注释里写明「段名 → 语义 → 出处路径」；
//   文档 work/evidence/itemtypes_boxes_teleport.md 给出逐类型统计与反例。
//
// 边界：本文件只做「这个道具被使用时，服务端该发什么 / 该扣不扣 / 该交给谁」的判定，
//   不写库、不发包、不接任何宿主类型（宿主适配层只读 ExtraUseOutcome）。

using System;
using System.Collections.Generic;
using System.Linq;

namespace DNFOrigin.Consumable.Extra;

/// <summary>本批 14 个 stackable type。</summary>
public enum ExtraTypeFamily
{
    AvatarGift = 0,              // [avatar gift]              时装兑换券
    RandomRewardItem = 1,        // [random reward item]       爆竹/礼花：按权重随机发一件（或只播动画）
    GroupedRandomBox = 2,        // [grouped random box]       s/a/b/d 分组 + 组权重 + 组内权重
    GetItemUseAction = 3,        // [getitem use action]       获得即用（拿到就转换）
    QuestReceive = 4,            // [quest receive]            任务领取道具
    AchievementItem = 5,         // [achievement item]         成就进度/积分
    RandomDisguise = 6,          // [random disguise]          随机变身（怪物/宠物皮肤）
    TeleportPotion = 7,          // [teleport potion]          传送药水（与土罐移动药水同机制）
    WasteInstantItem = 8,        // [waste instant item]       即时消耗
    AutoUseSpecialBuff = 9,      // [auto use special buff]    自动特殊 buff
    UnlimitedTownAndDungeon = 10,// [unlimited town and dungeon] 副职业提取材料（城镇+副本通用）
    CoupleRoomItem = 11,         // [couple room item]         情侣房装饰
    GuildContents = 12,          // [guild contents]           公会内容素材
    RouletteBuff = 13,           // [roulette buff]            轮盘 buff 券
}

/// <summary>判定结论。与既有 <see cref="ConsumableStrategy"/> 并行，不覆盖它。</summary>
public enum ExtraVerdict
{
    /// <summary>脚本里点名了要发的东西：按权重抽，事务内扣 1 + 发放。</summary>
    Grant = 0,

    /// <summary>扣 1 + 成功回执；效果由客户端 PVF 或另一个子系统的后续包完成。</summary>
    ConsumeOnly = 1,

    /// <summary>扣 1 + 回执 + 把脚本里的参数交给宿主子系统（任务/成就/变身/家园…）。</summary>
    NeedsService = 2,

    /// <summary>不该被“使用”：回稳定错误码，不扣不发。</summary>
    Reject = 3,

    /// <summary>结构读通了但缺依赖（表 / 子系统），失败关闭并写明缺什么。</summary>
    Blocked = 4,
}

public enum ExtraRejectCode
{
    None = 0,
    ItemNotUsable = 1,
    RequiresTarget = 2,
    RequiresQuestService = 3,
    RequiresService = 4,
    UnknownStructure = 5,
    MissingTable = 6,
}

/// <summary>宿主要执行的一件事（NeedsService 时非空）。</summary>
public enum ExtraIntentKind
{
    None = 0,
    AvatarGiftExchange = 1,   // 打开时装兑换：GiftType 决定档次
    QuestAccept = 2,          // 接受 QuestIndex 号任务
    AchievementProgress = 3,  // 成就 AchievementId +AchievementAmount
    Disguise = 4,             // 变身 Candidates 之一，持续 Seconds
    Teleport = 5,             // 位移到 Destinations 之一（城镇内）
    Buff = 6,                 // 施加 BuffIndices，持续 BuffDurationMs
    RealEstate = 7,           // 家园点数 +RealEstatePoints（Mode=脚本 action type 参数）
    RelicAcquire = 8,         // 获得即用：转换成 RelicIndex 号遗物
}

/// <summary>
/// 一次使用的完整结论。
/// <para><see cref="Payload"/> 是族相关的强类型读数（见各 Rule 记录），宿主可直接强转。</para>
/// </summary>
public sealed record ExtraUseOutcome(
    ExtraVerdict Verdict,
    ExtraTypeFamily Family,
    string Type,
    ExtraRejectCode Reject,
    string Reason,
    IReadOnlyList<ItemGrant> Grants,
    bool Consumed,
    ExtraIntentKind Intent,
    object? Payload,
    IReadOnlyList<string> Notes,
    string Evidence)
{
    public bool Applied => Verdict is ExtraVerdict.Grant or ExtraVerdict.ConsumeOnly or ExtraVerdict.NeedsService;
}


public sealed class ExtraOptions
{
    /// <summary>DFO_CONSUMABLE_EXTRA_REWARD=1 —— [random reward item] / [grouped random box] 发放。</summary>
    public bool EnableRewardGrant { get; init; }

    /// <summary>DFO_CONSUMABLE_EXTRA_CONSUME=1 —— 扣 1 + 回执族（时装券 / 传送 / 即时消耗 / 变身 / 任务 / 成就）。</summary>
    public bool EnableConsume { get; init; }

    /// <summary>
    /// [teleport potion] 上 `[unlimited waste] 1` 时是否不扣数量。
    /// 证据等级 E0：段名直译「无限消耗」，且该件同时是 `[stack limit] 1` + `[usable period]`，
    /// 按每用一次扣 1 会在第一次使用后就把它用光，与「无限」矛盾；37 件里只有 1 件带这个段。
    /// 默认 true；置 false 可回到「一律扣 1」做对照。
    /// </summary>
    public bool HonorUnlimitedWaste { get; init; } = true;

    /// <summary>
    /// [grouped random box] 某组的首字段为 0 时的发放次数。
    /// 证据等级 E0：12 份样本里首字段只出现 0/1（`[s group] 0 …` 见 chn_490705904.stk），
    /// 与 `[booster info]` 的「先发几件」同构 ⇒ 按发放次数解；0 若真的当 0 件，
    /// 玩家抽中该组就什么也得不到，与 `[group rate]` 为该组留的权重矛盾 ⇒ 下限取 1。
    /// </summary>
    public int MinimumGroupSlots { get; init; } = 1;

    public static ExtraOptions Disabled { get; } = new();
}

// ─────────────────────────────────────────────────────────────────────────────
// 各族的强类型读数
// ─────────────────────────────────────────────────────────────────────────────

public sealed record AvatarGiftRule(int GiftType, string Tier, int Line);

/// <summary>一行 `index weight itemId ani...`（ani 段长度 2 或 3，见 490006626）。</summary>
public sealed record RewardRow(int Index, int Weight, uint ItemId, IReadOnlyList<string> Animations, int Line);

/// <summary>[chn random image percent] 全表。ItemId==0 表示该行只播动画、不发东西（原文写作 -1）。</summary>
public sealed record RandomRewardRule(IReadOnlyList<RewardRow> Rows, long Scale, int Line)
{
    public long TotalWeight => Rows.Sum(r => (long)r.Weight);
    public int GrantableRows => Rows.Count(r => r.ItemId != 0);
}

public sealed record GroupedBoxRow(uint ItemId, long Weight, int Count, int Flag, int Line);

/// <summary>一个子组（[s group]/[a group]/…）：首字段=发放次数，之后是四元组。</summary>
public sealed record GroupedBoxGroup(string Tag, int Slots, IReadOnlyList<GroupedBoxRow> Rows, long Rate, int Line)
{
    public long TotalWeight => Rows.Sum(r => r.Weight);
}

public sealed record GroupedBoxRule(IReadOnlyList<GroupedBoxGroup> Groups, IReadOnlyList<(uint Item, int Count)> SealingRemoval, int Line)
{
    public long TotalRate => Groups.Sum(g => g.Rate);
}

public sealed record GetItemUseActionRule(string ActionType, int RelicIndex, string? Channel, int Line);

public sealed record QuestReceiveRule(int QuestIndex, int TypeParameter, int Line);

public sealed record AchievementRule(string ActionType, int Mode, int AchievementId, int Amount, bool UsesActionPacket, int Line);

public sealed record DisguiseCandidate(uint Monster, int? Seconds, int Line);

/// <summary>
/// [random disguise] 读数。
/// <para><see cref="Categories"/> 是**允许的变身种类集合**（`monster` / `creature`），不是逐候选对齐的列表：
/// 反例 chn_490707459.stk 有 63 个 `monster` 而 [int data] 只有 54 对；chn_490025696.stk 是 2 个 `monster` 对 1 对。
/// 所以只做「集合内每个值都是已知种类」的校验，不要求条数相等。</para>
/// </summary>
public sealed record RandomDisguiseRule(IReadOnlyList<DisguiseCandidate> Candidates, IReadOnlyList<string> Categories, bool Reusable, bool Unlimited, IReadOnlyList<string> Appendage, int Line);

public sealed record TeleportPotionRule(IReadOnlyList<int> Destinations, string? ExpertType, bool UnlimitedWaste, bool RequiresAlchemist, int Line);

public sealed record WasteInstantRule(string? ActionType, int InstantParameter, int? RealEstateMode, int? RealEstatePoints, bool UsesActionPacket, int Line);

public sealed record AutoUseBuffRule(IReadOnlyList<int> BuffIndices, int DurationMs, string Target, int Line);

public sealed record UnlimitedTownDungeonRule(string? ExpertType, string? ExpertJob, int ExtractionAmount, int Line);

public sealed record CoupleRoomItemRule(IReadOnlyList<(uint Item, int Count)> CraftCost, IReadOnlyList<string> DecorateStats, int Line);

public sealed record GuildContentsRule(int ContentIndex, int SecondParameter, int Line)
{
    public bool Invisible { get; init; }
}

public sealed record RouletteBuffRule(int Line);

// ─────────────────────────────────────────────────────────────────────────────
// 解析 + 判定
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// 14 个类型的解析器与判定。每个入口返回 <see cref="ExtraUseOutcome"/>，永不抛异常
/// （结构读不通 ⇒ Blocked/UnknownStructure，绝不半懂地扣道具）。
/// </summary>
public static class ExtraConsumables
{
    public static readonly string[] Types =
    {
        "[avatar gift]", "[random reward item]", "[grouped random box]", "[getitem use action]",
        "[quest receive]", "[achievement item]", "[random disguise]", "[teleport potion]",
        "[waste instant item]", "[auto use special buff]", "[unlimited town and dungeon]",
        "[couple room item]", "[guild contents]", "[roulette buff]",
    };

    /// <summary>[string data] 的全部取值（112 份样本统计：monster 1545、creature 40、npc 27）。</summary>
    private static readonly HashSet<string> KnownDisguiseCategories = new(StringComparer.Ordinal)
    {
        "monster", "creature", "npc",
    };

    private static readonly Dictionary<string, ExtraTypeFamily> FamilyByType =
        Types.Select((t, i) => (t, f: (ExtraTypeFamily)i)).ToDictionary(x => x.t, x => x.f, StringComparer.Ordinal);

    public static bool Handles(string? type) => type is not null && FamilyByType.ContainsKey(type);

    


    public static ExtraUseOutcome? Use(PvfScript script, int count, IRandomSource random, ExtraOptions options)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(options);

        // 不用 PvfScript.TypeValue()：它按制表符切词，导出的 .stk 文本是空格分隔，会把
        // `[quest receive]` 0 当成一个 token 而读不到类型。本模块自带 SplitQuoted，两种输入都认。
        var type = TypeOf(script);
        if (type is null || !FamilyByType.TryGetValue(type, out var family))
        {
            return null;
        }
        if (count <= 0)
        {
            return Block(family, type, ExtraRejectCode.UnknownStructure, ConsumableReasons.BadCount,
                Array.Empty<ItemGrant>(), null, ExtraIntentKind.None, Array.Empty<string>(), $"{script.Path}:1", "count must be >= 1");
        }

        try
        {
            return family switch
            {
                ExtraTypeFamily.AvatarGift => AvatarGift(script, count, options),
                ExtraTypeFamily.RandomRewardItem => RandomReward(script, count, random, options),
                ExtraTypeFamily.GroupedRandomBox => GroupedBox(script, count, random, options),
                ExtraTypeFamily.GetItemUseAction => GetItemUseAction(script),
                ExtraTypeFamily.QuestReceive => QuestReceive(script),
                ExtraTypeFamily.AchievementItem => Achievement(script),
                ExtraTypeFamily.RandomDisguise => RandomDisguise(script, random),
                ExtraTypeFamily.TeleportPotion => Teleport(script, count, options),
                ExtraTypeFamily.WasteInstantItem => WasteInstant(script, count, options),
                ExtraTypeFamily.AutoUseSpecialBuff => AutoUseBuff(script, count, options),
                ExtraTypeFamily.UnlimitedTownAndDungeon => UnlimitedTownDungeon(script),
                ExtraTypeFamily.CoupleRoomItem => CoupleRoom(script),
                ExtraTypeFamily.GuildContents => GuildContents(script),
                ExtraTypeFamily.RouletteBuff => Roulette(script),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ConsumableFormatException or FormatException or OverflowException or InvalidOperationException)
        {
            return Block(family, type, ExtraRejectCode.UnknownStructure, ConsumableReasons.UnknownStructure,
                Array.Empty<ItemGrant>(), null, ExtraIntentKind.None, Array.Empty<string>(), $"{script.Path}:{Line(script, family)}", ex.Message);
        }
    }

    // ── [avatar gift] 时装兑换券 ────────────────────────────────────────────
    //
    // PVF: stackable/490038001/chn_490038215.stk:33  [avatar gift type] 6
    // 98/99 份样本里全部只有这一个段 + 元数据，没有任何 item 载荷（无 [booster info]/[package data]/[booster select category]）。
    // 档位与商品名 1:1 对应（统计见文档）：
    //   1,2 → 未命名券；3 → 普通装扮兑换券；4 → 高级装扮兑换券(7天)；5 → 未命名；
    //   6 → 高级装扮兑换券；9 → 稀有装扮兑换券
    // ⇒ 使用只负责「扣 1 + 回执」，真正的时装挑选在客户端时装界面 + 时装子系统（Cn115Avatar*）完成。
    private static ExtraUseOutcome AvatarGift(PvfScript script, int count, ExtraOptions options)
    {
        var section = Find(script, "[avatar gift type]")
            ?? throw new ConsumableFormatException("[avatar gift type] missing", script.Path, 1);
        var giftType = Int(Tokens(section).FirstOrDefault())
            ?? throw new ConsumableFormatException("[avatar gift type] unreadable", script.Path, section.Line);

        var tier = giftType switch
        {
            1 or 2 or 5 => "unnamed",
            3 => "normal",
            4 => "advanced-7d",
            6 => "advanced",
            9 => "rare",
            _ => "unmapped",
        };
        var notes = new List<string>
        {
            "no item payload in script: 98/99 samples carry only [avatar gift type] + metadata",
            "the avatar pick itself is rendered client-side; host must apply the exchange through the avatar subsystem",
        };
        if (tier == "unmapped")
        {
            // 读到没见过的档位：不猜，失败关闭。
            return new ExtraUseOutcome(ExtraVerdict.Blocked, ExtraTypeFamily.AvatarGift, "[avatar gift]", ExtraRejectCode.MissingTable,
                ConsumableReasons.UnknownStructure, Array.Empty<ItemGrant>(), false, ExtraIntentKind.None,
                new AvatarGiftRule(giftType, tier, section.Line), notes, $"{script.Path}:{section.Line}");
        }

        if (!options.EnableConsume)
        {
            return SwitchOff(ExtraTypeFamily.AvatarGift, "[avatar gift]", section.Line, script.Path);
        }
        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.AvatarGift, "[avatar gift]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), true, ExtraIntentKind.AvatarGiftExchange,
            new AvatarGiftRule(giftType, tier, section.Line), notes, $"{script.Path}:{section.Line}");
    }

    // ── [random reward item] 爆竹 / 礼花 ───────────────────────────────────
    //
    // PVF: stackable/490006001/chn_490006499.stk（导出件 :46）  [chn random image percent]
    //        0 98000 490006513 <ani> <ani>
    //        1  2000 490006501 <ani> <ani>
    // 行文法：index weight itemId ani...（ani 段 2 或 3 条，490006626 是 3 条）
    //   · 第 3 段是**真实物品 id**：490006513 是 [booster]（chn_490006513.stk）、
    //     10004230 是 [booster]（chn_box_solodaybox_10004230.stk）、10007681 是 [booster]、
    //     490031382 是 [booster] ⇒ 抽中即发一个礼盒。
    //   · -1 与 0 ⇒ 该行只播动画、不发东西（3 件样本用的是 0：chn_490018229 /
    //     chn_stk_firework_money_02 / chn_stk_fireworks_heehee）。
    // 权重刻度：75 份样本里 70 份合计正好 100000，2 份 101000，1 份 90000/98000/50000 ⇒ 刻度 1e5，
    //   合計低于 1e5 的余量 = 什么都不发（也正是“多档爆竹”存在的理由）。
    private static ExtraUseOutcome RandomReward(PvfScript script, int count, IRandomSource random, ExtraOptions options)
    {
        var section = Find(script, "[chn random image percent]")
            ?? throw new ConsumableFormatException("[chn random image percent] missing", script.Path, 1);
        var rule = ParseRewardRows(section, script.Path);

        if (!options.EnableRewardGrant)
        {
            return SwitchOff(ExtraTypeFamily.RandomRewardItem, "[random reward item]", section.Line, script.Path);
        }

        const long OneHundredPercent = 100_000;
        var scale = rule.TotalWeight <= OneHundredPercent ? OneHundredPercent : rule.TotalWeight;
        var grants = new List<ItemGrant>();
        for (var i = 0; i < count; i++)
        {
            var ticket = random.NextInt64(scale);
            long cursor = 0;
            foreach (var row in rule.Rows)
            {
                cursor += row.Weight;
                if (ticket >= cursor)
                {
                    continue;
                }
                if (row.ItemId != 0)
                {
                    grants.Add(new ItemGrant(GrantTarget.Stackable, row.ItemId, 1, "[chn random image percent]", row.Line));
                }
                break;
            }
        }

        var notes = new List<string>
        {
            $"rows={rule.Rows.Count} grantable={rule.GrantableRows} totalWeight={rule.TotalWeight} scale={scale}",
        };
        if (!rule.Rows.Any(r => r.ItemId != 0))
        {
            notes.Add("every row carries -1: this item only plays an animation, nothing is granted");
        }
        return new ExtraUseOutcome(ExtraVerdict.Grant, ExtraTypeFamily.RandomRewardItem, "[random reward item]", ExtraRejectCode.None,
            grants.Count > 0 ? ConsumableReasons.Applied : ConsumableReasons.ConsumeOnly,
            Merge(grants), true, ExtraIntentKind.None, rule, notes, $"{script.Path}:{section.Line}");
    }

    // ── [grouped random box] 分组随机箱 ────────────────────────────────────
    //
    // PVF: stackable/10304001/10304500.stk
    //   [grouped random box info]
    //     [sealing removal item] 10304501 2 [/sealing removal item]
    //     [group]
    //       [s group] 1 10400052 300000 1 1 10400054 50000 1 1 … [/s group]
    //       [a group] … [b group] … [d group] …
    //     [/group]
    //     [group rate] `[s group]` 10000 `[a group]` 40000 `[b group]` 300000 `[d group]` 650000 [/group rate]
    //   [/grouped random box info]
    // 两次抽取：先按 [group rate] 选组（样例合计 1e6），再按组内 weight 选行（相对权重），
    //   发放 row.Count 件、重复 group.Slots 次。
    private static ExtraUseOutcome GroupedBox(PvfScript script, int count, IRandomSource random, ExtraOptions options)
    {
        var info = Find(script, "[grouped random box info]")
            ?? throw new ConsumableFormatException("[grouped random box info] missing", script.Path, 1);
        var rule = ParseGroupedBox(script, info);

        if (!options.EnableRewardGrant)
        {
            return SwitchOff(ExtraTypeFamily.GroupedRandomBox, "[grouped random box]", info.Line, script.Path);
        }
        if (rule.Groups.Count == 0)
        {
            return Block(ExtraTypeFamily.GroupedRandomBox, "[grouped random box]", ExtraRejectCode.UnknownStructure,
                ConsumableReasons.EmptyBox, Array.Empty<ItemGrant>(), rule, ExtraIntentKind.None,
                Array.Empty<string>(), $"{script.Path}:{info.Line}", "no subgroup with rows");
        }

        var grants = new List<ItemGrant>();
        for (var box = 0; box < count; box++)
        {
            GroupedBoxGroup chosen;
            if (rule.TotalRate > 0)
            {
                // 先按 [group rate] 选组（刻度是脚本自己的总和，样例里是 1e6）。
                var pick = random.NextInt64(rule.TotalRate);
                chosen = rule.Groups[^1];
                long cursor = 0;
                foreach (var group in rule.Groups)
                {
                    cursor += group.Rate;
                    if (pick < cursor)
                    {
                        chosen = group;
                        break;
                    }
                }
            }
            else
            {
                // 没有 [group rate]：脚本只给一个组，直接用它（10348747 的形态）。
                chosen = rule.Groups[0];
            }

            var slots = Math.Max(options.MinimumGroupSlots, chosen.Slots);
            for (var slot = 0; slot < slots; slot++)
            {
                var row = PickGroupedRow(chosen, random);
                if (row is null) break;
                grants.Add(new ItemGrant(GrantTarget.Stackable, row.ItemId, row.Count, chosen.Tag, row.Line));
            }
        }

        var notes = new List<string> { $"groups={rule.Groups.Count} totalRate={rule.TotalRate} slotsRule=max({options.MinimumGroupSlots}, group.Slots)" };
        return new ExtraUseOutcome(ExtraVerdict.Grant, ExtraTypeFamily.GroupedRandomBox, "[grouped random box]", ExtraRejectCode.None,
            ConsumableReasons.Applied, Merge(grants), true, ExtraIntentKind.None, rule, notes, $"{script.Path}:{info.Line}");
    }

    // ── [getitem use action] 获得即用 ──────────────────────────────────────
    //
    // PVF: stackable/490024001/chn_490024137.stk:41  [action type] `[get neo dimension relic]` 1
    //      stackable/490024001/chn_490024614.stk:41  [action type] `[get neo dimension relic]` 112
    //   + [usable channel kind name] `[neo_dimension]`（112/112）
    // 112 件、参数字段恰好 1..112 各一次 ⇒ 它是「次元回廊遗物池」的下标，不是物品 id：
    //   池里没有任何一件道具身上写着这个映射（stackable 全表无 N→item 表），
    //   dllsrc 全库 0 命中 `[get neo dimension relic]`（action_types_vs_103.csv: src_hits=0）。
    // ⇒ 手动“使用”必须拒绝（这不是可使用的道具，是掉落时的转换占位）；
    //   转换本身 Blocked：缺「次元回廊遗物池 N→itemId」表。
    private static ExtraUseOutcome GetItemUseAction(PvfScript script)
    {
        var section = Find(script, "[action type]")
            ?? throw new ConsumableFormatException("[action type] missing", script.Path, 1);
        var tokens = Tokens(section);
        var action = tokens.Count > 0 ? tokens[0] : string.Empty;
        var index = Int(tokens.Count > 1 ? tokens[1] : null)
            ?? throw new ConsumableFormatException("[action type] index unreadable", script.Path, section.Line);
        var channel = Find(script, "[usable channel kind name]") is { } c && Tokens(c).Count > 0 ? Tokens(c)[0] : null;
        var payload = new GetItemUseActionRule(action, index, channel, section.Line);

        return new ExtraUseOutcome(ExtraVerdict.Blocked, ExtraTypeFamily.GetItemUseAction, "[getitem use action]", ExtraRejectCode.MissingTable,
            ConsumableReasons.ItemNotUsable, Array.Empty<ItemGrant>(), false, ExtraIntentKind.RelicAcquire, payload,
            new[]
            {
                "not a usable item: the action fires on ACQUIRE (name is 'getitem use action'), not on double-click",
                "BLOCKED: the relic pool table (index " + index + " -> itemId) is not in the PVF item domain, so the conversion target cannot be resolved",
                "manual use must be answered with a failure frame; the acquisition hook stays unwired until the pool table is located",
            },
            $"{script.Path}:{section.Line}");
    }

    // ── [quest receive] 任务领取道具 ───────────────────────────────────────
    //
    // PVF: stackable/10100001/10100003.stk:38  [linking quest index] 14726
    //      94/94 样本都有该段且全是整数；[stack limit] 1 是常态。
    // 判定：扣 1 + 回执 + 把 questIndex 交给宿主任务子系统。
    
    private static ExtraUseOutcome QuestReceive(PvfScript script)
    {
        var section = Find(script, "[linking quest index]")
            ?? throw new ConsumableFormatException("[linking quest index] missing", script.Path, 1);
        var quest = Int(Tokens(section).FirstOrDefault())
            ?? throw new ConsumableFormatException("[linking quest index] unreadable", script.Path, section.Line);
        var typeParameter = TypeParameter(script);
        var payload = new QuestReceiveRule(quest, typeParameter, section.Line);

        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.QuestReceive, "[quest receive]", ExtraRejectCode.None,
            ConsumableReasons.RequiresQuestService, Array.Empty<ItemGrant>(), true, ExtraIntentKind.QuestAccept, payload,
            new[]
            {
                $"questIndex={quest} stackableTypeParameter={typeParameter}",
                "host must accept/link the quest through the existing quest service; this module never edits quest state",
            },
            $"{script.Path}:{section.Line}");
    }

    // ── [achievement item] 成就道具 ────────────────────────────────────────
    //
    // PVF: stackable/10336001/10336750.stk:32  [action type] `[add achievement score]` 2 401001 1
    //      stackable/490023001/chn_490023596.stk:34 [action type] `[add achievement score]` 1 402012 2
    //      + [use action packet] 1（130/130）+ [action usable place] `[village]`（130/130）
    // 三段参数：mode、achievementId（401001/402012…）、amount。mode 出现 2（128 件）/1（2 件）。
    // [use action packet] 1 在本客户端上就是「使用由专用包完成，44 只回执」的铁证
    //   （同段在 PvfSkinSlotTicket / PvfFatigueRecovery 里也是这个语义）。
    // 判定：扣 1 + 回执 + 交给成就子系统（Cn115Achievements.SetProgress 已存在）。
    private static ExtraUseOutcome Achievement(PvfScript script)
    {
        var section = Find(script, "[action type]")
            ?? throw new ConsumableFormatException("[action type] missing", script.Path, 1);
        var tokens = Tokens(section);
        if (tokens.Count < 4)
        {
            throw new ConsumableFormatException("[action type] needs 4 tokens", script.Path, section.Line);
        }
        var mode = Int(tokens[1]) ?? throw new ConsumableFormatException("achievement mode", script.Path, section.Line);
        var id = Int(tokens[2]) ?? throw new ConsumableFormatException("achievement id", script.Path, section.Line);
        var amount = Int(tokens[3]) ?? throw new ConsumableFormatException("achievement amount", script.Path, section.Line);
        var packet = Find(script, "[use action packet]") is { } p && Int(Tokens(p).FirstOrDefault()) == 1;
        var payload = new AchievementRule(tokens[0], mode, id, amount, packet, section.Line);

        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.AchievementItem, "[achievement item]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), true, ExtraIntentKind.AchievementProgress, payload,
            new[]
            {
                $"mode={mode} achievementId={id} amount={amount} useActionPacket={packet}",
                "host must add the amount to that achievement's progress (Cn115Achievements.SetProgress) inside the same transaction",
            },
            $"{script.Path}:{section.Line}");
    }

    // ── [random disguise] 随机变身 ─────────────────────────────────────────
    //
    // PVF: stackable/10312001/10312380.stk
    //   [string data] 100×`monster`            ← 每条候选的分类（monster / creature）
    //   [int data] 61733 300 61733 300 …       ← (变身 id, 持续秒) 成对
    // 反例（不成对）：stackable/cash/chn_490707166.stk 的 [int data] 是 5 个 9 位 id、没有秒数
    //   （该件同时是 [unlimited waste] 1 + [usable period] 365 ⇒ 买断式，无需持续时长）。
    // ⇒ 解析规则（文档化）：顺序读 token；紧跟在一个 id 之后、且 ≤ 3600 的值解为「秒」，
    //   否则解为新的 id（默认秒 = null，由宿主按无限期处理）。候选数必须与 [string data] 条数相等，否则失败关闭。
    // 判定：抽 1 个候选 + 扣 1 + 回执 + 交给既有变身服务（Cn115Disguises）。
    //   注意既有 PvfClientDisguise.Read 只接受 type == "[disguise]" 且 [int data] 恰好 2 个值，
    //   所以随机变身（34 条候选）今天一律落到 "Unverified disguise effect"。
    private static ExtraUseOutcome RandomDisguise(PvfScript script, IRandomSource random)
    {
        var ints = Find(script, "[int data]")
            ?? throw new ConsumableFormatException("[int data] missing", script.Path, 1);
        var strings = Find(script, "[string data]");
        var categories = strings is null ? Array.Empty<string>() : Tokens(strings);
        var candidates = ParseDisguiseCandidates(Tokens(ints), ints.Line);
        if (candidates.Count == 0)
        {
            throw new ConsumableFormatException("no disguise candidate", script.Path, ints.Line);
        }
        foreach (var category in categories)
        {
            if (!KnownDisguiseCategories.Contains(category))
            {
                throw new ConsumableFormatException($"[string data] unknown disguise category '{category}'", script.Path, ints.Line);
            }
        }

        var pick = candidates[checked((int)random.NextInt64(candidates.Count))];
        var appendage = Find(script, "[disguise appendage]") is { } a ? Tokens(a) : Array.Empty<string>();
        var payload = new RandomDisguiseRule(candidates, categories, Find(script, "[reusable disguise]") is not null,
            Find(script, "[unlimited waste]") is not null, appendage, ints.Line);

        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.RandomDisguise, "[random disguise]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), payload.Unlimited ? false : true,
            ExtraIntentKind.Disguise, payload,
            new[]
            {
                $"candidates={candidates.Count} picked monster={pick.Monster} seconds={(pick.Seconds?.ToString() ?? "none")}",
                "host: arm Cn115Disguises with the full candidate set (the client re-picks and echoes one of them in the disguise packet)",
                appendage.Count > 0 ? "appendage stats while disguised: " + string.Join(' ', appendage) : "no [disguise appendage]",
            },
            $"{script.Path}:{ints.Line}");
    }

    // ── [teleport potion] 传送药水（与土罐移动药水同机制）──────────────────
    //
    // PVF: stackable/10151001/10151895.stk
    //   [item group name] `potion`
    //   [string data] `` ×16             ← 占位串，无内容
    //   [int data] 1 2 3 4 5 6 9 11 14 17 18 20 21 22 30 31
    //   [expert type] `[alchemist]`（22/37）   [unlimited waste] 1（1/37）
    // 37 份样本的 [int data] 只有 4 种取值组合（14/11/11/1 份），全部是 1..31 的短整数序列 ⇒ 目的地 id 列表。
    
    //   服务端只负责允许/校验/扣减，场景切换由既有城镇入口完成（Cn115DungeonEntry / ReturnTownReady，禁改）。
    private static ExtraUseOutcome Teleport(PvfScript script, int count, ExtraOptions options)
    {
        var ints = Find(script, "[int data]");
        var destinations = ints is null ? Array.Empty<int>() : Tokens(ints)
            .Select(t => Int(t))
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToArray();
        var unlimited = Find(script, "[unlimited waste]") is { } u && Int(Tokens(u).FirstOrDefault()) == 1;
        var expert = Find(script, "[expert type]") is { } e && Tokens(e).Count > 0 ? Tokens(e)[0] : null;
        var rule = new TeleportPotionRule(destinations, expert, unlimited,
            expert is not null && expert.Contains("alchemist", StringComparison.Ordinal), ints?.Line ?? 1);

        if (!options.EnableConsume)
        {
            return SwitchOff(ExtraTypeFamily.TeleportPotion, "[teleport potion]", rule.Line, script.Path);
        }

        var consumed = !(unlimited && options.HonorUnlimitedWaste);
        var notes = new List<string>
        {
            $"destinations={destinations.Length}" + (destinations.Length > 0 ? " [" + string.Join(',', destinations) + "]" : " (none declared)"),
            "movement is executed by the existing town/scene entry points; this module only authorises + debits",
        };
        if (unlimited)
        {
            notes.Add("`[unlimited waste] 1` present: " + (consumed ? "still debiting (HonorUnlimitedWaste=false)" : "not debited (E0 reading of the tag)"));
        }
        if (rule.RequiresAlchemist)
        {
            notes.Add("`[expert type]`[alchemist]`: host should require the alchemist profession for expert potions");
        }

        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.TeleportPotion, "[teleport potion]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), consumed,
            ExtraIntentKind.Teleport, rule, notes, $"{script.Path}:{rule.Line}");
    }

    // ── [waste instant item] 即时消耗 ──────────────────────────────────────
    //
    // PVF 两种形状（17 件）：
    //   A) 药水：stackable/fp/towercompptn_health_upper.stk:44  [hp recovery] `%` 35 1000 `myself`
    //      4 件 [hp recovery] + 4 件 [mp recovery] + 2 件 [appendage group]
    //   B) 家园点数：stackable/10148001/10148309.stk
    //      [action type] `[real estate item]` 0   [real estate point] 300   [use action packet] 1   （7 件）
    
    //   而 [waste instant item] 不等于 "[waste]" ⇒ 8 件即时药水今天全部被拒绝。
    // 判定：A 走「扣 1 + 回执」（与 [waste] 同语义：效果客户端算）；
    
    private static ExtraUseOutcome WasteInstant(PvfScript script, int count, ExtraOptions options)
    {
        var typeSection = Find(script, "[stackable type]");
        var instant = typeSection is null ? 0 : (Tokens(typeSection).Count > 1 ? Int(Tokens(typeSection)[1]) ?? 0 : 0);
        var action = Find(script, "[action type]");
        string? actionType = action is not null && Tokens(action).Count > 0 ? Tokens(action)[0] : null;
        var packet = Find(script, "[use action packet]") is { } p && Int(Tokens(p).FirstOrDefault()) == 1;

        int? mode = null, points = null;
        if (actionType is not null && actionType.Contains("real estate", StringComparison.Ordinal))
        {
            mode = Tokens(action!).Count > 1 ? Int(Tokens(action!)[1]) : null;
            points = Find(script, "[real estate point]") is { } rp ? Int(Tokens(rp).FirstOrDefault()) : null;
        }
        var payload = new WasteInstantRule(actionType, instant, mode, points, packet, action?.Line ?? 1);

        if (actionType is not null && actionType.Contains("real estate", StringComparison.Ordinal))
        {
            return new ExtraUseOutcome(ExtraVerdict.Blocked, ExtraTypeFamily.WasteInstantItem, "[waste instant item]", ExtraRejectCode.RequiresService,
                ConsumableReasons.UnknownStructure, Array.Empty<ItemGrant>(), false, ExtraIntentKind.RealEstate, payload,
                new[]
                {
                    $"[action type] {actionType} mode={mode} [real estate point]={points}",
                    "Disabled policy: housing points require a persistent room subsystem",
                },
                $"{script.Path}:{payload.Line}");
        }

        if (!options.EnableConsume)
        {
            return SwitchOff(ExtraTypeFamily.WasteInstantItem, "[waste instant item]", payload.Line, script.Path);
        }
        return new ExtraUseOutcome(ExtraVerdict.ConsumeOnly, ExtraTypeFamily.WasteInstantItem, "[waste instant item]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), true, ExtraIntentKind.None, payload,
            new[] { "instant potion: client applies [hp recovery]/[mp recovery]/[appendage group]; server only debits + acks (same as [waste])" },
            $"{script.Path}:{payload.Line}");
    }

    // ── [auto use special buff] 自动特殊 buff ──────────────────────────────
    //
    // PVF: stackable/event/chn_event_10_min_2011/chn_stk_buff_01.stk
    //   [stat change duration] 1200000 `myself`      ← 20 分钟（另一种是 600000 / 300000）
    //   [appendage stackable buff index] 0           ← 0..27 的 buff 下标；一件可带多个（10002199: 11..18）
    //   [effect maintenance] 1 1 1 0                 [cooltime group] 10        [item group name] `food`
    // 判定：扣 1 + 回执 + BuffIntent 交给宿主；
    //   真实施加 Blocked —— 服务端没有 buff 通道（DB 的 character_buff_item 无代码引用且为空表，
    //   见 Cn115TownMovePotion 的同结论），且 PVF 里只有下标、没有「下标 → 效果」的表。
    private static ExtraUseOutcome AutoUseBuff(PvfScript script, int count, ExtraOptions options)
    {
        var duration = Find(script, "[stat change duration]");
        var durationMs = duration is null ? 0 : (Int(Tokens(duration).FirstOrDefault()) ?? 0);
        var indices = Find(script, "[appendage stackable buff index]") is { } b
            ? Tokens(b).Select(t => Int(t)).Where(v => v is not null).Select(v => v!.Value).ToArray()
            : Array.Empty<int>();
        var target = duration is not null && Tokens(duration).Count > 1 ? Tokens(duration)[1] : "myself";
        var payload = new AutoUseBuffRule(indices, durationMs, target, duration?.Line ?? 1);

        if (indices.Length == 0)
        {
            return Block(ExtraTypeFamily.AutoUseSpecialBuff, "[auto use special buff]", ExtraRejectCode.UnknownStructure,
                ConsumableReasons.UnknownStructure, Array.Empty<ItemGrant>(), payload, ExtraIntentKind.Buff, Array.Empty<string>(),
                $"{script.Path}:{payload.Line}", "no [appendage stackable buff index]");
        }
        if (!options.EnableConsume)
        {
            return SwitchOff(ExtraTypeFamily.AutoUseSpecialBuff, "[auto use special buff]", payload.Line, script.Path);
        }
        return new ExtraUseOutcome(ExtraVerdict.NeedsService, ExtraTypeFamily.AutoUseSpecialBuff, "[auto use special buff]", ExtraRejectCode.None,
            ConsumableReasons.ConsumeOnly, Array.Empty<ItemGrant>(), true, ExtraIntentKind.Buff, payload,
            new[]
            {
                $"buffIndices=[{string.Join(',', indices)}] durationMs={durationMs} target={target}",
                "BLOCKED for the effect itself: no server buff channel and no index -> effect table in the PVF item domain; the host can only debit + ack today",
            },
            $"{script.Path}:{payload.Line}");
    }

    // ── [unlimited town and dungeon] 城镇/副本通用 ─────────────────────────
    //
    // PVF: stackable/professional/common/ext_alchemy1.stk
    //   [expert type] `[alchemist]` / `[doll_controller]` / `[enchanter]`
    //   [expertjob only] `alchemist` 1
    //   [alchemist extraction] 0 / [doll_controller extraction] 0 / [enchanter extraction] 5
    // 18 件全部是副职业「提取」产物，没有任何 effect/发放/使用段。
    // 判定：不可使用（Reject.ItemNotUsable），与 [material] / [material expert job] 同类。
    private static ExtraUseOutcome UnlimitedTownDungeon(PvfScript script)
    {
        var expert = Find(script, "[expert type]");
        var jobOnly = Find(script, "[expertjob only]");
        var extraction = Find(script, "[alchemist extraction]") ?? Find(script, "[doll_controller extraction]") ?? Find(script, "[enchanter extraction]");
        var payload = new UnlimitedTownDungeonRule(
            expert is not null && Tokens(expert).Count > 0 ? Tokens(expert)[0] : null,
            jobOnly is not null && Tokens(jobOnly).Count > 0 ? Tokens(jobOnly)[0] : null,
            extraction is null ? -1 : (Int(Tokens(extraction).FirstOrDefault()) ?? -1),
            extraction?.Line ?? (expert?.Line ?? 1));

        return new ExtraUseOutcome(ExtraVerdict.Reject, ExtraTypeFamily.UnlimitedTownAndDungeon, "[unlimited town and dungeon]", ExtraRejectCode.ItemNotUsable,
            ConsumableReasons.ItemNotUsable, Array.Empty<ItemGrant>(), false, ExtraIntentKind.None, payload,
            new[] { "profession extraction material: no effect section, produced by extraction, never 'used'" },
            $"{script.Path}:{payload.Line}");
    }

    // ── [couple room item] 情侣房装饰 ──────────────────────────────────────
    //
    // PVF: stackable/arad/decoration/deco2674000.stk  [need material] 2670469 5
    //      stackable/arad/decoration/deco2674068.stk  [decorate enchant] [magical defense] 10 [/decorate enchant]
    // 157 件：123 件只有 [need material]（制作成本）、14 件无内容、20 件带 [decorate enchant] + 属性段。
    // 判定：不可使用（摆放类），属性由情侣房子系统在摆放时结算。
    private static ExtraUseOutcome CoupleRoom(PvfScript script)
    {
        var cost = new List<(uint, int)>();
        if (Find(script, "[need material]") is { } m)
        {
            var tokens = Tokens(m);
            for (var i = 0; i + 1 < tokens.Count; i += 2)
            {
                var item = UInt(tokens[i]);
                var amount = Int(tokens[i + 1]);
                if (item is null || amount is null) throw new ConsumableFormatException("[need material] pair", script.Path, m.Line);
                cost.Add((item.Value, amount.Value));
            }
        }
        var decorate = Find(script, "[decorate enchant]");
        var stats = decorate is null ? Array.Empty<string>() : Tokens(decorate);
        var payload = new CoupleRoomItemRule(cost, stats, decorate?.Line ?? 1);

        return new ExtraUseOutcome(ExtraVerdict.Reject, ExtraTypeFamily.CoupleRoomItem, "[couple room item]", ExtraRejectCode.ItemNotUsable,
            ConsumableReasons.ItemNotUsable, Array.Empty<ItemGrant>(), false, ExtraIntentKind.None, payload,
            new[]
            {
                "furniture: placed in the couple room, never consumed from the bag",
                stats.Count > 0 ? "decorate stats: " + string.Join(' ', stats) : "no [decorate enchant]",
            },
            $"{script.Path}:{payload.Line}");
    }

    // ── [guild contents] 公会内容 ──────────────────────────────────────────
    //
    // Current 56.2.17.0 PVF contains 57 records and 40 invisible icons.
    // etc/guild.etc maps main icons to contents. etc/guildreform.etc maps
    // invisible icons to NPC benefits. The type parameters carry no use action.
    private static ExtraUseOutcome GuildContents(PvfScript script)
    {
        var section = Find(script, "[stackable type]")
            ?? throw new ConsumableFormatException("[stackable type] missing", script.Path, 1);
        var tokens = Tokens(section);
        if (tokens.Count != 3 || Int(tokens[1]) is not int index || index <= 0
            || Int(tokens[2]) is not int second || second != 0)
            throw new ConsumableFormatException("Invalid current guild contents parameters", script.Path, section.Line);
        var payload = new GuildContentsRule(index, second, section.Line)
        {
            Invisible = Find(script, "[invisible stackable type]") is not null,
        };
        return new ExtraUseOutcome(ExtraVerdict.Reject, ExtraTypeFamily.GuildContents, "[guild contents]", ExtraRejectCode.ItemNotUsable,
            ConsumableReasons.ItemNotUsable, Array.Empty<ItemGrant>(), false, ExtraIntentKind.None, payload,
            new[]
            {
                $"contentIndex={index} second={second} invisible={payload.Invisible}",
                "Guild main icons and NPC benefit icons have separate purchase consumers. Direct C44 use has no debit or grant.",
            },
            $"{script.Path}:{section.Line}");
    }

    // ── [roulette buff] 轮盘 buff ──────────────────────────────────────────
    //
    // PVF: stackable/490006001/chn_490006511.stk — 5 件样本,除 name/grade/icon/price/expiration 外**零段**。
    // 没有任何 buff 下标、没有 duration、没有 action type ⇒ 效果只能来自活动脚本（服务端事件表）。
    // 判定：不可直接使用；活动侧投递不在此类型里。
    private static ExtraUseOutcome Roulette(PvfScript script)
    {
        var line = Find(script, "[stackable type]")?.Line ?? 1;
        return new ExtraUseOutcome(ExtraVerdict.Reject, ExtraTypeFamily.RouletteBuff, "[roulette buff]", ExtraRejectCode.ItemNotUsable,
            ConsumableReasons.ItemNotUsable, Array.Empty<ItemGrant>(), false, ExtraIntentKind.None, new RouletteBuffRule(line),
            new[] { "5/5 samples carry no effect payload; the buff itself is delivered by the event layer, not by 'using' the ticket" },
            $"{script.Path}:{line}");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // row parsers
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 行文法：`index weight itemId ani...`。ani 段长度 2 或 3（`490006626` 是 3 条），
    /// 所以不能按固定宽度切；用「出现连续 3 个整数 ⇒ 新行开始」判定。
    /// </summary>
    public static RandomRewardRule ParseRewardRows(ExtraSection section, string path)
    {
        var tokens = Tokens(section);
        var rows = new List<RewardRow>();
        var i = 0;
        var expected = 0;
        while (i < tokens.Count)
        {
            if (i + 2 >= tokens.Count)
            {
                throw new ConsumableFormatException("truncated [chn random image percent] row", path, section.Line);
            }
            var index = Int(tokens[i]) ?? throw new ConsumableFormatException("reward row index", path, section.Line);
            var weight = Int(tokens[i + 1]) ?? throw new ConsumableFormatException("reward row weight", path, section.Line);
            var item = Long(tokens[i + 2]) ?? throw new ConsumableFormatException("reward row item", path, section.Line);
            if (index != expected)
            {
                throw new ConsumableFormatException($"reward row index {index} != {expected}", path, section.Line);
            }
            if (weight <= 0 || weight > 10_000_000)
            {
                throw new ConsumableFormatException($"reward row weight {weight} out of range", path, section.Line);
            }
            if (item < -1 || item > uint.MaxValue)
            {
                throw new ConsumableFormatException($"reward row item {item} out of range (only -1, 0 or a positive id)", path, section.Line);
            }
            expected++;
            i += 3;
            var animations = new List<string>();
            while (i < tokens.Count && Int(tokens[i]) is null && Long(tokens[i]) is null)
            {
                animations.Add(tokens[i++]);
            }
            rows.Add(new RewardRow(index, weight, item < 0 ? 0u : (uint)item, animations, section.Line));
        }
        if (rows.Count == 0)
        {
            throw new ConsumableFormatException("no reward rows", path, section.Line);
        }
        return new RandomRewardRule(rows, 100_000, section.Line);
    }

    /// <summary>
    /// `[grouped random box info]`：`[sealing removal item]` 成对 + 若干 `[… group]`（首字段=发放次数，之后四元组）
    /// + `[group rate]`（`tag` rate 交替）。
    /// </summary>
    public static GroupedBoxRule ParseGroupedBox(PvfScript script, ExtraSection info)
    {
        var sealing = new List<(uint, int)>();
        if (Find(script, "[sealing removal item]") is { } s)
        {
            var tokens = Tokens(s);
            for (var i = 0; i + 1 < tokens.Count; i += 2)
            {
                var item = UInt(tokens[i]);
                var amount = Int(tokens[i + 1]);
                if (item is null || amount is null) throw new ConsumableFormatException("[sealing removal item] pair", script.Path, s.Line);
                sealing.Add((item.Value, amount.Value));
            }
        }

        var rates = new Dictionary<string, long>(StringComparer.Ordinal);
        if (Find(script, "[group rate]") is { } rateSection)
        {
            var tokens = Tokens(rateSection);
            for (var i = 0; i + 1 < tokens.Count; i += 2)
            {
                var tag = tokens[i].StartsWith('[') ? tokens[i] : "[" + tokens[i] + "]";
                var value = Long(tokens[i + 1]);
                if (value is null) throw new ConsumableFormatException("[group rate] value", script.Path, rateSection.Line);
                rates[tag] = value.Value;
            }
        }

        var groups = new List<GroupedBoxGroup>();
        foreach (var section in Sections(script).Where(s => IsGroupTag(s.Tag)))
        {
            var tokens = Tokens(section);
            if (tokens.Count < 5)
            {
                continue;
            }
            var slots = Int(tokens[0]) ?? throw new ConsumableFormatException("group slots", script.Path, section.Line);
            var rest = tokens.Skip(1).ToArray();
            if (rest.Length % 4 != 0)
            {
                throw new ConsumableFormatException($"{section.Tag} rows are not quads ({rest.Length})", script.Path, section.Line);
            }
            var rows = new List<GroupedBoxRow>();
            for (var i = 0; i < rest.Length; i += 4)
            {
                var item = UInt(rest[i]);
                var weight = Long(rest[i + 1]);
                var amount = Int(rest[i + 2]);
                var flag = Int(rest[i + 3]);
                if (item is null || item == 0 || weight is null || weight <= 0 || amount is null || amount <= 0 || flag is null)
                {
                    throw new ConsumableFormatException($"{section.Tag} invalid row", script.Path, section.Line);
                }
                rows.Add(new GroupedBoxRow(item.Value, weight.Value, amount.Value, flag.Value, section.Line));
            }
            groups.Add(new GroupedBoxGroup(section.Tag, slots, rows, rates.GetValueOrDefault(section.Tag), section.Line));
        }

        return new GroupedBoxRule(groups, sealing, info.Line);
    }

    /// <summary>
    /// 两种形态，靠 token 数判定，而不是靠「谁小谁就是秒数」：
    ///   A) 成对：token 数为偶数且**所有奇数位都 ≤ 3600** ⇒ (id, 秒) 对。
    ///      样本里的秒只有 300 / 600；id 同样可能很小（191 = creature，见 chn_stk_costume_correggio.stk
    ///      的 `64703 300 191 300`），所以不能单看大小。
    ///   B) 纯 id：token 数为奇数，或任一奇数位 &gt; 3600 ⇒ 全是 id，秒数缺省（该件通常是 [unlimited waste] 买断式）。
    /// 反例：chn_490707166.stk 的 `109011129 109011612 109011610 109011611 109011608` 是 5 个 id、无秒数。
    /// </summary>
    private static List<DisguiseCandidate> ParseDisguiseCandidates(IReadOnlyList<string> tokens, int line)
    {
        var numbers = new List<long>();
        foreach (var token in tokens)
        {
            var value = Long(token);
            if (value is null || value <= 0 || value > uint.MaxValue)
            {
                continue;
            }
            numbers.Add(value.Value);
        }

        var paired = numbers.Count % 2 == 0;
        if (paired)
        {
            for (var i = 1; i < numbers.Count; i += 2)
            {
                if (numbers[i] > 3600)
                {
                    paired = false;
                    break;
                }
            }
        }

        var candidates = new List<DisguiseCandidate>();
        if (paired)
        {
            for (var i = 0; i < numbers.Count; i += 2)
            {
                candidates.Add(new DisguiseCandidate((uint)numbers[i], (int)numbers[i + 1], line));
            }
        }
        else
        {
            foreach (var id in numbers)
            {
                candidates.Add(new DisguiseCandidate((uint)id, null, line));
            }
        }
        return candidates;
    }

    /// <summary>`[s group]` / `[a group]` / `[b group]` / `[c group]` / `[d group]` —— 恰好 9 个字符。</summary>
    private static bool IsGroupTag(string tag) =>
        tag.Length == 9 && tag.EndsWith(" group]", StringComparison.Ordinal) && tag[1] != '[';

    private static GroupedBoxRow? PickGroupedRow(GroupedBoxGroup group, IRandomSource random)
    {
        if (group.Rows.Count == 0)
        {
            return null;
        }
        if (group.Rows.Count == 1)
        {
            return group.Rows[0];
        }
        var total = group.TotalWeight;
        if (total <= 0)
        {
            return group.Rows[0];
        }
        var ticket = random.NextInt64(total);
        long cursor = 0;
        foreach (var row in group.Rows)
        {
            cursor += row.Weight;
            if (ticket < cursor)
            {
                return row;
            }
        }
        return group.Rows[^1];
    }

    private static IReadOnlyList<ItemGrant> Merge(List<ItemGrant> grants)
    {
        var merged = new List<ItemGrant>();
        foreach (var grant in grants)
        {
            var at = merged.FindIndex(g => g.ItemId == grant.ItemId && g.Target == grant.Target);
            if (at >= 0)
            {
                merged[at] = merged[at] with { Count = checked(merged[at].Count + grant.Count) };
            }
            else
            {
                merged.Add(grant);
            }
        }
        return merged;
    }

    // ── script helpers ───────────────────────────────────────────────────────
    // 两种输入形态都要认：
    //   ① 宿主：PvfScript.Parse(宿主生成的带缩进/制表 token 流)；
    //   ② 导出的 .stk 原文：**平铺**（无缩进）+ `[/tag]` 闭合。
    // PvfScript 的段体是按缩进收的，平铺文本每条都在 0 缩进 ⇒ 段体全空，
    // 直接用它会在导出的原文上读不到任何值（第一次用 harness 跑就暴露了）。
    // 所以本模块自己扫 PvfScript.Lines：整行只有 `[tag]` 才算开段，整行只有 `[/tag]` 才算闭段，
    // 其余行属于当前段。这条规则对两种形态都成立（宿主 token 流的段体行只是多了前导制表符）。

    /// <summary>一个段：标签、行号、段体原文行。</summary>
    public sealed record ExtraSection(string Tag, int Line, IReadOnlyList<string> Lines);

    /// <summary>按「整行才是标签」扫一遍全文，返回全部段（平铺与缩进两种形态通用）。</summary>
    public static IReadOnlyList<ExtraSection> Sections(PvfScript script)
    {
        var sections = new List<ExtraSection>();
        var body = new List<string>();
        string? open = null;
        var openLine = 0;

        void Close()
        {
            if (open is not null)
            {
                sections.Add(new ExtraSection(open, openLine, body.ToArray()));
                body.Clear();
                open = null;
            }
        }

        for (var i = 0; i < script.Lines.Count; i++)
        {
            var raw = script.Lines[i];
            var text = raw.Trim();
            // 整行才是标签：第一个 ']' 必须在行尾，这样 `[s group] 10000 [a group] 40000` 这种值行不会被当成标签。
            if (text.Length >= 3 && text[0] == '[' && text[^1] == ']' && text.IndexOf(']') == text.Length - 1)
            {
                if (text[1] == '/')
                {
                    Close();
                    continue;
                }
                Close();
                open = text;
                openLine = i + 1;
                continue;
            }
            if (open is not null)
            {
                body.Add(raw);
            }
            else
            {
                // 段外的裸值（不该出现）也留一条无主行，避免悄悄丢失
                body.Add(raw);
            }
        }
        Close();
        return sections;
    }


    private static void SplitQuoted(string text, List<string> sink)
    {
        var buffer = new System.Text.StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end < 0)
                {
                    buffer.Append(text, i, text.Length - i);
                    break;
                }
                buffer.Append(text, i, end - i + 1);
                i = end + 1;
                continue;
            }
            if (c == '{')
            {
                var end = text.IndexOf('}', i + 1);
                if (end < 0)
                {
                    buffer.Append(text, i, text.Length - i);
                    break;
                }
                buffer.Append(text, i, end - i + 1);
                i = end + 1;
                continue;
            }
            if (c == '\t' || c == ' ' || c == '\r')
            {
                Flush(buffer, sink);
                i++;
                continue;
            }
            buffer.Append(c);
            i++;
        }
        Flush(buffer, sink);
    }

    private static void Flush(System.Text.StringBuilder buffer, List<string> sink)
    {
        if (buffer.Length == 0)
        {
            return;
        }
        var value = PvfValue.Normalize(buffer.ToString());
        buffer.Clear();
        if (value.Length != 0)
        {
            sink.Add(value);
        }
    }

    internal static ExtraSection? Find(PvfScript script, string tag)
    {
        foreach (var section in Sections(script))
        {
            if (section.Tag == tag)
            {
                return section;
            }
        }
        return null;
    }

    /// <summary>
    /// 段内 token：按空白切，**但反引号串（`` `[avatar gift]` ``）与池引用（{8=`..`}）当成一个 token**，
    /// 否则类型名/路径里的空格会被切开（`[stackable type]` 的值就是 `` `[avatar gift]` ``）。
    /// 制表符与空格都接受。
    /// </summary>
    internal static IReadOnlyList<string> Tokens(ExtraSection section)
    {
        var tokens = new List<string>();
        foreach (var line in section.Lines)
        {
            SplitQuoted(line, tokens);
        }
        return tokens;
    }

    /// <summary>[stackable type] 的第一个值（带方括号的类型串）；读不到返回 null。</summary>
    internal static string? TypeOf(PvfScript script)
    {
        var section = Find(script, "[stackable type]");
        if (section is null)
        {
            return null;
        }
        var tokens = Tokens(section);
        return tokens.Count > 0 ? tokens[0] : null;
    }

    private static int TypeParameter(PvfScript script)
    {
        var section = Find(script, "[stackable type]");
        if (section is null) return 0;
        var tokens = Tokens(section);
        return tokens.Count > 1 ? Int(tokens[1]) ?? 0 : 0;
    }

    private static int Line(PvfScript script, ExtraTypeFamily family) =>
        Find(script, FamilyAnchor(family))?.Line ?? script.First("[stackable type]")?.Line ?? 1;

    private static string FamilyAnchor(ExtraTypeFamily family) => family switch
    {
        ExtraTypeFamily.AvatarGift => "[avatar gift type]",
        ExtraTypeFamily.RandomRewardItem => "[chn random image percent]",
        ExtraTypeFamily.GroupedRandomBox => "[grouped random box info]",
        ExtraTypeFamily.GetItemUseAction => "[action type]",
        ExtraTypeFamily.QuestReceive => "[linking quest index]",
        ExtraTypeFamily.AchievementItem => "[action type]",
        ExtraTypeFamily.RandomDisguise => "[int data]",
        ExtraTypeFamily.TeleportPotion => "[int data]",
        ExtraTypeFamily.WasteInstantItem => "[stackable type]",
        ExtraTypeFamily.AutoUseSpecialBuff => "[appendage stackable buff index]",
        ExtraTypeFamily.UnlimitedTownAndDungeon => "[expert type]",
        ExtraTypeFamily.CoupleRoomItem => "[need material]",
        ExtraTypeFamily.GuildContents => "[stackable type]",
        _ => "[stackable type]",
    };

    private static ExtraUseOutcome SwitchOff(ExtraTypeFamily family, string type, int line, string path) =>
        new(ExtraVerdict.Reject, family, type, ExtraRejectCode.None, ConsumableReasons.FeatureDisabled,
            Array.Empty<ItemGrant>(), false, ExtraIntentKind.None, null,
            new[] { "rollout switch for this family is off, request remains unchanged" },
            $"{path}:{line}");

    private static ExtraUseOutcome Block(
        ExtraTypeFamily family, string type, ExtraRejectCode code, string reason,
        IReadOnlyList<ItemGrant> grants, object? payload, ExtraIntentKind intent,
        IReadOnlyList<string> notes, string evidence, string detail) =>
        new(ExtraVerdict.Blocked, family, type, code, reason, grants, false, intent, payload,
            notes.Concat(new[] { detail }).ToArray(), evidence);

    private static int? Int(string? token) =>
        token is not null && int.TryParse(token, out var value) ? value : null;

    private static long? Long(string? token) =>
        token is not null && long.TryParse(token, out var value) ? value : null;

    private static uint? UInt(string? token) =>
        token is not null && uint.TryParse(token, out var value) ? value : null;
}
