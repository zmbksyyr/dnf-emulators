using DfoServer.Game.Characters;
using DfoServer.Game.Inventory.Models;
using DfoServer.Game.Inventory.Services;
using DfoServer.Game.Joust;
using DfoServer.GameWorld.Items;

namespace DfoServer.Game.Session;

internal sealed partial class GameSession
{
    internal Character CommitJoustBet(JoustCharacterState state, DateTimeOffset now)
    {
        var expected = Selected ?? throw new InvalidOperationException("马战下注需要已选角色");
        var committed = repository.CommitJoustBet(Owner, expected, state, now);
        Selected = committed;
        return committed;
    }

    internal Character CommitJoustSettlement(byte champion, DateTimeOffset now)
    {
        var expected = Selected ?? throw new InvalidOperationException("马战结算需要已选角色");
        var committed = repository.CommitJoustSettlement(Owner, expected, champion, now);
        Selected = committed;
        return committed;
    }

    // 过往战绩：最近 N 期冠军（全局共享，与当前角色无关）。
    internal IReadOnlyList<(ushort Round, byte Champion, float Multiplier)> ReadJoustRounds(int limit) =>
        repository.ReadJoustRounds(Owner, limit);

    // 下注扣除骑士币：库存材料消耗与角色提交走同一会话计划，材料不足时在写库前拒绝。
    internal InventoryResult ConsumeJoustCoins(int itemId, uint amount, DateTimeOffset now)
    {
        if (itemId <= 0 || amount == 0 || amount > int.MaxValue || pieces is null) return InventoryResult.Reject();
        int count = checked((int)amount);
        return PlanAndCommitInventory(character => InventoryMaterialConsumptionService.Plan(
            character.Inventory, [new ItemMaterialCost(itemId, count)], pieces, now), 19);
    }
}
