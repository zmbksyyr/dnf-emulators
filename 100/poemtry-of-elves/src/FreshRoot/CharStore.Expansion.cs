using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    public static int GetAvatarStage(CharRow row)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("avatar_expansion_stage", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.Number)
                return Math.Clamp(value.GetInt32(), 0, 45);
        }
        catch { }
        return 0;
    }

    public static ushort GetAvatarExpansionExtraSlots(CharRow row) => (ushort)(GetAvatarStage(row) * 8);

    private static string WithAvatarStage(string stateJson, int stage)
    {
        try
        {
            var obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            obj["avatar_expansion_stage"] = Math.Clamp(stage, 0, 45);
            return obj.ToJsonString();
        }
        catch { return stateJson; }
    }

    public (CharRow? Row, int NewStage) AdvanceAvatarStage(string accountId, int charId, int expectedBefore)
    {
        var charRow = FindCharacter(charId);
        if (charRow == null || charRow.AccountId != accountId) return (null, -1);
        if (GetAvatarStage(charRow) != expectedBefore || expectedBefore < 0 || expectedBefore > 44) return (null, -1);
        return (Row: MutateState(accountId, charId, (string st) => WithAvatarStage(st, expectedBefore + 1)), NewStage: expectedBefore + 1);
    }

    public CharRow? UseExpansionItem(CharRow expected, int slot, long itemId, out ExpansionKind kind, out int newStage, out string error)
    {
        kind = default;
        newStage = 0;
        error = "";
        if (expected == null) { error = "no-char"; return null; }
        var info = ExpansionCatalog.Resolve(itemId);
        if (info == null) { error = "not-expansion"; return null; }
        kind = info.Kind;
        var inv = GetInventory(expected);
        int at = inv.FindIndex(i => i.Slot == slot && i.ItemId == itemId && i.Count > 0);
        if (at < 0) { error = "missing-item"; return null; }
        var source = inv[at];
        inv.RemoveAt(at);
        if (source.Count > 1) inv.Add((slot, itemId, source.Count - 1));
        string state = WithInventory(expected.StateJson, inv);
        switch (info.Kind)
        {
            case ExpansionKind.Inventory:
            {
                int cur = GetExpansionStage(expected);
                int target = info.TargetStage > 0 ? info.TargetStage : cur + 1;
                if (target > 3 || target <= cur) { error = target > 3 ? "inventory-max" : "inventory-stage"; return null; }
                state = WithExpansionStage(state, target);
                newStage = target;
                break;
            }
            case ExpansionKind.Cargo:
            {
                int cur = GetCargoStage(expected);
                int target = info.TargetStage > 0 ? info.TargetStage : cur + 1;
                if (target > 16 || target <= cur) { error = target > 16 ? "cargo-max" : "cargo-stage"; return null; }
                state = WithCargoStage(state, target);
                newStage = target;
                break;
            }
            case ExpansionKind.Avatar:
            {
                int cur = GetAvatarStage(expected);
                int max = info.TargetStage > 0 ? 45 : info.MaxStage;
                int target = info.TargetStage > 0 ? info.TargetStage : cur + 1;
                if (target > max || target <= cur || (info.TargetStage == 0 && cur >= max))
                {
                    error = target > max ? "avatar-max" : "avatar-stage";
                    return null;
                }
                state = WithAvatarStage(state, target);
                newStage = target;
                break;
            }
            case ExpansionKind.SkillTree:
            {
                if (IsSkillTreeExpanded(expected)) { error = "skill-tree-expanded"; return null; }
                state = WithSkillTreeUnlocked(state, expected);
                newStage = 1;
                break;
            }
        }
        var saved = CommitCharacterState(expected, state);
        if (saved == null) error = "persist";
        return saved;
    }

    // 兼容修复前遗留：110 转为可右键开启的同效 booster；821/阶段装扮券（商城旧购买误发包）自动生效。
    public CharRow? NormalizeExpansionItems(CharRow expected)
    {
        if (expected == null) return null;
        var inv = GetInventory(expected);
        var next = new List<(int Slot, long ItemId, long Count)>();
        bool changed = false, needUnlockSkill = false;
        int avatarTarget = GetAvatarStage(expected);
        foreach (var item in inv)
        {
            if (item.ItemId == 110)
            {
                next.Add((item.Slot, 490025817, item.Count));
                changed = true;
                _log.Write($"DIAG expansion-normalize item=110->490025817 char={expected.Id} slot={item.Slot} count={item.Count}");
                continue;
            }
            if (item.ItemId == 821)
            {
                needUnlockSkill = true;
                changed = true;
                _log.Write($"DIAG expansion-normalize item=821 auto-unlock char={expected.Id} slot={item.Slot} count={item.Count}");
                continue;
            }
            var info = ExpansionCatalog.Resolve(item.ItemId);
            if (info != null && info.Kind == ExpansionKind.Avatar && !info.NativeUsable)
            {
                int target = info.TargetStage > 0 ? info.TargetStage : Math.Min(45, avatarTarget + 1);
                if (target > avatarTarget) avatarTarget = target;
                changed = true;
                _log.Write($"DIAG expansion-normalize item={item.ItemId} avatar-stage={avatarTarget} char={expected.Id} slot={item.Slot}");
                continue;
            }
            next.Add(item);
        }
        if (!changed) return null;
        string state = WithInventory(expected.StateJson, next);
        if (avatarTarget > GetAvatarStage(expected)) state = WithAvatarStage(state, avatarTarget);
        if (needUnlockSkill && !IsSkillTreeExpanded(expected)) state = WithSkillTreeUnlocked(state, expected);
        return CommitCharacterState(expected, state);
    }
}
