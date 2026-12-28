using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed record MiangCraftOutcome(CharRow? Row, uint ErrorCode, int ResultSlot, long ResultItemId);

    private static string LimitPeriodKey(string period, DateTimeOffset nowUtc)
    {
        // DNF CN resets at 06:00 UTC+8 (22:00 UTC previous day); use UTC+8 minus 6h
        var cn = nowUtc.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return period.ToLowerInvariant() switch
        {
            "daily" or "day" => $"d:{cn:yyyy-MM-dd}",
            "weekly" or "week" => $"w:{ISOWeek.GetYear(cn.DateTime)}-W{ISOWeek.GetWeekOfYear(cn.DateTime):D2}",
            "monthly" or "month" => $"m:{cn:yyyy-MM}",
            _ => "all"
        };
    }

    private int GetAccountShopUsed(string account, string limitKey)
    {
        var chars = ListCharacters(account);
        int maxUsed = 0;
        foreach (var ch in chars)
        {
            var node = JsonNode.Parse(ch.StateJson)?["miang_shop_limits"]?[limitKey];
            if (node != null && int.TryParse(node.ToString(), out int v) && v > maxUsed) maxUsed = v;
        }
        return maxUsed;
    }

    private static string WithShopLimit(string state, string limitKey, int count)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        var limits = root["miang_shop_limits"] as JsonObject ?? new JsonObject();
        limits[limitKey] = count;
        root["miang_shop_limits"] = limits;
        return root.ToJsonString();
    }

    internal List<(byte Group, long Product, int Purchased)> GetMiangPurchaseCounts(CharRow row, DateTimeOffset now)
    {
        // C707 reads four counted lists: item and group limits for each owner.
        var rows = new List<(byte Group, long Product, int Purchased)>();
        var offers = MiangCatalog.Current.ShopOffersByKey.Values
            .SelectMany(o => o.Limits.Where(l => l.Owner == "account").Select(l => (o,l)))
            .GroupBy(x => x.o.ItemId);
        var states = ListCharacters(row.AccountId)
            .Select(c => JsonNode.Parse(c.StateJson)?["miang_shop_limits"]).ToArray();
        foreach (var group in offers)
        {
            int count = 0;
            foreach (var (o,l) in group)
            {
                string key = $"{o.ShopId}:{o.ItemId}:{l.Period}:{LimitPeriodKey(l.Period, now)}";
                foreach (var state in states)
                    if (int.TryParse(state?[key]?.ToString(), out int used)) count = Math.Max(count, used);
            }
            if (count > 0) rows.Add((2, group.Key, count));
        }
        var season=GetSeason(row.AccountId);season.Reset(now);
        foreach(var offer in SeasonCatalog.Data.Shop.DistinctBy(o=>o.Item))
        {
            int used=season.Counts.GetValueOrDefault(offer.Key);
            if(used>0)rows.Add((2,offer.Item,used));
        }
        return rows.OrderBy(r=>r.Group).ThenBy(r=>r.Product).ToList();
    }

    internal byte[] MiangPurchaseCounts(CharRow row, DateTimeOffset now) =>
        Packets.ShopPurchaseCounts707(GetMiangPurchaseCounts(row, now));

    // C707 统一限购查询：同一 ACK 内合并 NPC 商店、未央商店与赛季商店的限购计数，
    // 避免 707 被未央专用逻辑独占后森中仙灵等 NPC 商店永远回 0/1。
    public List<(byte Group, long Product, int Purchased)> GetShopPurchaseCounts(CharRow row, uint npc, DateTimeOffset now)
    {
        var rows = new Dictionary<(byte Group, long Product), int>();
        if (row == null) return new();
        foreach (var c in GetNpcShopPurchaseCounts(row, npc, now).Concat(GetMiangPurchaseCounts(row, now)))
            if (!rows.TryGetValue((c.Group, c.Product), out int prev) || c.Purchased > prev)
                rows[(c.Group, c.Product)] = c.Purchased;
        return rows.OrderBy(kv => kv.Key.Group).ThenBy(kv => kv.Key.Product)
            .Select(kv => (kv.Key.Group, kv.Key.Product, kv.Value)).ToList();
    }

    public NpcBuyResult? BuyMiangShop(CharRow row, uint npc, uint shop, long item, uint quantity, DateTimeOffset now)
    {
        if (quantity < 1 || quantity > 65535) return null;
        // Yun Ke at Weiyang uses NPC 400001122; the extracted shop is also
        // served by the raid-zone Yun Ke (400001145). Same PVF shop, same prices.
        uint catalogNpc = npc == 400001122 && shop == 400000109 ? 400001145u : npc;
        if (!MiangCatalog.Current.ShopOffersByKey.TryGetValue((catalogNpc, shop, item), out var offer)) return null;
        if ((offer.SinglePurchase && quantity != 1) || row.Level < offer.MinimumPurchaseLevel) return null;

        // Check daily/weekly/monthly limits
        if(item is >=490017338 and <=490017341)
        {
            if(offer.Gold!=0 || offer.Limits.Any() || offer.Materials is not [var price] ||
                price.Item!=item-4 || !price.AccountCommon)return null;
            return ExchangeFragments(row,item,quantity,checked(price.Amount*quantity));
        }
        var limitUpdates = new List<(string Key, int NextCount)>();
        foreach (var lim in offer.Limits)
        {
            string pKey = $"{shop}:{item}:{lim.Period}:{LimitPeriodKey(lim.Period, now)}";
            int used = lim.Owner.Equals("account", StringComparison.OrdinalIgnoreCase)
                ? GetAccountShopUsed(row.AccountId, pKey)
                : (JsonNode.Parse(row.StateJson)?["miang_shop_limits"]?[pKey]?.GetValue<int>() ?? 0);
            if (used + quantity > lim.Maximum) return null;
            limitUpdates.Add((pKey, used + (int)quantity));
        }

        var inv = GetInventory(row);
        long goldCost = checked(offer.Gold * quantity);
        if (goldCost > GetGold(row)) return null;

        foreach (var cost in offer.Materials)
        {
            long need = checked(cost.Amount * quantity);
            if (inv.Where(i => i.ItemId == cost.Item).Sum(i => i.Count) < need) return null;
            foreach (var src in inv.Where(i => i.ItemId == cost.Item).ToArray())
            {
                int take = (int)Math.Min(need, src.Count);
                ConsumeFromSlot(inv, src.Slot, src.ItemId, take);
                need -= take;
                if (need == 0) break;
            }
        }

        string nextState = WithGold(WithInventory(row.StateJson, inv), GetGold(row) - (int)goldCost);
        int outSlot;
        if (JadeInventory.IsCompass(item))
        {
            if (quantity != 1) return null;
            var compasses = JadeInventory.ReadCompassState(nextState);
            outSlot = JadeInventory.FreeCompassSlot(compasses);
            if (outSlot < 0) return null;
            nextState = JadeInventory.AddCompass(nextState, outSlot, item, JadeInventory.CreateCompass(item));
        }
        else if (JadeInventory.IsJade(item))
        {
            if (quantity != 1) return null;
            var jades = JadeInventory.ReadState(nextState);
            outSlot = JadeInventory.FreeSlot(jades, item);
            if (outSlot < 0) return null;
            nextState = JadeInventory.Add(nextState, outSlot, item, JadeInventory.Create(item, 1));
        }
        else
        {
            var old = inv.FirstOrDefault(i => i.ItemId == item);
            outSlot = old.ItemId > 0 ? old.Slot : FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), CategoryRange(item).Start, CategoryRange(item).End);
            if (outSlot < 0) return null;
            long total = checked(old.Count + quantity);
            if (total > int.MaxValue) return null;
            if (old.ItemId > 0) inv.Remove(old);
            inv.Add((outSlot, item, total));
            nextState = WithGold(WithInventory(row.StateJson, inv), GetGold(row) - (int)goldCost);
        }

        foreach (var (k, v) in limitUpdates)
            nextState = WithShopLimit(nextState, k, v);

        var saved = CommitCharacterState(row, nextState);
        return saved == null ? null : new NpcBuyResult(saved, outSlot, item, quantity);
    }

    public (CharRow? Row, List<(ushort Slot, uint ItemId, uint Granted)>? Rewards) CommitMiangDisassembly(CharRow expected, IReadOnlyList<ushort> slots)
    {
        if (expected == null || slots.Count == 0 || slots.Distinct().Count() != slots.Count || slots.Any(s => s > 199))
            return (null, null);

        var jades = JadeInventory.Read(expected);
        var rewardMap = new Dictionary<uint, uint>();
        foreach (ushort slot in slots)
        {
            var item = jades.FirstOrDefault(i => i.Slot == slot);
            if (item == null) return (null, null);
            var odd = MiangCatalog.Current.FindOdd(item.ItemId);
            if (odd == null) return (null, null);
            var dj = MiangCatalog.Current.GetDisjointCost(odd);
            if (dj == null || dj.Count <= 0) return (null, null);
            uint mat = (uint)dj.Material;
            rewardMap[mat] = checked(rewardMap.GetValueOrDefault(mat) + (uint)dj.Count);
        }

        jades.RemoveAll(i => slots.Contains((ushort)i.Slot));
        var inv = GetInventory(expected);
        var granted = new List<(ushort Slot, uint ItemId, uint Granted)>();
        foreach (var (matId, qty) in rewardMap)
        {
            int at = inv.FindIndex(i => i.ItemId == matId);
            int slot;
            if (at >= 0)
            {
                var old = inv[at];
                slot = old.Slot;
                inv[at] = (slot, old.ItemId, checked(old.Count + qty));
            }
            else
            {
                var range = CategoryRange(matId);
                slot = FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), range.Start, range.End);
                if (slot < 0) return (null, null);
                inv.Add((slot, matId, qty));
            }
            granted.Add(((ushort)slot, matId, qty));
        }

        string nextState = JadeInventory.WriteState(WithInventory(expected.StateJson, inv), jades);
        var saved = CommitCharacterState(expected, nextState);
        return (saved, saved == null ? null : granted);
    }

    private static bool TryChargeMiangCost(List<(int Slot, long ItemId, long Count)> inv, ref int gold, MiangCatalog.CraftCost cost, int preferredMaterialSlot, out uint err)
    {
        err = 0;
        if (cost.Gold > 0 && gold < cost.Gold) { err = 1; return false; }
        if (cost.Count > 0)
        {
            if(!inv.Any(i=>i.Slot==preferredMaterialSlot && i.ItemId==cost.Material)){err=2;return false;}
            long have = inv.Where(i => i.ItemId == cost.Material).Sum(i => i.Count);
            if (have < cost.Count) { err = 2; return false; }
            int need = cost.Count;
            var sources = inv.Where(i => i.ItemId == cost.Material)
                .OrderBy(i => i.Slot == preferredMaterialSlot ? 0 : 1)
                .ThenBy(i => i.Slot)
                .ToArray();
            foreach (var src in sources)
            {
                int take = (int)Math.Min(need, src.Count);
                ConsumeFromSlot(inv, src.Slot, src.ItemId, take);
                need -= take;
                if (need == 0) break;
            }
        }
        gold -= cost.Gold;
        return true;
    }

    private static string OddAttachState(MiangCatalog.OddDef odd, byte[] raw)
    {
        if (odd.Attach == "trade") return "trade";
        return raw[13] == 0 ? "unseal" : "seal";
    }

    public MiangCraftOutcome CommitMiangOddCompound(CharRow expected, byte materialMode, int slotA, int idA, int slotB, int idB, int materialSlot)
    {
        if (slotA == slotB || slotA < 0 || slotA > 199 || slotB < 0 || slotB > 199)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var jades = JadeInventory.Read(expected);
        var itemA = jades.FirstOrDefault(i => i.Slot == slotA);
        var itemB = jades.FirstOrDefault(i => i.Slot == slotB);
        if (itemA == null || itemB == null || itemA.ItemId != idA || itemB.ItemId != idB)
            return new(null, 4, -1, 0);

        var oddA = cat.FindOdd(itemA.ItemId);
        var oddB = cat.FindOdd(itemB.ItemId);
        if (oddA == null || oddB == null || oddA.Real != oddB.Real)
            return new(null, 4, -1, 0);

        var higher = MiangCatalog.RarityRank(oddA.Rarity) >= MiangCatalog.RarityRank(oddB.Rarity) ? oddA : oddB;
        var cost = cat.GetCompoundCost(higher, materialMode == 1);
        if (cost == null) return new(null, 4, -1, 0);

        var inv = GetInventory(expected);
        int gold = GetGold(expected);
        if (!TryChargeMiangCost(inv, ref gold, cost, materialSlot, out uint err))
            return new(null, err, -1, 0);

        // Roll attach type
        var attachRates = cat.GetCompoundRates(oddA.Real, "trade", OddAttachState(oddA, itemA.Raw), OddAttachState(oddB, itemB.Raw));
        string attach = new[] { "trade", "seal", "unseal" }[MiangCatalog.PickWeight(attachRates)];

        // Roll rank / rarity
        MiangCatalog.VirtualAlgorithm? vAlg = null;
        int rank;
        if (oddA.Real)
        {
            var rRates = cat.GetCompoundRates(true, "rarity", MiangCatalog.RarityName(oddA.Rarity), MiangCatalog.RarityName(oddB.Rarity));
            rank = MiangCatalog.PickWeight(rRates) + 1;
        }
        else
        {
            var algs = cat.Data.VirtualAlgorithms;
            vAlg = algs[MiangCatalog.PickWeight(algs.Select(a => a.Weight).ToArray())];
            int baseRank = vAlg.Grade.StartsWith("random_grade", StringComparison.Ordinal)
                ? 1 + RandomNumberGenerator.GetInt32(2)
                : Math.Max(MiangCatalog.RarityRank(oddA.Rarity), MiangCatalog.RarityRank(oddB.Rarity));
            int delta = vAlg.Grade.EndsWith("_p", StringComparison.Ordinal) ? 1 : (vAlg.Grade.EndsWith("_m", StringComparison.Ordinal) ? -1 : 0);
            rank = Math.Clamp(baseRank + delta, 1, 2);
        }

        int? pickOne = vAlg?.Options == "random_1pick" ? RandomNumberGenerator.GetInt32(2) : null;
        var templates = (oddA.Real ? cat.Data.RealOddTemplates : cat.Data.VirtualOddTemplates)
            .Where(t => t.Attach == attach && t.Rank == rank)
            .ToArray();

        if (!oddA.Real)
        {
            var allowedMounts = (pickOne == 0 ? oddA.Mounts : pickOne == 1 ? oddB.Mounts : oddA.Mounts.Concat(oddB.Mounts)).ToHashSet();
            var filtered = templates.Where(t => t.Mounts.All(allowedMounts.Contains)).ToArray();
            if (filtered.Length > 0) templates = filtered;
        }
        if (templates.Length == 0) return new(null, 4, -1, 0);

        var chosenTpl = templates[RandomNumberGenerator.GetInt32(templates.Length)];
        var resOdd = cat.FindOdd(chosenTpl.ItemId);
        if (resOdd == null) return new(null, 4, -1, 0);

        var raw = new byte[153];
        BitConverter.GetBytes((uint)chosenTpl.ItemId).CopyTo(raw, 2);
        BitConverter.GetBytes(999999998u).CopyTo(raw, 6);
        raw[13] = (byte)(attach == "seal" ? 1 : 0);

        var srcRawA = pickOne == 1 ? itemB.Raw : itemA.Raw;
        var srcRawB = pickOne.HasValue ? new byte[153] : itemB.Raw;
        var pool = new List<(byte Val, byte Type)>();
        for (int i = 0; i < 4; i++)
        {
            if (srcRawA[128 + i] != 0) pool.Add((srcRawA[132 + i], srcRawA[128 + i]));
            if (srcRawB[128 + i] != 0) pool.Add((srcRawB[132 + i], srcRawB[128 + i]));
        }
        // Shuffle pool
        for (int i = pool.Count - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }

        var optDefs = oddA.Real ? cat.Data.RealOddOptions : cat.Data.VirtualOddOptions;
        for (int i = 0; i < rank && pool.Count > 0; i++)
        {
            var candidates = oddA.Real
                ? pool
                : pool.Where(p => optDefs.Any(o => o.Id == p.Type && o.Mount == resOdd.Mounts[Math.Min(i, resOdd.Mounts.Length - 1)])).ToList();
            if (candidates.Count == 0) continue;
            var picked = candidates[i % candidates.Count];
            raw[128 + i] = picked.Type;
            raw[132 + i] = vAlg?.Options == "divide_pick" ? (byte)Math.Max(1, picked.Val / 2) : picked.Val;
        }

        int power = oddA.Real
            ? Enumerable.Range(0, 4).Sum(k => Math.Abs((int)(sbyte)raw[132 + k])) * cat.Data.PowerSeparation
            : cat.VirtualOddPower(raw);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(136), (ushort)Math.Min(power, 65535));

        jades.RemoveAll(i => i.Slot == slotA || i.Slot == slotB);
        int outSlot = JadeInventory.FreeSlot(jades, chosenTpl.ItemId);
        if (outSlot < 0) return new(null, 4, -1, 0);
        BitConverter.GetBytes((ushort)outSlot).CopyTo(raw, 0);
        jades.Add(new(outSlot, chosenTpl.ItemId, raw));

        string nextState = JadeInventory.WriteState(WithGold(WithInventory(expected.StateJson, inv), gold), jades);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, outSlot, chosenTpl.ItemId);
    }

    public MiangCraftOutcome CommitMiangOddSeal(CharRow expected, int slot, int itemId, int materialSlot)
    {
        if (slot < 0 || slot > 199) return new(null, 4, -1, 0);
        var cat = MiangCatalog.Current;
        var jades = JadeInventory.Read(expected);
        var target = jades.FirstOrDefault(i => i.Slot == slot);
        if (target == null || target.ItemId != itemId) return new(null, 4, -1, 0);
        var odd = cat.FindOdd(target.ItemId);
        if (odd == null || odd.Attach != "sealing" || target.Raw[13] != 0) return new(null, 4, -1, 0);

        var cost = cat.SealCost(odd, target.Raw);
        var inv = GetInventory(expected);
        int gold = GetGold(expected);
        if (!TryChargeMiangCost(inv, ref gold, cost, materialSlot, out uint err))
            return new(null, err, -1, 0);

        var raw = (byte[])target.Raw.Clone();
        raw[13] = 1;
        jades.Remove(target);
        jades.Add(target with { Raw = raw });

        string nextState = JadeInventory.WriteState(WithGold(WithInventory(expected.StateJson, inv), gold), jades);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, slot, target.ItemId);
    }

    public MiangCraftOutcome CommitMiangCompassCompound(CharRow expected, IReadOnlyList<(int Slot, int ItemId)> sources)
    {
        if (sources.Count != 4 || sources.Select(s => s.Slot).Distinct().Count() != 4)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var compasses = JadeInventory.ReadCompasses(expected);
        var defs = new List<MiangCatalog.CompassDef>();
        foreach (var (slot, id) in sources)
        {
            var item = compasses.FirstOrDefault(i => i.Slot == slot);
            if (item == null || item.ItemId != id) return new(null, 4, -1, 0);
            var def = cat.FindCompass(item.ItemId);
            if (def == null || def.Damaged || def.Special) return new(null, 4, -1, 0);
            defs.Add(def);
        }
        if (defs.Any(d => d.Floor != defs[0].Floor || d.Party != defs[0].Party))
            return new(null, 4, -1, 0);

        int delta = MiangCatalog.PickWeight(cat.Data.CompassUpgradeRates) + 1;
        int nextFloor = Math.Min(18, defs[0].Floor + delta);
        var pool = cat.FloorsById[nextFloor].Compasses.Where(c => !c.Damaged && !c.Special && c.Party == defs[0].Party).ToArray();
        if (pool.Length == 0) return new(null, 4, -1, 0);
        var chosen = pool[RandomNumberGenerator.GetInt32(pool.Length)];

        var slotSet = sources.Select(s => s.Slot).ToHashSet();
        compasses.RemoveAll(c => slotSet.Contains(c.Slot));
        int outSlot = JadeInventory.FreeCompassSlot(compasses);
        if (outSlot < 0) return new(null, 4, -1, 0);
        var raw = cat.CreateCompassRaw(chosen.ItemId);
        BitConverter.GetBytes((ushort)outSlot).CopyTo(raw, 0);
        compasses.Add(new(outSlot, chosen.ItemId, raw));

        var saved = CommitCharacterState(expected, JadeInventory.WriteCompassState(expected.StateJson, compasses));
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, outSlot, chosen.ItemId);
    }

    public MiangCraftOutcome CommitMiangCompassFusion(CharRow expected, int compassSlot, int compassId, int sacrificeOddSlot)
    {
        if (compassSlot < 0 || compassSlot > 99 || sacrificeOddSlot < 0 || sacrificeOddSlot > 199)
            return new(null, 4, -1, 0);

        var cat = MiangCatalog.Current;
        var compasses = JadeInventory.ReadCompasses(expected);
        var jades = JadeInventory.Read(expected);
        var target = compasses.FirstOrDefault(i => i.Slot == compassSlot);
        var sacrifice = jades.FirstOrDefault(i => i.Slot == sacrificeOddSlot);
        if (target == null || sacrifice == null || target.ItemId != compassId)
            return new(null, 4, -1, 0);

        var cDef = cat.FindCompass(target.ItemId);
        var odd = cat.FindOdd(sacrifice.ItemId);
        if (cDef == null || odd == null || cDef.Damaged || cDef.Special)
            return new(null, 4, -1, 0);

        var raw = (byte[])target.Raw.Clone();
        if (odd.Real)
        {
            if (cat.Data.RealFusionRates.TryGetValue(odd.Rarity, out int rate) && RandomNumberGenerator.GetInt32(1000000) < rate)
            {
                var opts = cDef.Party ? cat.Data.FusionOptionsParty : cat.Data.FusionOptionsSingle;
                if (opts.Length > 0)
                {
                    // Reroll one existing modifier, including a possible beast.
                    // The stored follower count is independent of this option slot.
                    var occupied = Enumerable.Range(128, 8).Where(i => raw[i] != 0).ToArray();
                    int idx = occupied.Length == 0 ? 128 : occupied[RandomNumberGenerator.GetInt32(occupied.Length)];
                    raw[idx] = opts[RandomNumberGenerator.GetInt32(opts.Length)];
                }
            }
        }
        else
        {
            var floor = cat.FloorsById[cDef.Floor];
            int limit = floor.NormalCount * floor.FollowerCount;
            ushort current = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(138));
            if (current >= limit) return new(null, 4, -1, 0);
            int next = Math.Min(limit, current + cat.VirtualOddPower(sacrifice.Raw));
            BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(138), (ushort)next);
        }

        compasses.Remove(target);
        cat.NormalizeCounts(cDef,raw);
        compasses.Add(target with { Raw = raw });
        jades.Remove(sacrifice);

        string nextState = JadeInventory.WriteState(JadeInventory.WriteCompassState(expected.StateJson, compasses), jades);
        var saved = CommitCharacterState(expected, nextState);
        return saved == null ? new(null, 4, -1, 0) : new(saved, 0, compassSlot, target.ItemId);
    }

    public (CharRow[]? Rows, uint ErrorCode) CommitMiangParty(CharRow[] rows, JadeItem placed,
        MiangCatalog.CompassDef compass, DateTimeOffset now, bool preview = false)
        => CommitMiangAdmission(rows,placed,compass,now,preview,Guid.Empty);

    private static long MiangGoldLimit(CharRow leader)
    {
        var state=JsonNode.Parse(leader.StateJson)!.AsObject();
        int stage=state["gold_carry_expansion_stage"]?.GetValue<int>()??0;
        if(stage is <0 or >8)return 0;
        if(stage>0)return (4L+stage)*100_000_000;
        if(PvfResources.TryRead("etc/goldlimitbylevel.etc",out var text))
        {
            var pairs=PvfParse.Longs(text,"gold limit from level");
            if(pairs.Length<2 || pairs.Length%2!=0)return 0;
            int index=Math.Clamp(leader.Level,0,pairs.Length/2-1)*2;
            if(pairs[index]!=index/2)return 0;
            return Math.Min(int.MaxValue,pairs[index+1]);
        }
        return leader.Level>=60 ? 400_000_000 : 0;
    }

    internal static bool ValidMiangFunding(CharRow[] rows,int[] pledges,out int total)
    {
        total=0;
        if(pledges.Length!=rows.Length || pledges[0]!=0)return false;
        long sum=0;
        for(int i=1;i<rows.Length;i++)
        {
            int amount=pledges[i];
            if(amount==0)continue;
            if(amount<100 || amount>GetGold(rows[i]))return false;
            sum+=amount;
        }
        if(sum>0 && (sum>int.MaxValue || GetGold(rows[0])+sum>MiangGoldLimit(rows[0])))return false;
        total=(int)sum;
        return true;
    }

    internal (CharRow[] Rows, uint ErrorCode) CommitMiangAdmission(CharRow[] rows,JadeItem placed,
        MiangCatalog.CompassDef compass, DateTimeOffset now,bool preview,Guid key,int[] funding=null)
    {
        if (rows.Length is <1 or >4 || rows.Select(x=>x.Id).Distinct().Count()!=rows.Length ||
            rows.Length>1 && !compass.Party || placed.ItemId != compass.ItemId) return (null,4);
        var plans = new string[rows.Length];
        var floor = MiangCatalog.Current.FloorsById[compass.Floor];
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            if (row.Level < compass.MinLevel) return (null,7);
            if (JadeInventory.WornVirtualPower(row) < floor.RequiredPower) return (null,22);
            var refreshed=row with {StateJson=NormalizeFatigueState(row.StateJson,now)};
            int fatigue=GetFatigue(refreshed);
            if (fatigue < compass.MinFatigue) return (null,8);
            plans[i]=WithFatigue(refreshed.StateJson,ApplyFatigueCost(fatigue,compass.EntryFatigue));
        }
        // The ticket, fatigue and gold move together under CommitSpecialParty's revision checks.
        if(funding!=null)
        {
            if(!ValidMiangFunding(rows,funding,out int total))return (null,4);
            if(total>0)
            {
                plans[0]=WithGold(plans[0],checked(GetGold(rows[0])+total));
                for(int i=1;i<rows.Length;i++)
                    if(funding[i]>0)plans[i]=WithGold(plans[i],GetGold(rows[i])-funding[i]);
            }
        }
        var bag=JadeInventory.ReadCompassState(plans[0]);
        if(bag.Count(x=>x.Slot==placed.Slot)!=1 ||
           bag.RemoveAll(x=>x.Slot==placed.Slot && x.ItemId==placed.ItemId && x.Raw.SequenceEqual(placed.Raw))!=1) return (null,4);
        plans[0]=JadeInventory.WriteCompassState(plans[0],bag);
        if (preview) return (rows,0);
        if(key!=Guid.Empty && ReturnType(compass)!=null)
        {
            if(plans[0].Contains(CompassClaimKey,StringComparison.Ordinal) || placed.Raw.Length<140)return (null,4);
            var raw=(byte[])placed.Raw.Clone();
            MiangCatalog.Current.NormalizeCounts(compass,raw);
            var state=System.Text.Json.Nodes.JsonNode.Parse(plans[0]).AsObject();
            state[CompassClaimKey]=System.Text.Json.JsonSerializer.SerializeToNode(
                new CompassClaim(key,rows[0].Id,rows[0].AccountId,compass.ItemId,raw[128..140]));
            plans[0]=state.ToJsonString();
        }
        var saved=CommitSpecialParty(rows,plans);
        return (saved,saved==null?4u:0u);
    }
}
