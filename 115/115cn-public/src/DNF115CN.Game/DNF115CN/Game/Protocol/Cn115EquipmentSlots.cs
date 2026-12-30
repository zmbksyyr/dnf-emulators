using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115EquipmentSlots
{
	public sealed record CreatureSelection(InventoryItemRecord? Attributes, InventoryItemRecord? Appearance);

	public const byte EquippedSpace = 3;

	public const short AuraAppearance = 11;

	public const short Creature = 26;

	public const short CreatureAppearance = 33;

	public const short NameTag = 30;

	/// <summary>副武器槽（流浪武士专属，仅可装备光剑）。</summary>
	public const short SubWeapon = 24;

	public static string? Type(short slot, string? itemType = null)
	{
		switch (slot)
		{
		case 38:
		case 39:
		case 40:
		case 41:
		case 42:
		case 43:
		case 44:
		case 45:
		case 46:
		case 47:
		case 48:
			if (itemType == "[primer]")
			{
				return "[primer]";
			}
			break;
		case 49:
			return "[oath]";
		case SubWeapon:
			// 副武器槽只接受武器类物品，具体的光剑与职业限制由背包校验。
			if (itemType == "[weapon]")
			{
				return "[weapon]";
			}
			break;
		}
		return OriginalType(slot);
	}

	public static bool PrimerFits(short slot, string type, long rarity)
	{
		if (!(type == "[oath]"))
		{
			if (type == "[primer]")
			{
				return slot >= ((rarity == 8) ? 46 : 38) && slot <= 48;
			}
			return false;
		}
		return slot == 49;
	}

	private static string? OriginalType(short slot)
	{
		switch (slot)
		{
		case 0:
			return "[hat avatar]";
		case 1:
			return "[hair avatar]";
		case 2:
			return "[face avatar]";
		case 3:
			return "[coat avatar]";
		case 4:
			return "[pants avatar]";
		case 5:
			return "[shoes avatar]";
		case 6:
			return "[breast avatar]";
		case 7:
			return "[waist avatar]";
		case 8:
			return "[skin avatar]";
		case 9:
		case 11:
			return "[aurora avatar]";
		case 10:
			return "[weapon avatar]";
		case 12:
			return "[weapon]";
		case 13:
			return "[title name]";
		case 14:
			return "[coat]";
		case 15:
			return "[shoulder]";
		case 16:
			return "[pants]";
		case 17:
			return "[shoes]";
		case 18:
			return "[waist]";
		case 19:
			return "[amulet]";
		case 20:
			return "[wrist]";
		case 21:
			return "[ring]";
		case 22:
			return "[support]";
		case 23:
			return "[magic stone]";
		case 25:
			return "[earring]";
		case 30:
			return "[name tag]";
		case 31:
			return "[charm]";
		case 38:
		case 39:
			return "[primer]";
		case 40:
		case 41:
		case 42:
		case 43:
		case 44:
		case 45:
		case 46:
		case 47:
		case 48:
			return "[amalgamation stone]";
		case 26:
		case 33:
			return "[creature]";
		case 27:
			return "[artifact red]";
		case 28:
			return "[artifact blue]";
		case 29:
			return "[artifact green]";
		default:
			return null;
		}
	}

	public static byte Lock(short slot)
	{
		return slot switch
		{
			11 => (byte)8, 
			33 => (byte)32, 
			22 => (byte)1, 
			23 => (byte)2, 
			25 => (byte)16, 
			_ => (byte)0, 
		};
	}

	public static CreatureSelection SelectCreature(IReadOnlyList<InventoryItemRecord> items)
	{
		InventoryItemRecord inventoryItemRecord = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26));
		InventoryItemRecord inventoryItemRecord2 = items.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 33));
		return new CreatureSelection(inventoryItemRecord, inventoryItemRecord2 ?? inventoryItemRecord);
	}
}
