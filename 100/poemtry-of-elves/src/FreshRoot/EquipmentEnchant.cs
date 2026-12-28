using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

// 统一附魔宝珠目录：从当前 100 级客户端 PVF 的 `[enchant waste]` / `[auto enchant]`
// 全部宝珠从 Script.pvf 解析（EquipmentEnchant.Pvf.cs，经 PvfModuleCache 按指纹缓存）。
// 一条规则同时描述附魔卡（或随机称号表）、目标装备类型、可用品级、目标模板白名单、
// 等级/职业限制；272 号协议的装备附魔与称号附魔统一走这里，不再维护零散名单。
public static partial class EnchantCatalog
{
    public sealed class Bead
    {
        public long Card { get; set; }
        public string[] Types { get; set; } = Array.Empty<string>();
        public int[] Rarities { get; set; }
        public long[] Targets { get; set; } = Array.Empty<long>();
        public long[] Limited { get; set; } = Array.Empty<long>();
        public int MinLevel { get; set; } = 1;
        public int MaxLevel { get; set; }
        public int RandomTitle { get; set; }
        public string[] Jobs { get; set; } = Array.Empty<string>();
        public long[] Materials { get; set; } = Array.Empty<long>();
    }

    public sealed class Catalog
    {
        public Dictionary<long, Bead> Beads { get; set; } = new();
        public Dictionary<string, int[]> Weights { get; set; } = new();
        public Dictionary<string, int> RandomTitleJobs { get; set; } = new();
    }

    public static Lazy<Catalog> Data = new(LoadData, true);

    public static bool Contains(long itemId) => Data.Value.Beads.ContainsKey(itemId);

    public static bool TryGet(long itemId, out Bead bead) => Data.Value.Beads.TryGetValue(itemId, out bead);

    // 按 PVF 权重抽随机称号选项；无权重表或总权重为 0 返回 0。
    public static ushort Roll(int tableId)
    {
        if (!Data.Value.Weights.TryGetValue(tableId.ToString(), out int[] weights) || weights == null) return 0;
        int total = 0;
        foreach (int w in weights) if (w > 0) total = checked(total + w);
        if (total <= 0) return 0;
        int draw = System.Security.Cryptography.RandomNumberGenerator.GetInt32(total);
        int end = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] <= 0) continue;
            end += weights[i];
            if (draw < end) return (ushort)(i + 1);
        }
        return 0;
    }

    public static int RandomTitleJob(int tableId) =>
        Data.Value.RandomTitleJobs.TryGetValue(tableId.ToString(), out int job) ? job : -1;

    public static string EquipmentType(long item)
    {
        return CharStore.WornSlotForEquipment(item) switch
        {
            11 => "weapon",
            12 => "shoulder",
            13 => "coat",
            14 => "waist",
            15 => "pants",
            16 => "shoes",
            17 => "title name",
            18 => "support",
            19 => "magic stone",
            20 => "earring",
            21 => "amulet",
            22 => "wrist",
            23 => "ring",
            _ => "",
        };
    }

    public static bool JobAllowed(string[] jobs, int job)
    {
        if (jobs == null || jobs.Length == 0) return true;
        bool restricted = false;
        string jobName = job >= 0 && job < AbsoluteAvatarCatalog.JobNames.Length ? AbsoluteAvatarCatalog.JobNames[job] : null;
        foreach (string raw in jobs)
        {
            string token = raw.Trim().Trim('`').Trim();
            if (token.Length == 0) continue;
            if (token.Equals("[all]", StringComparison.OrdinalIgnoreCase) || token.Equals("all", StringComparison.OrdinalIgnoreCase)) return true;
            restricted = true;
            if (token.StartsWith("[") && token.EndsWith("]")) token = token.Substring(1, token.Length - 2);
            if (jobName != null && token.Equals(jobName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return !restricted;
    }
}

public sealed partial class CharStore
{
    // 附魔状态与背包物品一致，按槽位读写（穿戴槽位用 65536+内部槽位）。
    public static Dictionary<int,CraftState> GetItemEnchant(CharRow row) => GetCraftState(row);

    // 兼容旧调用名：统一走 EnchantWithBead。
    public CharRow? EnchantTitle(CharRow expected,ushort materialSlot,byte list,ushort targetSlot,uint context,out string reason)
        => EnchantWithBead(expected,materialSlot,list,targetSlot,context,out reason);

    // 272 (ENCHANT_BY_BEAD)：宝珠 → 装备/称号统一附魔。
    // 装备/称号目标的状态统一记录在 equipment_craft（CraftState）：装备写 EnchantCard；
    // 称号可写卡片 EnchantCard 或随机称号 TitleTable/TitleOption，两类字段互斥。
    public CharRow? EnchantWithBead(CharRow expected, int source, int list, int target, uint context, out string reason)
    {
        reason = "";
        if (expected == null) { reason = "no character"; return null; }
        if (context != 0) { reason = $"context={context}"; return null; }
        if (list is not (0 or 3)) { reason = $"list={list}"; return null; }
        var inv = GetInventory(expected);
        var src = inv.FirstOrDefault(i => i.Slot == source && i.Count > 0);
        if (TitleBeads.Supports(src.ItemId) && !EnchantCatalog.Contains(src.ItemId))
            return EnchantSeasonTitle(expected,checked((ushort)source),(byte)list,checked((ushort)target),context,out reason);
        if (src.ItemId <= 0) { reason = $"material slot {source} empty"; return null; }
        if (!EnchantCatalog.TryGet(src.ItemId, out var def)) { reason = $"not an enchant bead: {src.ItemId}"; return null; }
        if (expected.Level < def.MinLevel || (def.MaxLevel > 0 && expected.Level > def.MaxLevel))
        { reason = $"character level {expected.Level} outside bead range {def.MinLevel}..{def.MaxLevel}"; return null; }
        if (!EnchantCatalog.JobAllowed(def.Jobs, expected.Job)) { reason = $"job {expected.Job} not allowed by bead {src.ItemId}"; return null; }

        long targetItem;
        int key;
        if (list == 0)
        {
            if (source == target) { reason = "self target"; return null; }
            if (target is < 9 or > 64) { reason = $"target slot {target} out of range"; return null; }
            var tgt = inv.FirstOrDefault(i => i.Slot == target && i.Count > 0);
            if (tgt.ItemId <= 0) { reason = $"target slot {target} empty"; return null; }
            if (tgt.Count != 1) { reason = $"target slot {target} count={tgt.Count}"; return null; }
            targetItem = tgt.ItemId;
            key = target;
        }
        else
        {
            int internalSlot = InternalSlotForActorSlot(target);
            var eq = GetEquipment(expected).FirstOrDefault(e => e.EquipSlot == internalSlot);
            if (eq.ItemId <= 0) { reason = $"worn slot actor={target} (internal={internalSlot}) empty"; return null; }
            if (internalSlot == OffHandSlot ? target != 24 || !CanUseOffHand(expected, eq.ItemId) : WornSlotForEquipment(eq.ItemId) != internalSlot)
            { reason = $"worn item {eq.ItemId} at internal={internalSlot} does not match actor slot {target}"; return null; }
            targetItem = eq.ItemId;
            key = 65536 + internalSlot;
        }

        string type = EnchantCatalog.EquipmentType(targetItem);
        if (type.Length == 0) { reason = $"target {targetItem} is not equipment"; return null; }
        bool titleTarget = type == "title name";
        uint enchantCard = 0;
        ushort titleTable = 0, titleOption = 0;
        if (def.RandomTitle > 0)
        {
            if (!titleTarget) { reason = $"random title bead {src.ItemId} requires title target, got {type}"; return null; }
            if (def.Targets.Length > 0 && !def.Targets.Contains(targetItem)) { reason = $"target {targetItem} not in bead target list"; return null; }
            if (def.Limited.Length > 0 && !def.Limited.Contains(targetItem)) { reason = $"target {targetItem} not in bead limited list"; return null; }
            // 110 的随机称号附魔只校验宝珠 [usable job]（本目录 def.Jobs），不按随机表选项的
            // `[job]` token 限制角色职业：该 token 仅描述选项效果职业，且 100 级宝珠脚本 [usable job] 多为 [all]。
            ushort option = EnchantCatalog.Roll(def.RandomTitle);
            if (option == 0) { reason = $"no rollable option for random title table {def.RandomTitle}"; return null; }
            titleTable = (ushort)def.RandomTitle;
            titleOption = option;
        }
        else if (def.Card > 0)
        {
            if (!def.Types.Any(t => string.Equals(t, type, StringComparison.OrdinalIgnoreCase)))
            { reason = $"target type {type} not in bead types [{string.Join(",", def.Types)}]"; return null; }
            if (def.Targets.Length > 0 && !def.Targets.Contains(targetItem)) { reason = $"target {targetItem} not in bead target list"; return null; }
            if (def.Limited.Length > 0 && !def.Limited.Contains(targetItem)) { reason = $"target {targetItem} not in bead limited list"; return null; }
            if (def.Rarities is { Length: > 0 })
            {
                int rarity = EquipmentMetadata.Rarity(targetItem);
                if (!def.Rarities.Contains(rarity))
                { reason = $"target rarity {rarity} not allowed (allowed={string.Join(",", def.Rarities)})"; return null; }
            }
            enchantCard = (uint)def.Card;
        }
        else { reason = "bead has neither card nor random title table"; return null; }

        var states = GetCraftState(expected);
        if (!GearSlotsOpen(expected,key) || !ReadEnchantStage(expected,states,src,enchantCard,out byte stage))
        { reason = "locked or invalid enchant stage"; return null; }
        if (src.Count == 1) states.Remove(source);
        var old = states.GetValueOrDefault(key) ?? new CraftState(targetItem);
        if (old.Item != targetItem) { reason = $"stale craft state key={key} item={old.Item} target={targetItem}"; return null; }
        // 装备同一张卡重复附魔无意义；称号允许覆盖（随机称号可反复洗，卡片称号可替换）。
        if (!titleTarget && enchantCard != 0 && old.EnchantCard == enchantCard && old.EnchantStage == stage)
        { reason = $"already enchanted with card {enchantCard}"; return null; }
        if (titleTarget && def.RandomTitle > 0)
            states[key] = old with { TitleTable = titleTable, TitleOption = titleOption, EnchantCard = 0, EnchantStage = 0 };
        else
            states[key] = old with { EnchantCard = enchantCard, EnchantStage = stage, TitleTable = 0, TitleOption = 0 };

        int at = inv.FindIndex(i => i.Slot == source && i.ItemId == src.ItemId && i.Count == src.Count);
        if (at < 0) { reason = "material changed"; return null; }
        if (inv[at].Count == 1) inv.RemoveAt(at);
        else inv[at] = (src.Slot, src.ItemId, src.Count - 1);
        return CommitCharacterState(expected, WithCraftState(WithInventory(expected.StateJson, inv), states));
    }
}

public sealed partial class GameServer
{
    // 272 (ENCHANT_BY_BEAD)：宠物目标仍走宠物宝珠路径，其余装备/称号统一走 EnchantWithBead。
    private async Task HandleBeadEnchantAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length != 10 || body[0] != 0 || !CurrentPlayer(s) || s.Phase != "Town")
        {
            await SendAsync(stream, s, 1, 272, Packets.Fail(20), "invalid-bead-request");
            return;
        }
        byte list = body[3];
        ushort targetSlot = BitConverter.ToUInt16(body, 4);
        if (list == 7 || (list == 3 && targetSlot == 26))
        {
            await HandlePetBeadAsync(stream, s, body);
            return;
        }
        var before = s.Selected;
        ushort sourceSlot = BitConverter.ToUInt16(body, 1);
        var saved = _store.EnchantWithBead(before, sourceSlot, list, targetSlot, BitConverter.ToUInt32(body, 6), out var reason);
        if (saved == null)
        {
            _log.Write($"DIAG enchant-bead-rejected char={s.Selected?.Id} slot={sourceSlot} list={list} target={targetSlot} why={reason} payload={Convert.ToHexString(body)}");
            await SendAsync(stream, s, 1, 272, Packets.Fail(20), "enchant-bead-rejected272");
            return;
        }
        ApplyTicketRow(s, saved);
        var inv = CharStore.GetInventory(s.Selected);
        var seals = CharStore.GetUnsealed(s.Selected);
        var dur = CharStore.GetDurability(s.Selected);
        var enchant = CharStore.GetItemEnchant(s.Selected);
        uint gold = (uint)Math.Max(0, CharStore.GetGold(s.Selected));
        ushort extra = CharStore.GetExpansionExtraSlots(s.Selected);
        await SendAsync(stream, s, 0, 13, (s.Phase == "Town"
            ? Packets.ItemMain13Town(gold, inv, extra, seals, dur, enchant, CharStore.GetBagSortLocks(s.Selected))
            : Packets.ItemMain13(gold, inv, extra, seals, dur, enchant, CharStore.GetBagSortLocks(s.Selected))), "enchant-bead-bag13");
        if (list == 0)
        {
            var row = inv.FirstOrDefault(i => i.Slot == targetSlot);
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(row.Slot, row.ItemId, Math.Max(1, row.Count), seals, dur, enchant), "enchant-bead-row14");
        }
        else
        {
            await SendAsync(stream, s, 0, 13, Packets.WornSnapshot13(s.Selected), "enchant-bead-worn13");
            // 与 110 统一附魔模块一致：穿戴目标另发一条 op14 穿戴行增量（带附魔卡），
            // 让已打开的装备栏/物品对象即时刷新，而不只依赖全量 list3 与角色包重建。
            int internalSlot = CharStore.InternalSlotForActorSlot(targetSlot);
            var eq = CharStore.GetEquipment(s.Selected).FirstOrDefault(e => e.EquipSlot == internalSlot);
            await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(targetSlot, internalSlot, eq.ItemId, seals, dur, enchant), "enchant-bead-worn14");
        }
        // 110 LocalEquipmentCraftModule 272 成功顺序：背包/穿戴投影 → 角色信息 op2 → 附表刷新 → 最后回 ACK272。
        // ACK 先发会让客户端先弹成功但界面仍持有未带附魔的旧对象。
        await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "enchant-bead-actor2");
        await SendAsync(stream, s, 1, 272, new byte[] { 1, body[3], body[4], body[5] }, "enchant-bead-ok272");
        _log.Write($"DIAG enchant-bead-ok char={s.Selected?.Id} material={sourceSlot} list={list} target={targetSlot}");
    }
}
