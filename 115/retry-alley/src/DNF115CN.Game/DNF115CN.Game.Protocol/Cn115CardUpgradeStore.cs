using System;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Card tier, exact material snapshots and the request receipt commit atomically.</summary>
public sealed class Cn115CardUpgradeStore(SqliteInventoryStore inventory, Cn115CardUpgradeRules rules)
{
    public InventoryUseResult? Execute(long account, long character, string key, byte[] identity,
        CardUpgrade595Request request, Action? beforeCommit = null)
    {
        var prior = inventory.FindUse(account, character, key, identity);
        if (prior != null) return prior;
        var plan = rules.Quote(request, inventory.List(account, character));
        uint gold = checked((uint)inventory.Gold(account, character));
        byte[] response = CardUpgrade595Cn115.Success(plan.Target.Item, plan.Tier, plan.PreviousTier, request.TargetSlot);
        return inventory.EnhanceOnceValidatedProjected(null, account, character, key, identity,
            plan.Target, plan.Replacement, plan.Materials, gold, 0,
            Array.Empty<EquipmentSharedConsumption>(), response, ensureCurrentSelection: beforeCommit);
    }
}
