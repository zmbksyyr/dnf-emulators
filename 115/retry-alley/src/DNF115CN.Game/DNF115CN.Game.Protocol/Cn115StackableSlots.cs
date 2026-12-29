namespace DNF115CN.Game.Protocol;

public static class Cn115StackableSlots
{
	public const short MaterialFirst = 121;

	public const short MaterialLast = 176;

	public const short QuestFirst = 177;

	public const short QuestLast = 232;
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
		if (!(type == "[feed]"))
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
			"[compass]" => (First: 0, Last: 99), 
			"[feed]" => (First: 376, Last: 431), 
			"[avatar emblem]" => (First: 289, Last: options.ShopEmblemLastSlot), 
			"[material expert job]" => (First: 233, Last: 288), 
			"[material]" => MaterialRange(options),
			"[quest]" => (First: QuestFirst, Last: QuestLast), 
			_ => (First: options.ShopConsumableFirstSlot, Last: options.ShopConsumableLastSlot), 
		};
	}

	private static (short First, short Last) MaterialRange(Cn115BootstrapOptions options)
	{
		// Configuration may narrow this partition, but cannot cross into quest slots.
		short first = System.Math.Max(MaterialFirst, options.ShopMaterialFirstSlot);
		short last = System.Math.Min(MaterialLast, options.ShopMaterialLastSlot);
		if (first > last)
		{
			throw new System.InvalidOperationException("Material slot configuration is outside the CN115 material partition");
		}
		return (first, last);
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
