using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// 装扮栏扩展（110CN native）：基础容量 120 格，每阶段 +8 格，共 45 阶段（最高 extra 360，总 480）。
// 商城 45 个特价商品不是实物道具，购买时直接推进相邻阶段并扣点券，绝不产出 source item。
public sealed partial class CharStore
{
    public const int AvatarBaseCapacity = 120;
    public const int AvatarExpansionStep = 8;
    public const int AvatarMaxExpansion = 360;

    public readonly record struct AvatarExpansionStage(uint Commodity, long ItemId, int Stage, int PreviousExpansion, int Expansion);

    public static readonly AvatarExpansionStage[] AvatarExpansionStages = BuildAvatarExpansionStages();

    private static AvatarExpansionStage[] BuildAvatarExpansionStages()
    {
        (uint Commodity, long Item)[] rows =
        {
            (102644u, 2683901L), (102645u, 2683902L), (102646u, 2683903L),
            (102647u, 2683904L), (102648u, 2683905L), (102649u, 2683906L),
            (102650u, 2683907L), (102651u, 2683908L), (102652u, 2683909L),
            (102653u, 2683910L), (102654u, 2683911L), (102655u, 2683912L),
            (102656u, 2683913L), (102657u, 2683914L), (102658u, 2683915L),
            (104415u, 490701718L), (104416u, 490701719L), (104417u, 490701720L),
            (104418u, 490701721L), (104419u, 490701722L),
            (104908u, 490702640L), (104909u, 490702641L), (104910u, 490702642L),
            (104911u, 490702643L), (104912u, 490702644L), (104913u, 490702645L),
            (104914u, 490702646L), (104915u, 490702647L), (104916u, 490702648L),
            (104917u, 490702649L), (104918u, 490702650L), (104919u, 490702651L),
            (104920u, 490702652L), (104921u, 490702653L), (104922u, 490702654L),
            (104923u, 490702655L), (104924u, 490702656L), (104925u, 490702657L),
            (104926u, 490702658L), (104927u, 490702659L), (104928u, 490702660L),
            (104929u, 490702661L), (104930u, 490702662L), (104931u, 490702663L),
            (104932u, 490702664L)
        };
        var result = new AvatarExpansionStage[rows.Length];
        for (int i = 0; i < rows.Length; i++)
            result[i] = new AvatarExpansionStage(rows[i].Commodity, rows[i].Item, i + 1, i * AvatarExpansionStep, (i + 1) * AvatarExpansionStep);
        return result;
    }

    public static bool TryGetAvatarExpansionCommodity(uint commodity, out AvatarExpansionStage stage, out int stageIndex)
    {
        for (int i = 0; i < AvatarExpansionStages.Length; i++)
        {
            if (AvatarExpansionStages[i].Commodity == commodity)
            {
                stage = AvatarExpansionStages[i];
                stageIndex = i;
                return true;
            }
        }
        stage = default;
        stageIndex = -1;
        return false;
    }

    public static bool TryGetAvatarExpansionTicket(long itemId, out AvatarExpansionStage stage)
    {
        foreach (var row in AvatarExpansionStages)
        {
            if (row.ItemId == itemId)
            {
                stage = row;
                return true;
            }
        }
        stage = default;
        return false;
    }

    public static int GetAvatarExpansion(CharRow row)
    {
        try
        {
            using JsonDocument jsonDocument = JsonDocument.Parse(row.StateJson);
            if (jsonDocument.RootElement.TryGetProperty("avatar_expansion", out var value) && value.ValueKind == JsonValueKind.Number)
            {
                int extra = Math.Clamp(value.GetInt32(), 0, AvatarMaxExpansion);
                return extra / AvatarExpansionStep * AvatarExpansionStep;
            }
            // 旧档若已有超出原生基础容量的装扮，按覆盖最大槽位的阶段向上对齐，避免升级后丢显示。
            int maxSlot = -1;
            if (jsonDocument.RootElement.TryGetProperty("avatar_inventory", out var bag) && bag.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in bag.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Array && entry.GetArrayLength() > 0 && entry[0].ValueKind == JsonValueKind.Number)
                        maxSlot = Math.Max(maxSlot, entry[0].GetInt32());
                }
            }
            if (maxSlot < AvatarBaseCapacity) return 0;
            int needed = (int)Math.Ceiling((maxSlot - AvatarBaseCapacity + 1) / (double)AvatarExpansionStep) * AvatarExpansionStep;
            return Math.Min(AvatarMaxExpansion, needed);
        }
        catch
        {
            return 0;
        }
    }

    public static int GetAvatarExpansionStage(CharRow row) => GetAvatarExpansion(row) / AvatarExpansionStep;

    public static int GetAvatarCapacity(CharRow row) => AvatarBaseCapacity + GetAvatarExpansion(row);

    public static string WithAvatarExpansion(string stateJson, int expansion)
    {
        try
        {
            JsonObject obj = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            int extra = Math.Clamp(expansion, 0, AvatarMaxExpansion);
            obj["avatar_expansion"] = extra / AvatarExpansionStep * AvatarExpansionStep;
            return obj.ToJsonString();
        }
        catch
        {
            return stateJson;
        }
    }

    // 单事务：校验当前阶段正是该商品的上一阶段，扣点券并写入新扩容值。
    public (CharRow? Row, int NewExpansion) ExpandAvatarCapacity(string accountId, int charId, int expectedStageIndex, int ceraCost)
    {
        CharRow charRow = FindCharacter(charId);
        if ((object)charRow == null || charRow.AccountId != accountId) return (Row: null, NewExpansion: -1);
        if (expectedStageIndex < 0 || expectedStageIndex >= AvatarExpansionStages.Length) return (Row: null, NewExpansion: -1);
        AvatarExpansionStage stage = AvatarExpansionStages[expectedStageIndex];
        if (ceraCost <= 0 || GetAvatarExpansion(charRow) != stage.PreviousExpansion) return (Row: null, NewExpansion: -1);
        CharRow saved = CommitCharacterState(charRow, WithAvatarExpansion(charRow.StateJson, stage.Expansion), ceraCost);
        return saved == null ? (Row: null, NewExpansion: -1) : (Row: saved, NewExpansion: stage.Expansion);
    }

    // 旧版本把这些商城服务当成普通 [etc] 道具发进了背包（道具本身没有 action 无法使用）。
    // 启动时把这些残留券按其阶段折算为装扮栏扩展并移除，修复旧存档。
    public int RepairAvatarExpansionTickets()
    {
        List<int> ids;
        lock (_gate) ids = _file.Characters.Select(c => c.Id).ToList();
        int repaired = 0;
        foreach (int id in ids)
        {
            CharRow row = FindCharacter(id);
            if ((object)row == null) continue;
            List<(int Slot, long ItemId, long Count)> inventory = GetInventory(row);
            int before = GetAvatarExpansion(row);
            int target = before;
            bool changed = false;
            var keep = new List<(int Slot, long ItemId, long Count)>(inventory.Count);
            foreach (var item in inventory)
            {
                if (TryGetAvatarExpansionTicket(item.ItemId, out AvatarExpansionStage stage))
                {
                    target = Math.Max(target, stage.Expansion);
                    changed = true;
                }
                else keep.Add(item);
            }
            if (!changed) continue;
            string state = WithAvatarExpansion(WithInventory(row.StateJson, keep), target);
            CharRow saved = CommitCharacterState(row, state);
            if (saved != null)
            {
                repaired++;
                _log.Write($"DIAG avatar-expansion-repair char={row.Id} extra={before}->{target} removed={inventory.Count - keep.Count}");
            }
        }
        return repaired;
    }
}
