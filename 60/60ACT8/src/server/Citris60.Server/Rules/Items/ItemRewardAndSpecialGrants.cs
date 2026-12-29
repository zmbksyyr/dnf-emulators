namespace Citris60.Server;

/// <summary>
/// 物品奖励发放构建器（对应 item_reward_grant.h）。
/// </summary>
public static class ItemRewardGrantRules
{
    public static bool MakeItemRewardGrant(
        PvfReader? pvf,
        IReadOnlyDictionary<uint, string> stackableList,
        IReadOnlyDictionary<uint, string> equipmentList,
        Func<uint, ItemDefinition> resolveItemDefinition,
        uint id,
        uint count,
        out QuestItemGrant grant)
        => MakeItemRewardGrant(pvf, stackableList, equipmentList, resolveItemDefinition, id, count, out grant, out _);

    public static bool MakeItemRewardGrant(
        PvfReader? pvf,
        IReadOnlyDictionary<uint, string> stackableList,
        IReadOnlyDictionary<uint, string> equipmentList,
        Func<uint, ItemDefinition> resolveItemDefinition,
        uint id,
        uint count,
        out QuestItemGrant grant,
        out string equipmentType)
    {
        grant = new QuestItemGrant();
        equipmentType = string.Empty;

        ItemDefinition definition = resolveItemDefinition(id);
        var index = definition.Stackable ? stackableList : equipmentList;
        if (pvf is null ||
            !definition.Valid ||
            !index.TryGetValue(id, out string? relPath) ||
            count == 0 ||
            count > int.MaxValue ||
            (!definition.Stackable && count != 1))
        {
            return false;
        }

        string prefix = definition.Stackable ? "stackable/" : "equipment/";
        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(pvf.ReadText(prefix + relPath));
        if (!info.Valid)
            return false;

        equipmentType = info.EquipmentType;
        grant.Item.Space = definition.Space;
        grant.Item.ItemKey = id;
        grant.Item.ItemCount = count;
        grant.Item.Durability = info.Durability;
        if (!definition.Stackable)
            grant.Item.QualitySeed = ItemQualityRules.NewEquipmentQualitySeed();
        grant.Item.Sealed = !definition.Stackable &&
                            (info.Attach == "`[sealing]`" || info.Attach == "`[sealing trade]`");
        grant.Begin = definition.Begin;
        grant.End = definition.End;
        grant.Stackable = definition.Stackable;
        grant.StackLimit = definition.StackLimit;
        if (definition.Stackable && definition.Space == 0 && definition.Begin == 41 && definition.End == 72)
        {
            grant.ExtraStackBegin = 3;
            grant.ExtraStackEnd = 8;
        }
        return true;
    }

    public static bool AppendItemRewardGrants(
        PvfReader? pvf,
        IReadOnlyDictionary<uint, string> stackableList,
        IReadOnlyDictionary<uint, string> equipmentList,
        Func<uint, ItemDefinition> resolveItemDefinition,
        uint id,
        uint count,
        List<QuestItemGrant> grants,
        long expiresAt = 0)
    {
        ItemDefinition rule = resolveItemDefinition(id);
        if (!rule.Valid || count == 0 || (!rule.Stackable && count > 100 - grants.Count))
            return false;

        uint rows = rule.Stackable ? 1u : count;
        if (grants.Count + rows > 100)
            return false;

        for (uint i = 0; i < rows; i++)
        {
            if (!MakeItemRewardGrant(pvf, stackableList, equipmentList, resolveItemDefinition, id, rule.Stackable ? count : 1u, out QuestItemGrant grant))
                return false;
            grant.Item.ExpiresAt = expiresAt;
            grants.Add(grant);
        }
        return true;
    }

    public static bool MakeItemRewardGrant(
        GameServices services,
        uint id,
        uint count,
        out QuestItemGrant grant)
        => MakeItemRewardGrant(
            services.Pvf,
            services.StackableList,
            services.EquipmentList,
            services.ResolveItemDefinition,
            id,
            count,
            out grant,
            out _);

    public static bool MakeItemRewardGrant(
        GameServices services,
        uint id,
        uint count,
        out QuestItemGrant grant,
        out string equipmentType)
        => MakeItemRewardGrant(
            services.Pvf,
            services.StackableList,
            services.EquipmentList,
            services.ResolveItemDefinition,
            id,
            count,
            out grant,
            out equipmentType);

    public static bool AppendItemRewardGrants(
        GameServices services,
        uint id,
        uint count,
        List<QuestItemGrant> grants,
        long expiresAt = 0)
        => AppendItemRewardGrants(
            services.Pvf,
            services.StackableList,
            services.EquipmentList,
            services.ResolveItemDefinition,
            id,
            count,
            grants,
            expiresAt);
}

/// <summary>
/// 特殊非背包直接生效型奖励结果（对应 special_reward_grant.h SpecialRewardResult）。
/// </summary>
public enum SpecialRewardResult
{
    Item,
    Applied,
    Invalid,
}

/// <summary>
/// 复活币、金库升级券与契约直充奖励分发规则（对应 special_reward_grant.h）。
/// </summary>
public static class SpecialRewardGrantRules
{
    public static ushort CargoRewardCapacity(uint item)
    {
        if (item == 50) return 24;
        if (item is >= 57 and <= 62) return (ushort)(40 + (item - 57) * 16);
        if (item == 68) return 72;
        if (item == 110) return 40;
        if (item == 415) return 56;
        return 0;
    }

    public static SpecialRewardResult AppendSpecialReward(
        IReadOnlyDictionary<ushort, PremiumDefinition> premiumCatalog,
        uint item,
        uint count,
        uint days,
        AccountTrade trade)
    {
        if (count == 0 || count > int.MaxValue)
            return SpecialRewardResult.Invalid;

        if (item == 1)
        {
            if (days != 0 || count > (uint)int.MaxValue - trade.RevivalCredit)
                return SpecialRewardResult.Invalid;
            trade.RevivalCredit += count;
            return SpecialRewardResult.Applied;
        }

        ushort capacity = CargoRewardCapacity(item);
        if (capacity != 0)
        {
            if (days != 0)
                return SpecialRewardResult.Invalid;
            // 礼包承诺直升该档容量，重复获得不降级现有金库容量
            trade.CargoTargetCapacity = Math.Max(trade.CargoTargetCapacity, capacity);
            return SpecialRewardResult.Applied;
        }

        if (PremiumRules.ResolvePremiumPurchase(item, 1, premiumCatalog, out _))
        {
            if (days != 0 || !PremiumRules.ResolvePremiumPurchase(item, count, premiumCatalog, out PremiumPurchase premium))
                return SpecialRewardResult.Invalid;
            trade.RewardPremiums.Add(premium);
            return SpecialRewardResult.Applied;
        }

        return SpecialRewardResult.Item;
    }

    public static SpecialRewardResult AppendSpecialReward(
        GameServices services,
        uint item,
        uint count,
        uint days,
        AccountTrade trade)
        => AppendSpecialReward(services.PremiumDefinitions(), item, count, days, trade);
}
