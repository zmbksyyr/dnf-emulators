using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 统一 NPC 购买扣费与发放：规则来自 NpcShopCatalog（PVF itemshop + 商品脚本）。
// 普通商店不再按商店/材料逐个写死；赛丽亚商店也在其中。
public sealed partial class CharStore
{
    // 客户端克隆的 10319281 与 10312874 是同一个「时间引导石」，服务端统一发放 10312874。
    private static long NpcShopGrantItem(long item) => item == 10319281L ? 10312874L : item;

    public const long SaintCoin = 490709560L;
    // 史上两种旧圣者金币：490707440（2020 旧币）、490708123（旧，客户端说明可在赛丽亚商店换新币）。
    // 新商店统一收 490709560；登录时把旧币 1:1 合并为新币，避免界面“持有(大区)=0”。
    public CharRow MigrateSaintCoins(CharRow expected)
    {
        if (expected == null) return expected;
        var inv = GetInventory(expected);
        var legacy = inv.Where(i => i.ItemId is 490707440L or 490708123L).ToArray();
        if (legacy.Length == 0) return expected;
        long legacyTotal = legacy.Sum(i => i.Count);
        long existing = inv.Where(i => i.ItemId == SaintCoin).Sum(i => i.Count);
        long total = Math.Min(int.MaxValue, existing + legacyTotal);
        if (total <= 0) return expected;
        int targetSlot = inv.FirstOrDefault(i => i.ItemId == SaintCoin).Slot;
        if (targetSlot == 0) targetSlot = legacy[0].Slot;
        inv.RemoveAll(i => i.ItemId is 490707440L or 490708123L or SaintCoin);
        inv.Add((targetSlot, SaintCoin, total));
        return CommitCharacterState(expected, WithInventory(expected.StateJson, inv)) ?? expected;
    }

    // 历史存档里的圣者金币/世界树果实等共享材料可能落在消耗品栏（65-120）。
    // 进入城镇时迁到材料栏 121-176（槽位冲突顺延到下一个空位）。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> PvfAccountCommonFlags = new();

    // PVF 道具脚本里带 [stack in account common item inventory] 的道具属于大区共享材料，
    // 客户端按 op13 list=45 的大区共享列表统计持有数（如金色细沙 490025851）。
    public static bool IsPvfAccountCommon(long itemId)
    {
        if (itemId <= 0 || itemId > uint.MaxValue || !PvfResources.Available) return false;
        return PvfAccountCommonFlags.GetOrAdd(itemId, static id =>
            PvfResources.TryReadByListId("list/stackable.lst", (uint)id, out _, out string script)
            && script.Contains("[stack in account common item inventory]", StringComparison.OrdinalIgnoreCase));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, bool> PvfAccountMaterialFlags = new();

    // PVF 道具脚本里带 [stack in account inventory] 1 的道具属于账号材料，
    // 100 客户端按 op13 list=44 的账号材料栏统计持有数（如不渝之咏 10308807）。
    // 注意它与空标记 [stack in account common item inventory]（list=45）不是同一容器。
    public static bool IsPvfAccountMaterial(long itemId)
    {
        if (itemId <= 0 || itemId > uint.MaxValue || !PvfResources.Available) return false;
        return PvfAccountMaterialFlags.GetOrAdd(itemId, static id =>
        {
            const string tag = "[stack in account inventory]";
            if (!PvfResources.TryReadByListId("list/stackable.lst", (uint)id, out _, out string script)) return false;
            int at = script.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            int p = at + tag.Length;
            while (p < script.Length && char.IsWhiteSpace(script[p])) p++;
            return p < script.Length && script[p] == '1' && (p + 1 >= script.Length || !char.IsDigit(script[p + 1]));
        });
    }

    public CharRow NormalizeAccountCommonSlots(CharRow expected)
    {
        if (expected == null) return expected;
        var inv = GetInventory(expected);
        bool changed = false;
        foreach (var item in inv.Where(i => NpcShopCatalog.Current.IsAccountCommon(i.ItemId) && (i.Slot < 121 || i.Slot > 176)).ToArray())
        {
            var used = inv.Select(i => i.Slot).ToHashSet();
            int target = FirstFreeSlot(used, 121, 176);
            if (target < 0) break;
            int at = inv.FindIndex(i => i.Slot == item.Slot);
            if (at < 0) continue;
            inv[at] = (target, item.ItemId, item.Count);
            changed = true;
        }
        return changed ? CommitCharacterState(expected, WithInventory(expected.StateJson, inv)) ?? expected : expected;
    }

    private int GetAccountNpcShopUsed(string account, string limitKey)
    {
        int maxUsed = 0;
        foreach (var ch in ListCharacters(account))
        {
            var node = JsonNode.Parse(ch.StateJson)?["npc_shop_limits"]?[limitKey];
            if (node != null && int.TryParse(node.ToString(), out int v) && v > maxUsed) maxUsed = v;
        }
        return maxUsed;
    }

    private static string WithNpcShopLimit(string state, string limitKey, int count)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        var limits = root["npc_shop_limits"] as JsonObject ?? new JsonObject();
        limits[limitKey] = count;
        root["npc_shop_limits"] = limits;
        return root.ToJsonString();
    }

    // C707 限购次数查询：按 NPC 投影该 NPC 商店限购商品的已购次数。
    // 100 客户端 ACK707 为 4 张限购表（0/1 角色 新/旧、2/3 账号 新/旧），新式 [purchase limit] 落 0/2。
    public List<(byte Group, long Product, int Purchased)> GetNpcShopPurchaseCounts(CharRow row, uint npc, DateTimeOffset now)
    {
        var rows = new Dictionary<(byte Group, long Product), int>();
        if (row == null) return new();
        if(npc is 100000827 or 100000828 or 100000830 or 100000388 or 100000389 or 100000390){
            var state=GetSeason(row.AccountId);state.Reset(now);
            return Stella21.Items.Where(o=>o.Limit>0&&state.Counts.GetValueOrDefault(o.Key)>0)
                .Select(o=>((byte)0,(long)o.Id,state.Counts[o.Key])).ToList();
        }
        // C707 reads the same counters as the Blade badge transaction, across all three merchants.
        if(npc is 100000381 or 100000382 or 100000383 or 100000824 or 100000819 or 100000820 &&
           JsonNode.Parse(row.StateJson)?["blade_song"]?["shop"] is JsonObject bladeShop)
        {
            string week=DungeonCountsWeek(now)+":";
            foreach(var offer in BladeSongShopCatalog.Offers.Where(o=>o.Enabled && o.PriceVerified && o.LimitCount>0 && Blade2021.FoshaItem(o.Item)))
            {
                string key=offer.Item.ToString(System.Globalization.CultureInfo.InvariantCulture);
                int used=0;
                if(offer.LimitKind=="weekly"){
                    string stamp=bladeShop["weekly"]?[key]?.GetValue<string>()??"";
                    if(stamp.StartsWith(week,StringComparison.Ordinal))int.TryParse(stamp.AsSpan(week.Length),out used);
                }else if(offer.LimitKind=="accumulate")used=bladeShop["counts"]?[key]?.GetValue<int>()??0;
                if(used>0)rows[(0,offer.Item)]=used;
            }
        }
        foreach (var (shop, item, offer) in NpcShopCatalog.Current.OffersForNpc(npc))
        {
            // 攻坚商店无归属 NPC，限购键统一用 0，避免购买时的 npc 与 C707 查询的 npc 不一致。
            uint limitNpc = NpcShopCatalog.Current.IsOrphanShop(shop) ? 0u : npc;
            foreach (var lim in offer.Limits)
            {
                string pKey = $"{limitNpc}:{shop}:{item}:{lim.Period}:{LimitPeriodKey(lim.Period, now)}";
                int used = lim.Account
                    ? GetAccountNpcShopUsed(row.AccountId, pKey)
                    : (JsonNode.Parse(row.StateJson)?["npc_shop_limits"]?[pKey]?.GetValue<int>() ?? 0);
                if (used <= 0) continue;
                byte group = lim.Account ? (byte)2 : (byte)0;
                if (!rows.TryGetValue((group, item), out int prev) || used > prev) rows[(group, item)] = used;
            }
        }
        return rows.OrderBy(kv => kv.Key.Group).ThenBy(kv => kv.Key.Product)
            .Select(kv => (kv.Key.Group, kv.Key.Product, kv.Value)).ToList();
    }

    public NpcBuyResult? BuyNpcShop(CharRow row, uint npc, uint shop, long item, uint quantity, DateTimeOffset now)
    {
        if (quantity > 65535) return null;
        var offer = NpcShopCatalog.Current.Find(npc, shop, item);
        if (offer == null) return null;
        uint qty = quantity == 0 && !offer.Stackable ? 1u : quantity;
        if (qty < 1 || (!offer.Stackable && qty != 1)) return null;
        if (row.Level < offer.MinLevel) return null;

        if (offer.Limits.Length > 0)
        {
            foreach (var lim in offer.Limits)
            {
                uint limitNpc = NpcShopCatalog.Current.IsOrphanShop(shop) ? 0u : npc;
                string pKey = $"{limitNpc}:{shop}:{item}:{lim.Period}:{LimitPeriodKey(lim.Period, now)}";
                int used = lim.Account
                    ? GetAccountNpcShopUsed(row.AccountId, pKey)
                    : (JsonNode.Parse(row.StateJson)?["npc_shop_limits"]?[pKey]?.GetValue<int>() ?? 0);
                if (used + (long)qty > lim.Count) return null;
            }
        }

        long goldCost = checked(offer.Price * qty);
        if (goldCost > GetGold(row) || goldCost > int.MaxValue) return null;

        var inv = GetInventory(row);
        for (int i = 0; i + 1 < offer.Materials.Length; i += 2)
        {
            long material = offer.Materials[i];
            long need = checked(offer.Materials[i + 1] * qty);
            if (inv.Where(x => x.ItemId == material).Sum(x => x.Count) < need) return null;
            foreach (var src in inv.Where(x => x.ItemId == material).ToArray())
            {
                int take = (int)Math.Min(need, src.Count);
                ConsumeFromSlot(inv, src.Slot, src.ItemId, take);
                need -= take;
                if (need == 0) break;
            }
        }

        long grant = NpcShopGrantItem(item);
        int slot;
        string next;
        if (IsPetGrant(grant))
        {
            var pets = PetInventory.Read(row);
            if (!TryPlacePet(pets,grant,qty,out slot)) return null;
            next = WithGold(WithInventory(PetInventory.Write(row.StateJson,PetInventory.NormalizeSeeds(pets)),inv), GetGold(row)-(int)goldCost);
        }
        else if (MedalDaphne.Dedicated(grant))
        {
            // 110: 公会勋章与守护珠进入专属背包 list38，不占主背包格。
            var bag = GetMedals(row);
            var trial = bag.Select(x => x with { }).ToList();
            if (!TryAddMedals(trial, new[] { (grant, (long)qty) })) return null;
            slot = trial.Where(x => x.Item == grant).OrderBy(x => x.Slot).Last().Slot;
            next = WithGold(WithInventory(WithMedals(row.StateJson, trial), inv), GetGold(row) - (int)goldCost);
        }
        else
        {
            var old = inv.FirstOrDefault(x => x.ItemId == grant);
            if (old.ItemId > 0)
            {
                slot = old.Slot;
                long total = checked(old.Count + qty);
                if (total > int.MaxValue) return null;
                inv.Remove(old);
                inv.Add((slot, grant, total));
            }
            else
            {
                var range = CategoryRange(grant);
                slot = FirstFreeSlot(inv.Select(x => x.Slot).ToHashSet(), range.Start, range.End);
                if (slot < 0) return null;
                inv.Add((slot, grant, qty));
            }
            next = WithGold(WithInventory(row.StateJson, inv), GetGold(row) - (int)goldCost);
        }
        foreach (var lim in offer.Limits)
        {
            uint limitNpc = NpcShopCatalog.Current.IsOrphanShop(shop) ? 0u : npc;
            string pKey = $"{limitNpc}:{shop}:{item}:{lim.Period}:{LimitPeriodKey(lim.Period, now)}";
            int used = lim.Account
                ? GetAccountNpcShopUsed(row.AccountId, pKey)
                : (JsonNode.Parse(row.StateJson)?["npc_shop_limits"]?[pKey]?.GetValue<int>() ?? 0);
            next = WithNpcShopLimit(next, pKey, used + (int)qty);
        }

        var saved = CommitCharacterState(row, next);
        return saved == null ? null : new NpcBuyResult(saved, slot, grant, qty);
    }
}
