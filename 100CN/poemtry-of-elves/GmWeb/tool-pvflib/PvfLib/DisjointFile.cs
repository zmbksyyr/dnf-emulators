using System;

using System.Collections.Generic;

using System.Globalization;



namespace PvfLib;



public sealed class DisjointFile : PvfModelBase

{

	public Dictionary<string, List<int>> CubeIndexes { get; } = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);



	public double CubeCreationBase { get; set; } = 150.0;



	public List<double> CubeCreationMultipliers { get; } = new List<double>();



	public List<List<int>> AdditionalResults { get; } = new List<List<int>>();



	public List<DisjointAdditionalResultConst> AdditionalResultConsts { get; } = new List<DisjointAdditionalResultConst>();



	public List<DisjointExpandResult> ExpandResults { get; } = new List<DisjointExpandResult>();



	public static DisjointFile Parse(string content)

	{

		ScriptNode scriptNode = new ScriptParser().Parse(content ?? string.Empty);

		DisjointFile disjointFile = new DisjointFile

		{

			Root = scriptNode,

			Content = (content ?? string.Empty)

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = (child.Tag ?? string.Empty).ToLowerInvariant();

			if (!(text == "cube index"))

			{

				if (!(text == "cube creation const"))

				{

					if (!(text == "additional result"))

					{

						if (!(text == "additional result const"))

						{

							if (!(text == "additional result expand"))

							{

								if (text == "additional result expand const")

								{

									disjointFile.c(child);

								}

							}

							else

							{

								disjointFile.C(child);

							}

						}

						else

						{

							disjointFile.b(child);

						}

					}

					else

					{

						disjointFile.B(child);

					}

				}

				else

				{

					disjointFile.a(child);

				}

			}

			else

			{

				disjointFile.A(child);

			}

		}

		return disjointFile;

	}



	public int GetNoElementCubeItemId()

	{

		if (CubeIndexes.TryGetValue("[no element]", out var value) && value.Count > 0)

		{

			return value[0];

		}

		return 3037;

	}



	public double GetCubeCreationMultiplier(int rarity)

	{

		if (CubeCreationMultipliers.Count == 0)

		{

			return 1.0;

		}

		int num = A(rarity);

		if (num < 0 || num >= CubeCreationMultipliers.Count)

		{

			num = 0;

		}

		return CubeCreationMultipliers[num];

	}



	public IReadOnlyList<int> GetAdditionalItems(int rarity)

	{

		int num = B(rarity);

		if (num < 0 || num >= AdditionalResults.Count)

		{

			return Array.Empty<int>();

		}

		return AdditionalResults[num];

	}



	public DisjointAdditionalResultConst GetAdditionalConst(int rarity)

	{

		int num = B(rarity);

		if (num < 0 || num >= AdditionalResultConsts.Count)

		{

			return null;

		}

		return AdditionalResultConsts[num];

	}



	public DisjointExpandResult GetExpandResult(int rarity)

	{

		int num = b(rarity);

		if (num < 0 || num >= ExpandResults.Count)

		{

			return null;

		}

		return ExpandResults[num];

	}



	private void A(ScriptNode P_0)

	{

		foreach (string item in D(P_0))

		{

			List<string> list = A(item);

			if (list.Count < 2)

			{

				continue;

			}

			string text = a(list[0]);

			List<int> list2 = new List<int>();

			for (int i = 1; i < list.Count; i++)

			{

				if (int.TryParse(list[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

				{

					list2.Add(result);

				}

			}

			if (!string.IsNullOrWhiteSpace(text) && list2.Count > 0)

			{

				CubeIndexes[text] = list2;

			}

		}

	}



	private void a(ScriptNode P_0)

	{

		List<double> list = a(d(P_0));

		if (list.Count != 0)

		{

			CubeCreationBase = ((list[0] > 0.0) ? list[0] : CubeCreationBase);

			CubeCreationMultipliers.Clear();

			for (int i = 1; i < list.Count; i++)

			{

				CubeCreationMultipliers.Add(list[i]);

			}

		}

	}



	private void B(ScriptNode P_0)

	{

		AdditionalResults.Clear();

		List<int> list = A(d(P_0));

		int num = 0;

		while (num < list.Count)

		{

			int num2 = Math.Max(0, list[num++]);

			List<int> list2 = new List<int>();

			int num3 = 0;

			while (num3 < num2 && num < list.Count)

			{

				if (list[num] > 0)

				{

					list2.Add(list[num]);

				}

				num3++;

				num++;

			}

			AdditionalResults.Add(list2);

		}

	}



	private void b(ScriptNode P_0)

	{

		AdditionalResultConsts.Clear();

		List<double> list = a(d(P_0));

		if (list.Count == 0)

		{

			return;

		}

		int num = ((AdditionalResults.Count > 0) ? AdditionalResults.Count : a(list.Count));

		int num2 = 0;

		for (int i = 0; i < num; i++)

		{

			if (num2 >= list.Count)

			{

				break;

			}

			int num3 = num - i - 1;

			if (list.Count - num2 == 1 + num3 * 4)

			{

				AdditionalResultConsts.Add(new DisjointAdditionalResultConst

				{

					GreatCountDivisor = list[num2]

				});

				num2++;

				continue;

			}

			AdditionalResultConsts.Add(new DisjointAdditionalResultConst

			{

				GreatCountDivisor = ((num2 < list.Count) ? list[num2] : 0.0),

				NormalCountDivisor = ((num2 + 1 < list.Count) ? list[num2 + 1] : 0.0),

				GreatChancePercent = ((num2 + 2 < list.Count) ? list[num2 + 2] : 0.0),

				NormalChancePercent = ((num2 + 3 < list.Count) ? list[num2 + 3] : 0.0)

			});

			num2 += 4;

		}

	}



	private void C(ScriptNode P_0)

	{

		ExpandResults.Clear();

		List<int> list = A(d(P_0));

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			int num = list[i];

			int num2 = list[i + 1];

			ExpandResults.Add(new DisjointExpandResult

			{

				Enabled = (num > 0 && num2 > 0),

				ItemTemplateId = num2

			});

		}

	}



	private void c(ScriptNode P_0)

	{

		List<double> list = a(d(P_0));

		int num = 0;

		for (int i = 0; i < ExpandResults.Count; i++)

		{

			if (num >= list.Count)

			{

				break;

			}

			int num2 = ExpandResults.Count - i - 1;

			if (!ExpandResults[i].Enabled && ExpandResults[i].ItemTemplateId <= 0 && num + 1 < list.Count && list.Count - (num + 2) == num2 * 3)

			{

				ExpandResults[i].LevelDivisor = list[num];

				ExpandResults[i].GreatChancePercent = list[num + 1];

				ExpandResults[i].NormalChancePercent = 0.0;

				num += 2;

				continue;

			}

			if (num + 2 < list.Count)

			{

				ExpandResults[i].LevelDivisor = list[num];

				ExpandResults[i].GreatChancePercent = list[num + 1];

				ExpandResults[i].NormalChancePercent = list[num + 2];

				num += 3;

				continue;

			}

			break;

		}

	}



	private IEnumerable<string> D(ScriptNode P_0)

	{

		if (P_0 == null || P_0.DataItems == null)

		{

			yield break;

		}

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string text = dataItem.GetContent(Content).Trim();

			if (!string.IsNullOrWhiteSpace(text))

			{

				yield return text;

			}

		}

	}



	private List<string> d(ScriptNode P_0)

	{

		List<string> list = new List<string>();

		foreach (string item in D(P_0))

		{

			list.AddRange(A(item));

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

		int num = -1;

		bool flag = false;

		for (int i = 0; i < P_0.Length; i++)

		{

			char c = P_0[i];

			if (c == '`')

			{

				flag = !flag;

			}

			if (char.IsWhiteSpace(c) && !flag)

			{

				if (num >= 0)

				{

					list.Add(P_0.Substring(num, i - num));

					num = -1;

				}

			}

			else if (num < 0)

			{

				num = i;

			}

		}

		if (num >= 0)

		{

			list.Add(P_0.Substring(num));

		}

		return list;

	}



	private static List<int> A(IEnumerable<string> P_0)

	{

		List<int> list = new List<int>();

		foreach (string item in P_0)

		{

			if (int.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

			{

				list.Add(result);

			}

		}

		return list;

	}



	private static List<double> a(IEnumerable<string> P_0)

	{

		List<double> list = new List<double>();

		foreach (string item in P_0)

		{

			if (double.TryParse(item, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))

			{

				list.Add(result);

			}

		}

		return list;

	}



	private static string a(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return null;

		}

		string text = P_0.Trim();

		if (text.Length >= 2 && text[0] == '`' && text[text.Length - 1] == '`')

		{

			text = text.Substring(1, text.Length - 2);

		}

		return text.Trim().ToLowerInvariant();

	}



	private static int A(int P_0)

	{

		if (P_0 < 0)

		{

			return 0;

		}

		return P_0;

	}



	private static int a(int P_0)

	{

		if (P_0 <= 0)

		{

			return 0;

		}

		if ((P_0 - 1) % 4 == 0)

		{

			return 1 + (P_0 - 1) / 4;

		}

		return (P_0 + 3) / 4;

	}



	private static int B(int P_0)

	{

		if (P_0 < 0)

		{

			return 0;

		}

		return P_0;

	}



	private static int b(int P_0)

	{

		switch (P_0)

		{

		case 6:

			return 5;

		case 0:

		case 1:

		case 2:

		case 3:

		case 4:

			return P_0;

		default:

			return -1;

		}

	}

}

