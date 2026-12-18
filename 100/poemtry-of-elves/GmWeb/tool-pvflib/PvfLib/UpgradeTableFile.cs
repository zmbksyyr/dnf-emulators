using System;

using System.Collections.Generic;

using System.Globalization;

using System.Text.RegularExpressions;



namespace PvfLib;



public sealed class UpgradeTableFile : PvfModelBase

{

	private sealed class NameNumberPair

	{

		public string Name { get; set; }



		public double Value { get; set; }

	}



	private const int UpgradeRowValueCount = 19;



	public List<UpgradeTableDefinition> Tables { get; set; } = new List<UpgradeTableDefinition>();



	public int NoticeLevel { get; set; } = -1;



	public List<int> LevelValues { get; set; } = new List<int>();



	public List<double> CostWeightsByRarity { get; set; } = new List<double>();



	public List<double> StatWeightsByRarity { get; set; } = new List<double>();



	public List<double> TypeWeights { get; set; } = new List<double>();



	public List<int> Costs { get; set; } = new List<int>();



	public List<double> RepairCostRatesByUpgradeLevel { get; set; } = new List<double>();



	public Dictionary<string, int> DestroyLevelByRarity { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);



	public Dictionary<string, int> MaxUpgradeLevelByRarity { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);



	public UpgradeDisjointConfig Disjoint { get; set; } = new UpgradeDisjointConfig();



	public Dictionary<int, double> CostWeightByUpgradeLevel { get; set; } = new Dictionary<int, double>();



	public List<int> UpgradeMachineFrameBaseTime { get; set; } = new List<int>();



	public List<UpgradeMachineFrameRate> UpgradeMachineFrameRates { get; set; } = new List<UpgradeMachineFrameRate>();



	public List<int[]> AmplificationConsts { get; set; } = new List<int[]>();



	public UpgradeTableDefinition GetTable(string tableType)

	{

		if (string.IsNullOrWhiteSpace(tableType))

		{

			return null;

		}

		foreach (UpgradeTableDefinition table in Tables)

		{

			if (string.Equals(table.TableType, tableType, StringComparison.OrdinalIgnoreCase))

			{

				return table;

			}

		}

		return null;

	}



	public static UpgradeTableFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new UpgradeTableFile

			{

				Content = (content ?? ""),

				Root = new ScriptNode

				{

					Tag = "ROOT"

				}

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		UpgradeTableFile upgradeTableFile = new UpgradeTableFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (text == null)

			{

				continue;

			}

			switch (text.Length)

			{

			case 5:

				switch (text[0])

				{

				case 't':

					if (text == "table")

					{

						upgradeTableFile.Tables.AddRange(A(child, content));

					}

					break;

				case 'l':

					if (text == "level")

					{

						upgradeTableFile.LevelValues = E(child, content);

					}

					break;

				}

				break;

			case 22:

				switch (text[0])

				{

				case 'c':

					if (text == "cost weights by rarity")

					{

						upgradeTableFile.CostWeightsByRarity = e(child, content);

					}

					break;

				case 's':

					if (text == "stat weights by rarity")

					{

						upgradeTableFile.StatWeightsByRarity = e(child, content);

					}

					break;

				}

				break;

			case 4:

				switch (text[0])

				{

				case 't':

					if (text == "type")

					{

						upgradeTableFile.TypeWeights = e(child, content);

					}

					break;

				case 'c':

					if (text == "cost")

					{

						upgradeTableFile.Costs = E(child, content);

					}

					break;

				}

				break;

			case 6:

				if (text == "notice")

				{

					upgradeTableFile.NoticeLevel = PvfModelBase.ParseInt(child.GetFirstDataContent(content));

				}

				break;

			case 33:

				if (text == "repair cost rate by upgrade level")

				{

					upgradeTableFile.RepairCostRatesByUpgradeLevel = e(child, content);

				}

				break;

			case 23:

				if (text == "destroy level by rarity")

				{

					upgradeTableFile.DestroyLevelByRarity = C(child, content);

				}

				break;

			case 27:

				if (text == "max upgrade level by rarity")

				{

					upgradeTableFile.MaxUpgradeLevelByRarity = C(child, content);

				}

				break;

			case 8:

				if (text == "disjoint")

				{

					upgradeTableFile.Disjoint = a(child, content);

				}

				break;

			case 28:

				if (text == "cost weight by upgrade level")

				{

					upgradeTableFile.CostWeightByUpgradeLevel = D(child, content);

				}

				break;

			case 31:

				if (text == "upgrade machine frame base time")

				{

					upgradeTableFile.UpgradeMachineFrameBaseTime = E(child, content);

				}

				break;

			case 26:

				if (text == "upgrade machine frame rate")

				{

					upgradeTableFile.UpgradeMachineFrameRates = B(child, content);

				}

				break;

			case 19:

				if (text == "amplification const")

				{

					upgradeTableFile.AmplificationConsts = b(child, content);

				}

				break;

			}

		}

		return upgradeTableFile;

	}



	private static List<UpgradeTableDefinition> A(ScriptNode P_0, string P_1)

	{

		List<UpgradeTableDefinition> list = new List<UpgradeTableDefinition>();

		if (P_0 == null)

		{

			return list;

		}

		List<ScriptNode> children = P_0.GetChildren("table type");

		if (children.Count == 0)

		{

			children.Add(P_0);

		}

		foreach (ScriptNode item2 in children)

		{

			List<string> list2 = F(item2, P_1);

			if (list2.Count == 0)

			{

				list2 = B(P_0.GetContent(P_1));

			}

			if (list2.Count == 0)

			{

				continue;

			}

			UpgradeTableDefinition upgradeTableDefinition = new UpgradeTableDefinition();

			int num = 0;

			if (!b(list2[0]))

			{

				upgradeTableDefinition.TableType = C(list2[0]);

				num = 1;

			}

			List<double> list3 = new List<double>();

			for (int i = num; i < list2.Count; i++)

			{

				if (A(list2[i], out var item))

				{

					list3.Add(item);

				}

			}

			for (int j = 0; j + 19 <= list3.Count; j += 19)

			{

				double[] array = new double[19];

				list3.CopyTo(j, array, 0, 19);

				upgradeTableDefinition.Rows.Add(new UpgradeTableRow

				{

					TableType = upgradeTableDefinition.TableType,

					RowIndex = upgradeTableDefinition.Rows.Count,

					Values = array

				});

			}

			for (int k = upgradeTableDefinition.Rows.Count * 19; k < list3.Count; k++)

			{

				upgradeTableDefinition.TrailingValues.Add(list3[k]);

			}

			list.Add(upgradeTableDefinition);

		}

		return list;

	}



	private static UpgradeDisjointConfig a(ScriptNode P_0, string P_1)

	{

		UpgradeDisjointConfig upgradeDisjointConfig = new UpgradeDisjointConfig();

		if (P_0 == null)

		{

			return upgradeDisjointConfig;

		}

		foreach (ScriptNode child in P_0.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (!(text == "disjoint bonus item"))

			{

				if (!(text == "equip level const"))

				{

					if (!(text == "upgrade failed bonus weight by rarity"))

					{

						if (!(text == "upgrade const for bonus item count"))

						{

							if (text == "correction grade by rarity")

							{

								upgradeDisjointConfig.CorrectionGradeByRarity = C(child, P_1);

							}

						}

						else

						{

							upgradeDisjointConfig.UpgradeConstForBonusItemCount = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

						}

					}

					else

					{

						upgradeDisjointConfig.UpgradeFailedBonusWeightByRarity = c(child, P_1);

					}

				}

				else

				{

					upgradeDisjointConfig.EquipLevelConst = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

				}

			}

			else

			{

				upgradeDisjointConfig.DisjointBonusItemId = PvfModelBase.ParseInt(child.GetFirstDataContent(P_1));

			}

		}

		return upgradeDisjointConfig;

	}



	private static List<UpgradeMachineFrameRate> B(ScriptNode P_0, string P_1)

	{

		List<UpgradeMachineFrameRate> list = new List<UpgradeMachineFrameRate>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			List<double> list2 = a(dataItem.GetContent(P_1));

			if (list2.Count != 0)

			{

				list.Add(new UpgradeMachineFrameRate

				{

					UpgradeLevel = A(list2[0]),

					Values = list2.ToArray()

				});

			}

		}

		return list;

	}



	private static List<int[]> b(ScriptNode P_0, string P_1)

	{

		List<int[]> list = new List<int[]>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			List<int> list2 = A(dataItem.GetContent(P_1));

			if (list2.Count > 0)

			{

				A(list, list2);

			}

		}

		if (list.Count == 0)

		{

			string[] array = P_0.GetContent(P_1).Split(new string[2]

			{

				"\r\n",

				"\n"

			}, StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < array.Length; i++)

			{

				List<int> list3 = A(array[i]);

				if (list3.Count > 0)

				{

					A(list, list3);

				}

			}

		}

		return list;

	}



	private static void A(List<int[]> P_0, List<int> P_1)

	{

		if (P_1.Count > 4 && P_1.Count % 4 == 0)

		{

			for (int i = 0; i < P_1.Count; i += 4)

			{

				P_0.Add(new int[4]

				{

					P_1[i],

					P_1[i + 1],

					P_1[i + 2],

					P_1[i + 3]

				});

			}

		}

		else

		{

			P_0.Add(P_1.ToArray());

		}

	}



	private static Dictionary<string, int> C(ScriptNode P_0, string P_1)

	{

		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		foreach (NameNumberPair item in d(P_0, P_1))

		{

			dictionary[item.Name] = A(item.Value);

		}

		return dictionary;

	}



	private static Dictionary<string, double> c(ScriptNode P_0, string P_1)

	{

		Dictionary<string, double> dictionary = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

		foreach (NameNumberPair item in d(P_0, P_1))

		{

			dictionary[item.Name] = item.Value;

		}

		return dictionary;

	}



	private static Dictionary<int, double> D(ScriptNode P_0, string P_1)

	{

		Dictionary<int, double> dictionary = new Dictionary<int, double>();

		if (P_0 == null)

		{

			return dictionary;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			List<double> list = a(dataItem.GetContent(P_1));

			for (int i = 0; i + 1 < list.Count; i += 2)

			{

				dictionary[A(list[i])] = list[i + 1];

			}

		}

		return dictionary;

	}



	private static List<NameNumberPair> d(ScriptNode P_0, string P_1)

	{

		List<NameNumberPair> list = new List<NameNumberPair>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			List<string> list2 = B(dataItem.GetContent(P_1));

			for (int i = 0; i + 1 < list2.Count; i += 2)

			{

				if (!b(list2[i]) && A(list2[i + 1], out var value))

				{

					list.Add(new NameNumberPair

					{

						Name = C(list2[i]),

						Value = value

					});

				}

			}

		}

		return list;

	}



	private static List<int> E(ScriptNode P_0, string P_1)

	{

		List<int> list = new List<int>();

		foreach (double item in e(P_0, P_1))

		{

			list.Add(A(item));

		}

		return list;

	}



	private static List<double> e(ScriptNode P_0, string P_1)

	{

		List<double> list = new List<double>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			list.AddRange(a(dataItem.GetContent(P_1)));

		}

		return list;

	}



	private static List<int> A(string P_0)

	{

		List<int> list = new List<int>();

		foreach (double item in a(P_0))

		{

			list.Add(A(item));

		}

		return list;

	}



	private static List<double> a(string P_0)

	{

		List<double> list = new List<double>();

		foreach (string item2 in B(P_0))

		{

			if (A(item2, out var item))

			{

				list.Add(item);

			}

		}

		return list;

	}



	private static List<string> F(ScriptNode P_0, string P_1)

	{

		List<string> list = new List<string>();

		if (P_0 == null)

		{

			return list;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			list.AddRange(B(dataItem.GetContent(P_1)));

		}

		return list;

	}



	private static List<string> B(string P_0)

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



	private static bool A(string P_0, out double P_1)

	{

		return double.TryParse(P_0, NumberStyles.Float, CultureInfo.InvariantCulture, out P_1);

	}



	private static bool b(string P_0)

	{

		double num;

		return A(P_0, out num);

	}



	private static string C(string P_0)

	{

		return (P_0 ?? string.Empty).Trim().Trim('`').Trim();

	}



	private static int A(double P_0)

	{

		return Convert.ToInt32(Math.Round(P_0, MidpointRounding.AwayFromZero));

	}

}

