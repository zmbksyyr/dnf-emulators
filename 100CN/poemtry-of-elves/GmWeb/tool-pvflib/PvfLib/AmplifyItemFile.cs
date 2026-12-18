using System;

using System.Collections.Generic;

using System.Globalization;

using System.Text.RegularExpressions;



namespace PvfLib;



public sealed class AmplifyItemFile : PvfModelBase

{

	public Dictionary<string, double> RarityWeights { get; set; } = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);



	public Dictionary<string, int> OptionMappingTable { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);



	public List<int> AmplificationRatesByRarity { get; set; } = new List<int>();



	public double AmplificationWeightByLevel { get; set; }



	public int EquipLevelConst { get; set; } = 55;



	public List<double> BonusWeightsByEquipmentType { get; set; } = new List<double>();



	public Dictionary<int, int> PurifyMaterials { get; set; } = new Dictionary<int, int>();



	public Dictionary<int, int> PurifyOnlyMaterials { get; set; } = new Dictionary<int, int>();



	public Dictionary<int, int> PurifyOnlyCeraMaterials { get; set; } = new Dictionary<int, int>();



	public List<AmplifyMaterialOption> InvestOptions { get; set; } = new List<AmplifyMaterialOption>();



	public List<AmplifyMaterialOption> ReinvestOptions { get; set; } = new List<AmplifyMaterialOption>();



	public List<AmplifyMaterialOption> RandomInvestUpgradeOptions { get; set; } = new List<AmplifyMaterialOption>();



	public List<AmplifyOptionData> OptionData { get; set; } = new List<AmplifyOptionData>();



	public double GetBaseValue(AmplifyOptionType optionType)

	{

		foreach (AmplifyOptionData optionDatum in OptionData)

		{

			if (optionDatum.OptionType == optionType)

			{

				return optionDatum.BaseValue;

			}

		}

		return 0.0;

	}



	public static AmplifyItemFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new AmplifyItemFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		AmplifyItemFile amplifyItemFile = new AmplifyItemFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			if (string.Equals(child.Tag, "option mapping table", StringComparison.OrdinalIgnoreCase))

			{

				amplifyItemFile.OptionMappingTable = a(child, content);

			}

		}

		foreach (ScriptNode child2 in scriptNode.Children)

		{

			string text = child2.Tag.ToLowerInvariant();

			if (text == null)

			{

				continue;

			}

			switch (text.Length)

			{

			case 20:

				switch (text[0])

				{

				case 'o':

					if (text == "option mapping table")

					{

					}

					break;

				case 'p':

					if (text == "purify only material")

					{

						A(amplifyItemFile.PurifyOnlyMaterials, child2, content);

					}

					break;

				}

				break;

			case 28:

				switch (text[0])

				{

				case 'a':

					if (text == "amplification rate by rarity")

					{

						amplifyItemFile.AmplificationRatesByRarity = B(child2, content);

					}

					break;

				case 'r':

					if (text == "random invest upgrade option")

					{

						amplifyItemFile.RandomInvestUpgradeOptions.AddRange(a(child2, content, amplifyItemFile.OptionMappingTable));

					}

					break;

				}

				break;

			case 13:

				switch (text[0])

				{

				case 'r':

					if (text == "rarity weight")

					{

						amplifyItemFile.RarityWeights = c(child2, content);

					}

					break;

				case 'i':

					if (text == "invest option")

					{

						amplifyItemFile.InvestOptions.AddRange(a(child2, content, amplifyItemFile.OptionMappingTable));

					}

					break;

				}

				break;

			case 15:

				switch (text[0])

				{

				case 'p':

					if (text == "purify material")

					{

						A(amplifyItemFile.PurifyMaterials, child2, content);

					}

					break;

				case 'r':

					if (text == "reinvest option")

					{

						amplifyItemFile.ReinvestOptions.AddRange(a(child2, content, amplifyItemFile.OptionMappingTable));

					}

					break;

				}

				break;

			case 29:

				if (text == "amplification weight by level")

				{

					amplifyItemFile.AmplificationWeightByLevel = C(child2, content);

				}

				break;

			case 17:

				if (text == "equip level const")

				{

					amplifyItemFile.EquipLevelConst = A(child2, content, amplifyItemFile.EquipLevelConst);

				}

				break;

			case 30:

				if (text == "bonus weight by equipment type")

				{

					amplifyItemFile.BonusWeightsByEquipmentType = b(child2, content);

				}

				break;

			case 11:

				if (text == "option data")

				{

					amplifyItemFile.OptionData = A(child2, content, amplifyItemFile.OptionMappingTable);

				}

				break;

			case 25:

				if (text == "purify only cera material")

				{

					A(amplifyItemFile.PurifyOnlyCeraMaterials, child2, content);

				}

				break;

			}

		}

		return amplifyItemFile;

	}



	private static List<AmplifyOptionData> A(ScriptNode P_0, string P_1, Dictionary<string, int> P_2)

	{

		List<AmplifyOptionData> list = new List<AmplifyOptionData>();

		List<string> list2 = D(P_0, P_1);

		double num = 0.0;

		for (int i = 0; i + 2 < list2.Count; i += 3)

		{

			if (A(list2[i + 1], out var num2) && A(list2[i + 2], out var baseValue))

			{

				num += num2;

				list.Add(new AmplifyOptionData

				{

					OptionType = A(list2[i], P_2),

					CumulativeWeight = num,

					BaseValue = baseValue

				});

			}

		}

		return list;

	}



	private static List<AmplifyMaterialOption> a(ScriptNode P_0, string P_1, Dictionary<string, int> P_2)

	{

		List<AmplifyMaterialOption> list = new List<AmplifyMaterialOption>();

		List<string> list2 = D(P_0, P_1);

		for (int i = 0; i + 2 < list2.Count; i += 3)

		{

			if (int.TryParse(list2[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && int.TryParse(list2[i + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2))

			{

				list.Add(new AmplifyMaterialOption

				{

					OptionType = A(list2[i], P_2),

					ItemId = result,

					Count = result2

				});

			}

		}

		return list;

	}



	private static void A(Dictionary<int, int> P_0, ScriptNode P_1, string P_2)

	{

		foreach (KeyValuePair<int, int> item in A(P_1, P_2))

		{

			P_0[item.Key] = item.Value;

		}

	}



	private static Dictionary<int, int> A(ScriptNode P_0, string P_1)

	{

		Dictionary<int, int> dictionary = new Dictionary<int, int>();

		List<string> list = D(P_0, P_1);

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			if (int.TryParse(list[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) && int.TryParse(list[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2))

			{

				dictionary[result] = result2;

			}

		}

		return dictionary;

	}



	private static Dictionary<string, int> a(ScriptNode P_0, string P_1)

	{

		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		List<string> list = D(P_0, P_1);

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			if (int.TryParse(list[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

			{

				dictionary[a(list[i])] = result;

			}

		}

		return dictionary;

	}



	private static List<int> B(ScriptNode P_0, string P_1)

	{

		List<int> list = new List<int>();

		foreach (string item in D(P_0, P_1))

		{

			if (int.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

			{

				list.Add(result);

			}

		}

		return list;

	}



	private static List<double> b(ScriptNode P_0, string P_1)

	{

		List<double> list = new List<double>();

		foreach (string item2 in D(P_0, P_1))

		{

			if (A(item2, out var item))

			{

				list.Add(item);

			}

		}

		return list;

	}



	private static int A(ScriptNode P_0, string P_1, int P_2)

	{

		foreach (string item in D(P_0, P_1))

		{

			if (int.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

			{

				return result;

			}

		}

		return P_2;

	}



	private static double C(ScriptNode P_0, string P_1)

	{

		foreach (string item in D(P_0, P_1))

		{

			if (A(item, out var result))

			{

				return result;

			}

		}

		return 0.0;

	}



	private static Dictionary<string, double> c(ScriptNode P_0, string P_1)

	{

		Dictionary<string, double> dictionary = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

		List<string> list = D(P_0, P_1);

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			if (A(list[i + 1], out var value))

			{

				dictionary[a(list[i])] = value;

			}

		}

		return dictionary;

	}



	private static List<string> D(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			list.AddRange(A(dataItem.GetContent(P_1)));

		}

		if (list.Count == 0)

		{

			list.AddRange(A(P_0.GetContent(P_1)));

		}

		return list;

	}



	private static List<string> A(string P_0)

	{

		List<string> list = new List<string>();

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return list;

		}

		foreach (Match item in Regex.Matches(P_0, "`[^`]*`|-?\\d+(?:\\.\\d+)?"))

		{

			list.Add(item.Value);

		}

		return list;

	}



	private static AmplifyOptionType A(string P_0, Dictionary<string, int> P_1)

	{

		string text = a(P_0);

		if (P_1 != null && P_1.TryGetValue(text, out var value))

		{

			return A(value);

		}

		string text2 = text.ToLowerInvariant();

		if (!(text2 == "[physical defense]"))

		{

			if (!(text2 == "[magical defense]"))

			{

				if (!(text2 == "[physical attack]"))

				{

					if (!(text2 == "[magical attack]"))

					{

						if (text2 == "[all]")

						{

							return AmplifyOptionType.All;

						}

						return AmplifyOptionType.None;

					}

					return AmplifyOptionType.MagicalAttack;

				}

				return AmplifyOptionType.PhysicalAttack;

			}

			return AmplifyOptionType.MagicalDefense;

		}

		return AmplifyOptionType.PhysicalDefense;

	}



	private static AmplifyOptionType A(int P_0)

	{

		if (P_0 < 0 || P_0 > 5)

		{

			return AmplifyOptionType.None;

		}

		return (AmplifyOptionType)P_0;

	}



	private static bool A(string P_0, out double P_1)

	{

		return double.TryParse(P_0, NumberStyles.Float, CultureInfo.InvariantCulture, out P_1);

	}



	private static string a(string P_0)

	{

		return (P_0 ?? string.Empty).Trim().Trim('`').Trim();

	}

}

