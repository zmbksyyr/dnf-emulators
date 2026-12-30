using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDevilContractCatalog
{
	public const string Script = "etc/chn_characpremium.etc";

	private readonly Dictionary<byte, int> limits = new Dictionary<byte, int>();

	public uint[] QuestHelpers { get; }

	/// <summary>
	/// PVF <c>[quest_helper]</c> value #1 is the material bonus percentage for
	/// contract slot 2.  Keep it on the catalog so the purchase path and the
	/// runtime usage path consume the same pinned-PVF fact.
	/// </summary>
	public int QuestAssistantBonusPercent { get; }

	public IReadOnlySet<uint> DoubleJarItems { get; }

	public int DailyLimit(byte slot)
	{
		return limits.GetValueOrDefault(slot);
	}

	public PvfDevilContractCatalog(JsonElement script)
	{
		JsonElement sections = PvfDocuments.Sections(script.GetProperty("tokens"));
		(byte, string)[] array = new(byte, string)[5]
		{
			(0, "[plus_goldcard]"),
			(1, "[lottery_onemore]"),
			(3, "[buff_service]"),
			(5, "[free_stamina]"),
			(6, "[auto_repair]")
		};
		bool flag;
		for (int i = 0; i < array.Length; i++)
		{
			(byte, string) tuple = array[i];
			byte item = tuple.Item1;
			int[] array2 = Values(tuple.Item2);
			flag = array2.Length < 2;
			if (!flag)
			{
				int num = array2[1];
				bool flag2 = ((num < 1 || num > 255) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid devil contract daily limit");
			}
			limits.Add(item, array2[1]);
		}
		int[] array3 = Values("[quest_helper]");
		flag = array3.Length != 8;
		if (!flag)
		{
			int i = array3[1];
			flag = ((i < 0 || i > 100) ? true : false);
		}
		if (flag || array3.Skip(4).Any((int num2) => num2 <= 0))
		{
			throw new InvalidDataException("Invalid quest assistant rule");
		}
		QuestAssistantBonusPercent = array3[1];
		checked
		{
			QuestHelpers = (from num2 in array3.Skip(4)
				select (uint)num2).ToArray();
			DoubleJarItems = (from num2 in Values("[lottery_onemore]").Skip(2)
				select (uint)num2).ToHashSet();
		}
		int[] Values(string tag)
		{
			return (from v in sections.GetProperty(tag)[0].EnumerateArray()
				select v.GetInt32()).ToArray();
		}
	}

	public static DevilContractGrant Resolve(Cn115CashShopCatalog.Product product, uint quantity)
	{
		bool flag = product.Section != "selectable character premium" || product.Raw.Length != 9 || quantity == 0;
		if (!flag)
		{
			int @int = product.Raw[2].GetInt32();
			bool flag2 = ((@int < 0 || @int > 7) ? true : false);
			flag = flag2;
		}
		if (flag || product.Raw[3].GetInt32() <= 0)
		{
			throw new InvalidDataException("Invalid selectable character premium");
		}
		return checked(new DevilContractGrant((byte)product.Raw[2].GetInt32(), product.Raw[3].GetInt64() * 86400 * quantity));
	}

	public static DevilContractGrant[] ResolvePackage(Cn115CashShopCatalog.Product product, uint quantity, Cn115CashShopCatalog shop, Cn115ShopInventory inventory)
	{
		if (product.Section != "charac premium package" || product.Raw.Length != 9 || quantity == 0 || product.Raw[6].GetInt32() != 1 || product.Raw[7].GetInt32() <= 0)
		{
			throw new InvalidDataException("Invalid complete devil contract package");
		}
		PvfBoosterTable.Group[] array = PvfBoosterTable.Read(inventory.Stackable(product.Item) ?? throw new InvalidDataException("Missing service package PVF"));
		if (array.Length != 8 || array.Any((PvfBoosterTable.Group g) => g.Draws != 1 || g.Candidates.Length != 1 || g.Candidates[0].Quantity != 1))
		{
			throw new InvalidDataException("Service package is not the complete eight-service bundle");
		}
		HashSet<uint> contents = array.Select((PvfBoosterTable.Group g) => g.Candidates[0].Item).ToHashSet();
		Cn115CashShopCatalog.Product[] singles = shop.Products.Where((Cn115CashShopCatalog.Product p) => p.Section == "selectable character premium").ToArray();
		if (contents.Count != 8 || Enumerable.Range(1, 7).Any((int slot) => !singles.Any((Cn115CashShopCatalog.Product p) => p.Raw[2].GetInt32() == slot && contents.Contains(p.Item))))
		{
			throw new InvalidDataException("Unverified mixed service package");
		}
		uint[] array2 = contents.Except(singles.Select((Cn115CashShopCatalog.Product p) => p.Item)).ToArray();
		if (array2.Length != 1 || inventory.Stackable(array2[0])?.Path != "stackable/cash/chn_contract_devil/free_goldcard7.stk")
		{
			throw new InvalidDataException("Unverified gold-card service in package");
		}
		long duration = checked(product.Raw[7].GetInt64() * 86400 * quantity);
		return (from slot in Enumerable.Range(0, 8)
			select new DevilContractGrant((byte)slot, duration)).ToArray();
	}
}
