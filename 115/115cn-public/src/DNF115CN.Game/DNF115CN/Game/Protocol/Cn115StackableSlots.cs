namespace DNF115CN.Game.Protocol;

public static class Cn115StackableSlots
{
	public const short EmblemFirst = 289;

	public const short ExpertMaterialFirst = 233;

	public const short ExpertMaterialLast = 288;

	public const short PetFoodFirst = 376;

	public const short PetFoodLast = 431;

	public const short QuickFirst = 3;

	public const short QuickLast = 8;

	public static bool AllowsQuickSlot(PvfStackableInventoryRules.Rule rule)
	{
		if (rule.Item > 2 && Space(rule) == 0)
		{
			return rule.Type != "[quest]";
		}
		return false;
	}

	public static byte Space(PvfStackableInventoryRules.Rule rule)
	{
		string type = rule.Type;
		if (type != "[feed]" && type != "[creature]")
		{
			if (type == "[compass]")
			{
				return 48;
			}
			return 0;
		}
		return 7;
	}

	public static (short First, short Last) Range(PvfStackableInventoryRules.Rule rule, Cn115BootstrapOptions options)
	{
		return rule.Type switch
		{
			"[compass]" => (First: (short)0, Last: (short)99), 
			"[feed]" or "[creature]" => (First: PetFoodFirst, Last: PetFoodLast),
			"[quest]" => (First: (short)177, Last: (short)232), 
			"[avatar emblem]" => (First: (short)289, Last: options.ShopEmblemLastSlot), 
			"[material expert job]" => (First: (short)233, Last: (short)288), 
			"[material]" => (First: options.ShopMaterialFirstSlot, Last: options.ShopMaterialLastSlot), 
			_ => (First: options.ShopConsumableFirstSlot, Last: options.ShopConsumableLastSlot), 
		};
	}

	public static bool CanPlace(PvfStackableInventoryRules.Rule rule, short slot, Cn115BootstrapOptions options)
	{
		if (rule.Item <= 2)
		{
			return false;
		}
		if (Space(rule) == 0 && slot >= 3 && slot <= 8)
		{
			return AllowsQuickSlot(rule);
		}
		(short, short) tuple = Range(rule, options);
		if (slot >= tuple.Item1)
		{
			return slot <= tuple.Item2;
		}
		return false;
	}
}
