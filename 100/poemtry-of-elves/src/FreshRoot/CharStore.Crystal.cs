using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 晶之契约（type 97）：可选 6 种小晶块，选择保存在角色 state_json.crystal_selection（0..5，255=未选）。
// 110 LocalCrystalContractRules.Crystals = [3033,3034,3035,3036,3037,3262]（AF044 premium97 选择表顺序）。
public static class CrystalContract
{
    public const byte None = 255;
    public const int IntervalSeconds = 30;
    public static readonly long[] Crystals = { 3033, 3034, 3035, 3036, 3037, 3262 };
    public static bool ValidSelection(byte selection) => selection <= 5 || selection == None;
}

public sealed partial class CharStore
{
    public static byte GetCrystalSelection(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("crystal_selection", out var v) && v.ValueKind == JsonValueKind.Number
                && v.TryGetInt32(out int n) && n >= 0 && n <= 255)
                return (byte)n;
        }
        catch { }
        return CrystalContract.None;
    }

    public static string WithCrystalSelection(string stateJson, byte selection)
    {
        var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
        root["crystal_selection"] = (int)selection;
        return root.ToJsonString();
    }

    public CharRow? SetCrystalSelection(CharRow expected, byte selection)
        => CommitCharacterState(expected, WithCrystalSelection(expected.StateJson, selection));

    public static bool HasCrystal(CharRow? row, byte selection)
    {
        if (row == null || selection >= CrystalContract.Crystals.Length) return false;
        long item = CrystalContract.Crystals[selection];
        return GetInventory(row).Any(i => i.ItemId == item && i.Count > 0);
    }

    public CharRow? ConsumeCrystal(CharRow expected, long itemId)
    {
        var inv = GetInventory(expected);
        int idx = inv.FindIndex(i => i.ItemId == itemId && i.Count > 0);
        if (idx < 0) return null;
        var it = inv[idx];
        if (it.Count <= 1) inv.RemoveAt(idx);
        else inv[idx] = (it.Slot, it.ItemId, it.Count - 1);
        return CommitCharacterState(expected, WithInventory(expected.StateJson, inv));
    }

    // 技能可学习等级：拥有有效达人契约（type 27）时角色等级 +5，与 C29 学习校验一致。
    public int SkillLearningLevel(CharRow row, long nowUnix)
    {
        if (row == null) return 0;
        return row.Level + (PremiumExpirations(row.AccountId).TryGetValue(PremiumContracts.SkillMasterType, out long deadline) && deadline > nowUnix ? 5 : 0);
    }

    // 任务折扣已生效的二觉主动技能由服务器自动补足到当前可学习最高等级（含达人契约 +5），
    // 客户端技能窗口不会手动加点这些零费技能；旧存档只补级不扣 SP、不降已学等级。
    public CharRow? RestoreAutomaticAwakening(CharRow expected, long nowUnix)
    {
        if (expected == null) return null;
        int learningLevel = SkillLearningLevel(expected, nowUnix);
        if (!AwakeningFreeSkills.Floors(expected, learningLevel).Any()) return expected;
        var stored = GetStoredSkills(expected);
        var skills = AwakeningFreeSkills.Apply(expected, new Dictionary<int, (int Level, int Slot)>(stored), learningLevel);
        if (skills.All(kv => stored.TryGetValue(kv.Key, out var old) && old.Level >= kv.Value.Level)) return expected;
        return CommitCharacterState(expected, WithSkillsAndSpSpent(expected.StateJson, skills, GetSpSpent(expected)));
    }

    // 达人契约（type 27）过期回收：把超出无契约等级上限（及前置被降后不成立的）技能等级压回，
    // 按各 rank 实际 SP 花费（含任务 6413 折扣）退回 sp_spent；TP 技能不存花费，AvailableTp 自动恢复。
    // 对应 110 LocalSkillMasterRules.Expire（登录时处理）。
    public CharRow? ExpireSkillMaster(CharRow expected, long nowUnix)
    {
        if (expected == null) return null;
        if (!PremiumExpirations(expected.AccountId).TryGetValue(PremiumContracts.SkillMasterType, out long deadline)
            || deadline <= 0 || deadline > nowUnix) return expected;
        byte grow = GetGrowType(expected);
        var skills = GetSkills(expected);
        var floors = new Dictionary<int, int>();
        foreach (var row in SkillBranches.Initial(grow, expected.Level, expected.Job))
            if (row.Length >= 2) floors[row[0]] = row[1];
        foreach (var floor in AwakeningFreeSkills.Floors(expected))
            floors[floor.Key] = Math.Max(floors.GetValueOrDefault(floor.Key), floor.Value);
        bool questDiscount = GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId);
        long spRefund = 0;
        bool changed = false;
        var touched = new HashSet<int>();
        bool repeat;
        do
        {
            repeat = false;
            foreach (int id in skills.Keys.ToArray())
            {
                if (!skills.TryGetValue(id, out var old)) continue;
                var def = SkillBranches.Get(expected.Job, id, grow);
                if (def == null) continue;
                int free = floors.GetValueOrDefault(id);
                int cap = SkillCatalog.Cap(def, expected.Level);
                int keep = Math.Min(old.Level, Math.Max(free, cap));
                for (int i = 0; i + 1 < def.Prereq.Length; i += 2)
                {
                    int pid = def.Prereq[i], need = def.Prereq[i + 1];
                    if (touched.Contains(pid) && (!skills.TryGetValue(pid, out var pre) || pre.Level < need))
                    { keep = Math.Min(keep, free); break; }
                }
                if (keep >= old.Level) continue;
                if (!def.UsesTp)
                    for (int rank = keep + 1; rank <= old.Level; rank++)
                        spRefund += SkillQuestDiscounts.Cost(expected.Job, id, def, rank, questDiscount);
                if (keep <= 0) skills.Remove(id);
                else skills[id] = (keep, old.Slot);
                touched.Add(id);
                changed = true;
                repeat = true;
            }
        } while (repeat);
        if (!changed) return expected;
        long spSpent = Math.Max(0L, GetSpSpent(expected) - spRefund);
        return CommitCharacterState(expected, WithSkillsAndSpSpent(expected.StateJson, skills, spSpent));
    }
}
