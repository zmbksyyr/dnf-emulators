#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal sealed record EpicChangeOutcome(CharRow Row, int Slot, uint Input, uint Output);

    // 史诗装备变换：原位替换背包里的 Lv100 史诗，消耗 20 个金光细沙。
    // 保留强化/增幅/附魔/徽章/遴选/魔法封印/耐久/登记引用（只把物品 ID 改写到记录里）。
    internal EpicChangeOutcome? ConvertEpic(CharRow expected, int slot, uint input, out string reason)
    {
        reason = "请放入可变换的 Lv100 史诗装备。";
        if (expected == null || expected.Level < 100 || !EpicChangeCatalog.Eligible(input)) return null;
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        var inv = GetInventory(expected);
        if (!AllowedBagPosition(expected, input, slot) ||
            !CraftBagRow(expected, root, inv, slot, input) ||
            !inv.Any(x => x.Slot == slot && x.ItemId == input && x.Count == 1)) return null;

        var craft = GetCraftState(expected).GetValueOrDefault(slot);
        if (craft != null && (craft.Item != input || craft.Fusion != null ||
            craft.GrowthUntil != 0 || craft.PrivilegeLease != 0 || craft.PurifiedSoul || craft.NoEpicExchange))
        {
            reason = "该装备已融合或属于不可变换的史诗装备。";
            return null;
        }
        var ability = GetChangeAbility(expected).GetValueOrDefault(slot);
        if (ability != null && ability.Item != input) return null;

        uint output = EpicChangeCatalog.Draw(input);
        if (output == 0 || output == input)
        {
            reason = "当前没有可变换的装备结果。";
            return null;
        }

        reason = $"金光细沙不足（每次变换需要 {EpicChangeCatalog.SandCost} 个）。";
        var lines = new List<(uint, int, long, long)>();
        if (!PlanLandMaterial(expected, EpicChangeCatalog.Sand, EpicChangeCatalog.SandCost, lines)) return null;

        reason = "装备或材料状态有变化，请重新打开变换窗口。";
        if (PrepareBagRemoval(expected, lines, out var bag) is not { } bagRoot) return null;
        int at = bag.FindIndex(x => x.Slot == slot && x.ItemId == input && x.Count == 1);
        if (at < 0) return null;
        bag[at] = (slot, output, 1);
        int maxDur = RepairCatalog.MaxDurability((int)output);
        if (maxDur > 0)
        {
            var dur = bagRoot["durability"] as JsonObject ?? new JsonObject();
            dur[slot.ToString()] = maxDur;
            bagRoot["durability"] = dur;
        }
        if (craft != null)
        {
            if (bagRoot["equipment_craft"]?[slot.ToString()] is not JsonObject current) return null;
            current[nameof(CraftState.Item)] = output;
        }

        string state = WriteReceivedItems(expected, bagRoot.ToJsonString(), bag);
        if (state == null) return null;
        if (ability != null) state = WithChangeAbility(state, slot, output, ability.Packed);
        state = UpdateRegisteredGear(expected, state, slot, output);

        var check = expected with { StateJson = state };
        if (GetCraftState(check).TryGetValue(slot, out var updated) && updated.Item != output) return null;
        if (ability != null)
        {
            var after = GetChangeAbility(check).GetValueOrDefault(slot);
            if (after == null || after.Item != output || after.Packed != ability.Packed) return null;
        }
        if (!GetInventory(check).OrderBy(x => x.Slot).SequenceEqual(bag.OrderBy(x => x.Slot))) return null;
        var saved = CommitCharacterState(expected, state);
        return saved == null ? null : new(saved, slot, input, output);
    }
}
