using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

public enum ExpansionKind
{
    Inventory,
    Cargo,
    Avatar,
    SkillTree
}

// 统一扩展类物品目录：物品栏扩展券、个人金库升级工具/扩展券、装扮栏扩展券、技能类型扩展券。
// 商城商品走精确阶段表（购买直接生效），其余活动/邮件/开盒来源保留可右键使用的物品形态。
public static partial class ExpansionCatalog
{
    public sealed record Info(ExpansionKind Kind, bool NativeUsable, int TargetStage, int MaxStage);

    private static readonly ConcurrentDictionary<long, Info?> Cache = new();

    private static readonly Dictionary<long, Info> Known = new()
    {
        // 成长加速作战 / 通用物品栏扩展券（客户端 [upgrade inventory] -> C2S 422）
        [490025819] = new(ExpansionKind.Inventory, true, 0, 3),
        [2660296] = new(ExpansionKind.Inventory, false, 1, 3),
        [2660297] = new(ExpansionKind.Inventory, false, 2, 3),
        [2683675] = new(ExpansionKind.Inventory, false, 3, 3),

        // 成长加速作战银质金库升级工具（booster 490025817 -> 110；右键 booster 由 op160 直接生效）
        [110] = new(ExpansionKind.Cargo, false, 2, 16),
        [490025817] = new(ExpansionKind.Cargo, true, 2, 16),
        [490022726] = new(ExpansionKind.Cargo, true, 2, 16),
        [2660237] = new(ExpansionKind.Cargo, true, 0, 16),

        // 商城角色金库升级工具（[upgrade cargo]/专用 400；商城购买直接生效）
        [50] = new(ExpansionKind.Cargo, false, 1, 16),
        [57] = new(ExpansionKind.Cargo, false, 2, 16),
        [58] = new(ExpansionKind.Cargo, false, 3, 16),
        [59] = new(ExpansionKind.Cargo, false, 4, 16),
        [60] = new(ExpansionKind.Cargo, false, 5, 16),
        [61] = new(ExpansionKind.Cargo, false, 6, 16),
        [62] = new(ExpansionKind.Cargo, false, 7, 16),
        [2660235] = new(ExpansionKind.Cargo, false, 8, 16),
        [2660236] = new(ExpansionKind.Cargo, false, 9, 16),
        [10098631] = new(ExpansionKind.Cargo, false, 10, 16),
        [10098632] = new(ExpansionKind.Cargo, false, 11, 16),
        [10098633] = new(ExpansionKind.Cargo, false, 12, 16),
        [10304724] = new(ExpansionKind.Cargo, false, 13, 16),
        [10304725] = new(ExpansionKind.Cargo, false, 14, 16),
        [10304726] = new(ExpansionKind.Cargo, false, 15, 16),
        [10304727] = new(ExpansionKind.Cargo, false, 16, 16),
        [10302218] = new(ExpansionKind.Cargo, true, 0, 16),

        // 通用装扮栏扩展（[avatar inventory expansion]，+8 格并最多 15 次）
        [490005371] = new(ExpansionKind.Avatar, true, 0, 15),

        // 技能类型扩展券（每个角色仅一次，激活第二套技能类型）
        [821] = new(ExpansionKind.SkillTree, false, 0, 1)
    };

    private static readonly uint[] CashInventoryCommodities = { 101098, 102046, 102531 };
    private static readonly long[] CashInventoryItems = { 2660296, 2660297, 2683675 };

    private static readonly uint[] CashCargoCommodities =
    {
        100063, 100064, 100065, 100066, 100067, 100068, 100069, 101062,
        101063, 103662, 103663, 103664, 104889, 104890, 104891, 104892
    };

    private static readonly long[] CashCargoItems =
    {
        50, 57, 58, 59, 60, 61, 62, 2660235,
        2660236, 10098631, 10098632, 10098633, 10304724, 10304725, 10304726, 10304727
    };

    public const uint CashSkillTreeCommodity = 100494;
    public const long CashSkillTreeItem = 821;

    // Fixed V34 boosters. The enclosed templates have no right-click action.
    private static readonly long[] GoldCargo = [
        490705126,490705694,490706542,490707054,10319251,490707736,
        490708959,490709105,490709308,490709473,490709996,490710287,
        490710264,490710631,490710731,
    ];
    private static readonly long[] FancyGoldCargo = [490709682,490710393];

    static ExpansionCatalog()
    {
        Known[68] = new(ExpansionKind.Cargo, false, 4, 16);
        Known[490709687] = new(ExpansionKind.Cargo, false, 6, 16);
        foreach(long item in GoldCargo) Known[item] = new(ExpansionKind.Cargo, true, 4, 16);
        foreach(long item in FancyGoldCargo) Known[item] = new(ExpansionKind.Cargo, true, 6, 16);
        for (int i = 0; i < 45; i++)
        {
            long item = i < 15 ? 2683901 + i : (i < 20 ? 490701718 + (i - 15) : 490702640 + (i - 20));
            Known[item] = new Info(ExpansionKind.Avatar, false, i + 1, 45);
        }
    }

    public static uint CashAvatarCommodity(int index) =>
        (uint)(index < 15 ? 102644 + index : (index < 20 ? 104415 + index - 15 : 104908 + index - 20));

    public static int CashAvatarStageIndex(uint commodity)
    {
        for (int i = 0; i < 45; i++)
            if (CashAvatarCommodity(i) == commodity) return i;
        return -1;
    }

    public static bool IsCargoBooster(long itemId) => itemId is 490025817 or 490022726 ||
        Array.IndexOf(GoldCargo,itemId)>=0 || Array.IndexOf(FancyGoldCargo,itemId)>=0;

    public static bool TryResolveCash(uint commodity, long itemId, out ExpansionKind kind, out int beforeStage)
    {
        kind = default;
        beforeStage = -1;
        for (int i = 0; i < CashInventoryCommodities.Length; i++)
        {
            if (CashInventoryCommodities[i] != commodity) continue;
            if (CashInventoryItems[i] != itemId) return false;
            kind = ExpansionKind.Inventory;
            beforeStage = i;
            return true;
        }
        for (int i = 0; i < CashCargoCommodities.Length; i++)
        {
            if (CashCargoCommodities[i] != commodity) continue;
            if (CashCargoItems[i] != itemId) return false;
            kind = ExpansionKind.Cargo;
            beforeStage = i;
            return true;
        }
        int avatar = CashAvatarStageIndex(commodity);
        if (avatar >= 0)
        {
            long expected = avatar < 15 ? 2683901 + avatar : (avatar < 20 ? 490701718 + (avatar - 15) : 490702640 + (avatar - 20));
            if (expected != itemId) return false;
            kind = ExpansionKind.Avatar;
            beforeStage = avatar;
            return true;
        }
        if (commodity == CashSkillTreeCommodity && itemId == CashSkillTreeItem)
        {
            kind = ExpansionKind.SkillTree;
            beforeStage = 0;
            return true;
        }
        return false;
    }

    public static Info? Resolve(long itemId)
    {
        if (Known.TryGetValue(itemId, out var known)) return known;
        if (itemId <= 0 || itemId > uint.MaxValue) return null;
        return Cache.GetOrAdd(itemId, ReadFromPvf);
    }

    private static Info? ReadFromPvf(long itemId)
    {
        string name = "";
        string text = "";
        string action = "";
        if (PvfResources.TryReadByListId("list/stackable.lst", (uint)itemId, out _, out var script))
        {
            text = script;
            name = PvfParse.Token(script, "name") ?? "";
            action = PvfParse.Section(script, "action type");
        }
        else
        {
            // PVF 不可用时保留已知核心物品的静态兜底；未知 ID 不猜测。
            name = itemId switch
            {
                490025819 => "物品栏扩展券",
                490005371 => "装扮栏扩展券",
                821 => "技能类型扩展券",
                _ => ""
            };
        }
        ExpansionKind? kind = null;
        if (action.Contains("upgrade inventory", StringComparison.OrdinalIgnoreCase) || name.Contains("物品栏扩展券", StringComparison.Ordinal))
            kind = ExpansionKind.Inventory;
        else if (action.Contains("upgrade cargo", StringComparison.OrdinalIgnoreCase) ||
                 ((name.Contains("金库升级工具") || name.Contains("金库扩展券")) && !name.Contains("帐号") && !name.Contains("账号")))
            kind = ExpansionKind.Cargo;
        else if (action.Contains("avatar inventory expansion", StringComparison.OrdinalIgnoreCase) || name.StartsWith("装扮栏扩展券", StringComparison.Ordinal))
            kind = ExpansionKind.Avatar;
        else if (name.Contains("技能类型扩展券", StringComparison.Ordinal))
            kind = ExpansionKind.SkillTree;
        if (kind == null) return null;

        bool native = action.Contains("upgrade inventory", StringComparison.OrdinalIgnoreCase)
            || action.Contains("upgrade cargo", StringComparison.OrdinalIgnoreCase)
            || action.Contains("avatar inventory expansion", StringComparison.OrdinalIgnoreCase);
        int target = 0;
        int max = kind switch { ExpansionKind.Inventory => 3, ExpansionKind.Cargo => 16, ExpansionKind.Avatar => 15, _ => 1 };
        if (kind == ExpansionKind.Inventory || kind == ExpansionKind.Avatar)
        {
            var m = Regex.Match(name, @"\((\d+)\s*阶段\)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int stage) && stage > 0)
            {
                target = stage;
                max = kind == ExpansionKind.Avatar ? 45 : 3;
            }
        }
        else if (kind == ExpansionKind.Cargo)
        {
            string explain = PvfParse.Token(text, "explain") ?? "";
            var cap = Regex.Match(explain, @"增加到\s*(\d+)\s*格");
            if (cap.Success && int.TryParse(cap.Groups[1].Value, out int capacity))
            {
                if (capacity >= 24 && (capacity - 8) % 16 == 0)
                    target = (capacity - 8) / 16;
                else if (capacity == 8)
                    target = 0;
                else
                    target = Math.Max(1, (capacity - 8 + 15) / 16);
            }
            if (target == 0 && name.Contains("银质", StringComparison.Ordinal)) target = 2;
            if (target == 0 && (name.Contains("黄金", StringComparison.Ordinal) || name.Contains("华丽", StringComparison.Ordinal))) target = 4;
        }
        if (target > max) target = max;
        return new Info(kind.Value, native, target, max);
    }

    // 活动/邮件/礼盒发放时，把客户端无法右键或仅商城直购的模板替换成同效且可右键的物品。
    public static long UsableGrantVariant(long itemId)
    {
        if (itemId == 68) return 10319251;
        if (itemId == 490709687) return 490709682;
        if (itemId == 110) return 490025817;
        if (itemId == 821) return itemId; // 技能类型扩展券没有可右键模板，商城购买已直接生效
        var info = Resolve(itemId);
        if (info == null || info.NativeUsable) return itemId;
        return info.Kind switch
        {
            ExpansionKind.Inventory => 490025819,
            ExpansionKind.Avatar => 490005371,
            ExpansionKind.Cargo => info.TargetStage == 2 ? 490025817 : 10302218,
            _ => itemId
        };
    }
}
