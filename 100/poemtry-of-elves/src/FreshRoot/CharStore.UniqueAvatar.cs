using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 神器装扮保底计数存放在 characters.state_json 顶层 unique_avatar_gauge。
    public static int GetUniqueAvatarGauge(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("unique_avatar_gauge", out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out int gauge))
                return gauge;
        }
        catch
        {
        }
        return 0;
    }

    private static string WithUniqueAvatarGauge(string stateJson, int gauge)
    {
        var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
        root["unique_avatar_gauge"] = gauge;
        return root.ToJsonString();
    }

    // 神器装扮升级/合成：原子更新普通背包、装扮栏与保底计数。
    public CharRow? CommitUniqueAvatar(CharRow expected, UniqueAvatarPlan plan)
    {
        string state = WithAvatarInventory(WithInventory(expected.StateJson, plan.Inventory), plan.Avatars, null, plan.InitialSockets);
        state = WithUniqueAvatarGauge(state, plan.Gauge);
        var candidate = expected with { StateJson = state };
        if (!GetInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Inventory.OrderBy(i => i.Slot))
            || !GetAvatarInventory(candidate).OrderBy(i => i.Slot).SequenceEqual(plan.Avatars.OrderBy(i => i.Slot))
            || GetUniqueAvatarGauge(candidate) != plan.Gauge)
            return null;
        return CommitCharacterState(expected, state);
    }
}
