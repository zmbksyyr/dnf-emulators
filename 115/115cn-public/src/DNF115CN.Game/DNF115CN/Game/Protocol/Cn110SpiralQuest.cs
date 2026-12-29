using System;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// CN110 0x13eb320 reads raid-clear reward item rows. 0x105bdd0 uses the
// existing quest material planner and a separate, per-character grant receipt.
public sealed class Cn110SpiralQuest(Cn115QuestRuntime runtime, PvfQuestChain chain,
    SqliteInventoryStore store, SqliteCharacterStore characters)
{
    public const ushort Quest = 22625;
    private const string Path = "contents/2024/asrahanpre_scenario/quest/guide_quest/guide_asrahanweapon.qst";

    public static QuestMaterialDrop? Read(PvfContentRecord? quest, int raid, int sourcePhase)
    {
        if (quest?.Id != Quest || !string.Equals(quest.Path.Replace('\\', '/'), Path, StringComparison.OrdinalIgnoreCase) ||
            quest.Sections.ValueKind != JsonValueKind.Object ||
            !quest.Sections.TryGetProperty("[raid clear reward item]", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != JsonValueKind.Array || rows[0].GetArrayLength() != 6) return null;
        var fields = rows[0].EnumerateArray().ToArray();
        if (fields.Any(f => f.ValueKind != JsonValueKind.Number || !f.TryGetInt32(out _))) return null;
        var numbers = fields.Select(f => f.GetInt32()).ToArray();
        // This port covers the deterministic, verified spiral row. A different
        // reward or chance needs a separately recoverable draw before enabling it.
        if (numbers[0] != raid || numbers[1] != sourcePhase || numbers[2] != 10354268 ||
            numbers[3] <= 0 || numbers[4] != 100 || numbers[5] <= 0) return null;
        return new(0, -1, -1, (uint)numbers[2], (uint)numbers[3], numbers[4], (uint)numbers[5]);
    }

    public bool Grant(CharacterRecord character, int raid, int sourcePhase, string runKey)
    {
        if (raid != 11 || sourcePhase != 0) return true;
        if (characters.Find(character.AccountId, character.Id) == null || !Guid.TryParseExact(runKey, "N", out _))
            return false;
        string key = "ordinary:raid-clear-item:pre:" + runKey;
        if (store.HasCharacterGrant(character.AccountId, character.Id, key))
        {
            runtime.RefreshCollections(character);
            return true;
        }
        var active = characters.ActiveQuests(character.AccountId, character.Id);
        QuestMaterialPlan? plan = null;
        if (active.Any(q => q.Id == Quest && q.Remaining != 0))
        {
            if (chain.SpiralMaterial(raid, sourcePhase) is not { } rule ||
                chain.Objective(Quest) is not PvfQuestObjectives.Collect) return false;
            if (chain.VisibleActive(character, characters.CompletedQuests(character.AccountId, character.Id), active)
                .Any(q => q.Id == Quest && q.Remaining != 0))
            {
                plan = runtime.PlanMaterials(character, [new QuestMaterialRoll(Quest, rule)]);
                if (plan == null || plan.BagFull) return false;
            }
        }
        var expectedInventory = plan?.Inventory;
        if (expectedInventory != null)
        {
            // PlanMaterials counts spiral stacks in bag 0. The transaction also
            // checks physical rows hidden by the client projection (e.g. space 254).
            var projected = expectedInventory.Select(i => i.Instance).ToHashSet();
            expectedInventory = expectedInventory.Concat(store.List(character.AccountId, character.Id)
                .Where(i => i.Address.Space != 0 && !projected.Contains(i.Instance))).ToArray();
        }
        // A terminal no-award decision must also close the run: a waiting-room
        // replay after accepting the quest or spending materials cannot reopen it.
        if (!store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, 0,
            character.Level, 0, deliveries: plan?.Grant.NewItems, stackUpdates: plan?.Grant.Updates,
            expectedInventory: expectedInventory, expectedQuests: plan?.Quests ?? active)) return false;
        runtime.RefreshCollections(character);
        return true;
    }
}
