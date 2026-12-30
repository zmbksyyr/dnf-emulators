using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPersonalStorageCatalog
{
	public sealed record Upgrade(uint Commodity, uint Item, byte Space, ushort Before, ushort After);

	public const string TierScript = "etc/(r)cerashop_devtest.etc";

	private readonly Dictionary<uint, Upgrade> upgrades = new Dictionary<uint, Upgrade>();

	public IReadOnlyCollection<Upgrade> Upgrades => upgrades.Values;

	public string SourceHash { get; }

	public PvfPersonalStorageCatalog(JsonElement script, IReadOnlyCollection<Cn115CashShopCatalog.Product> products)
	{
		SourceHash = script.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Missing cargo tier source");
		Dictionary<string, List<int>> tables = new Dictionary<string, List<int>>();
		string text = null;
		foreach (JsonElement item in script.GetProperty("tokens").EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				string text2 = item[1].GetString();
				bool flag = ((text2 == "[cargo 1]" || text2 == "[cargo 2]") ? true : false);
				text = (flag ? text2 : null);
				if (text != null)
				{
					tables.TryAdd(text, new List<int>());
				}
			}
			else if (text != null)
			{
				tables[text].Add(item[1].GetInt32());
			}
		}
		List<(uint Item, byte Space, ushort Before, ushort After)> templates = new List<(uint, byte, ushort, ushort)>();
		Dictionary<int, int> primary = Read("[cargo 1]", 2, 16);
		Read("[cargo 2]", 49, 15, primary);
		foreach (Cn115CashShopCatalog.Product product in products.Where((Cn115CashShopCatalog.Product p) => p.Section == "extend" && p.Count == 1))
		{
			(uint, byte, ushort, ushort)[] array = templates.Where(((uint Item, byte Space, ushort Before, ushort After) t) => t.Item == product.Item).ToArray();
			if (array.Length == 1)
			{
				(uint, byte, ushort, ushort) tuple = array[0];
				upgrades.Add(product.Commodity, new Upgrade(product.Commodity, product.Item, tuple.Item2, tuple.Item3, tuple.Item4));
			}
		}
		Dictionary<int, int> Read(string tag, byte space, int pairs, Dictionary<int, int>? dictionary3 = null)
		{
			if (!tables.TryGetValue(tag, out List<int> value) || value.Count != pairs * 2 + 48)
			{
				throw new InvalidDataException("Unsupported CN cargo tier layout");
			}
			Dictionary<int, int> dictionary = new Dictionary<int, int>();
			for (int i = 0; i < pairs * 2; i += 2)
			{
				if (value[i] <= 0 || value[i + 1] <= 0 || !dictionary.TryAdd(value[i], value[i + 1]))
				{
					throw new InvalidDataException("Invalid cargo template mapping");
				}
			}
			for (int j = 1; j <= 16; j++)
			{
				int num = pairs * 2 + (j - 1) * 3;
				Dictionary<int, int> dictionary2 = ((j == 1 && dictionary3 != null) ? dictionary3 : dictionary);
				if (value[num] != j || value[num + 2] <= 0 || !dictionary2.TryGetValue(value[num + 1], out var value2))
				{
					throw new InvalidDataException("Invalid CN cargo tier reference");
				}
				templates.Add(checked(((uint)value2, space, (ushort)(8 + (j - 1) * 16), (ushort)(8 + j * 16))));
			}
			return dictionary;
		}
	}

	public Upgrade? Find(uint commodity)
	{
		return upgrades.GetValueOrDefault(commodity);
	}
}
