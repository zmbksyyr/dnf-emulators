using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // One character-state commit covers every worn slot affected by this event.
    internal CharRow? WearEquipment(CharRow row, int amount, out List<(int Slot, uint Item)> changed)
    {
        changed = new();
        if (amount <= 0) return row;
        var current = GetDurability(row);
        var seen = new HashSet<int>();
        var state = JsonNode.Parse(row.StateJson)!.AsObject();
        if (state["durability"] == null) state["durability"] = new JsonObject();
        if (state["durability"] is not JsonObject values) return null;
        foreach (var (slot, item) in GetEquipment(row))
        {
            if (slot < 11 || slot > 25 || !seen.Add(slot)) continue;
            int maximum = RepairCatalog.MaxDurability((int)item);
            if (maximum <= 0) continue;
            int key = 65536 + slot;
            int before = current.TryGetValue(key, out int stored) ? Math.Min(maximum, stored) : maximum;
            if (before <= 0) continue;
            values[key.ToString()] = Math.Max(0, before - amount);
            changed.Add((slot, item));
        }
        return changed.Count == 0 ? row : CommitCharacterState(row, state.ToJsonString());
    }
}

public sealed partial class GameServer
{
    private const int CombatWear = 1;
    private const int DeathWear = 1;

    private async Task ApplyEquipmentWearAsync(Stream stream, GameSession s, bool death)
    {
        var row = s.Selected;
        if (row == null || s.Account != row.AccountId || s.Phase != "Dungeon" || s.SettlementStarted) return;
        var run = s.DungeonEnteredAt;
        if (!death && (s.PlayerDead || s.LastCombatWearRun == run)) return;
        var saved = _store.WearEquipment(row, death ? DeathWear : CombatWear, out var changed);
        if (saved == null)
        {
            _log.Write($"DIAG durability-write-conflict id={row.Id} dungeon={s.DungeonId} death={death}");
            return;
        }
        if (!death) s.LastCombatWearRun = run;
        if (changed.Count == 0) return;
        s.Selected = saved;
        int index = s.Roster.FindIndex(c => c.Id == saved.Id);
        if (index >= 0) s.Roster[index] = saved;
        var seals = CharStore.GetUnsealed(saved);
        var durability = CharStore.GetDurability(saved);
        foreach (var (slot, item) in changed)
        {
            int actor = CharStore.ActorSlotForEquipSlot(slot);
            await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(actor, slot, item, seals, durability), "durability-worn14");
        }
        _log.Write($"DIAG durability-wear id={row.Id} dungeon={s.DungeonId} death={death} slots={changed.Count}");
        await TryAutomaticRepairIfBrokenAsync(stream, s, saved, "wear");
    }

    // 100 客户端只在武器耐久归零等特定事件才主动发 C23 自动修理请求，防具归零常常静默；
    // 服务端在耐久结算后主动检查契约并补触发一次免费全修（每日 6 次、未满不扣次数）。
    private async Task TryAutomaticRepairIfBrokenAsync(Stream stream, GameSession s, CharRow? row, string source)
    {
        if (row == null || s.Selected == null || row.Id != s.Selected.Id || s.PlayerDead) return;
        var nowUtc = DateTimeOffset.UtcNow;
        long now = nowUtc.ToUnixTimeSeconds();
        var deadlines = GetPremiumDeadlines(s);
        if (!deadlines.TryGetValue(PremiumContracts.ServiceKey(PremiumContracts.AutoRepairSlot), out long until) || until <= now) return;
        var usage = CharStore.GetServiceUsage(row, nowUtc);
        if (usage[PremiumContracts.AutoRepairSlot] >= PremiumContracts.AutoRepairDailyLimit) return;
        bool broken = false;
        foreach (var e in CharStore.GetEquipment(row))
        {
            if (e.ItemId <= 0 || e.EquipSlot < 11 || e.EquipSlot > 25) continue;
            if (RepairCatalog.MaxDurability((int)e.ItemId) <= 0) continue;
            if (CharStore.GetDurabilityFor(row, (int)e.ItemId, 65536 + e.EquipSlot) <= 0) { broken = true; break; }
        }
        if (!broken)
        {
            foreach (var it in CharStore.GetInventory(row))
            {
                if (it.ItemId <= 0 || it.Slot < 3 || it.Slot > 8) continue;
                if (RepairCatalog.MaxDurability((int)it.ItemId) <= 0) continue;
                if (CharStore.GetDurabilityFor(row, (int)it.ItemId, it.Slot) <= 0) { broken = true; break; }
            }
        }
        if (!broken) return;
        _log.Write($"DIAG repair-auto-trigger id={row.Id} source={source} used={usage[PremiumContracts.AutoRepairSlot]}");
        await HandleAutomaticRepairAsync(stream, s, row);
    }
}
