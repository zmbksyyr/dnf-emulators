using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115MaterialInventory
{
	public static bool CanConsume(InventoryItemRecord item, PvfStackableInventoryRules.Rule rule)
	{
		if (item.Address.Space != 0 || item.Address.Slot < 2)
		{
			if (((rule.AccountInventory && item.Address.Space == 44) || (rule.AccountCommon && item.Address.Space == 45)) && item.Address.Slot >= 0)
			{
				return item.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(item.Address.Space);
			}
			return false;
		}
		return true;
	}
}
