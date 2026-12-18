using System;

using System.Collections.Generic;

using System.Linq;



namespace PvfLib;



public class CompoundAvatarFile : PvfModelBase

{

	private static readonly string[] PartNames = new string[8]

	{

		"hat",

		"hair",

		"face",

		"neck",

		"coat",

		"pants",

		"belt",

		"shoes"

	};



	public int Grade { get; set; } = -1;



	public int UpperGrade { get; set; } = -1;



	public Dictionary<string, int> RareRate { get; } = new Dictionary<string, int>();



	public Dictionary<string, int> UpperRareRate { get; } = new Dictionary<string, int>();



	public Dictionary<string, CompoundAvatarPool> Parts { get; } = new Dictionary<string, CompoundAvatarPool>();



	public int MaterialItemId { get; set; } = -1;



	public int MaterialUpperItemId { get; set; } = -1;



	public int MaterialMasterItemId { get; set; } = -1;



	public static CompoundAvatarFile Parse(string content)

	{

		if (string.IsNullOrEmpty(content))

		{

			return new CompoundAvatarFile

			{

				Root = new ScriptNode

				{

					Tag = "ROOT"

				},

				Content = (content ?? "")

			};

		}

		ScriptNode scriptNode = new ScriptParser().Parse(content);

		CompoundAvatarFile compoundAvatarFile = new CompoundAvatarFile

		{

			Root = scriptNode,

			Content = content

		};

		foreach (ScriptNode child in scriptNode.Children)

		{

			string text = child.Tag.ToLowerInvariant();

			if (text != null)

			{

				switch (text.Length)

				{

				case 15:

					switch (text[0])

					{

					case 'u':

						if (!(text == "upper rare rate"))

						{

							break;

						}

						A(child, content, compoundAvatarFile.UpperRareRate);

						continue;

					case 'm':

						if (!(text == "material_master"))

						{

							break;

						}

						compoundAvatarFile.MaterialMasterItemId = a(child, content);

						continue;

					}

					break;

				case 5:

					if (!(text == "grade"))

					{

						break;

					}

					compoundAvatarFile.Grade = PvfModelBase.ParseInt(child.GetFirstDataContent(content));

					continue;

				case 11:

					if (!(text == "upper grade"))

					{

						break;

					}

					compoundAvatarFile.UpperGrade = PvfModelBase.ParseInt(child.GetFirstDataContent(content));

					continue;

				case 9:

					if (!(text == "rare rate"))

					{

						break;

					}

					A(child, content, compoundAvatarFile.RareRate);

					continue;

				case 8:

					if (!(text == "material"))

					{

						break;

					}

					compoundAvatarFile.MaterialItemId = a(child, content);

					continue;

				case 14:

					if (!(text == "material_upper"))

					{

						break;

					}

					compoundAvatarFile.MaterialUpperItemId = a(child, content);

					continue;

				}

			}

			if (text.EndsWith(" avatar"))

			{

				string text2 = text.Substring(0, text.Length - " avatar".Length);

				if (Enumerable.Contains(PartNames, text2))

				{

					compoundAvatarFile.Parts[text2] = B(child, content);

				}

			}

		}

		return compoundAvatarFile;

	}



	private static IEnumerable<string> A(ScriptNode P_0, string P_1)

	{

		foreach (ScriptDataItem dataItem in P_0.DataItems)

		{

			string content = dataItem.GetContent(P_1);

			string[] array = content.Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

			for (int i = 0; i < array.Length; i++)

			{

				yield return array[i];

			}

		}

	}



	private static void A(ScriptNode P_0, string P_1, Dictionary<string, int> P_2)

	{

		List<string> list = A(P_0, P_1).ToList();

		for (int i = 0; i + 1 < list.Count; i += 2)

		{

			string key = PvfModelBase.StripBacktick(list[i]);

			if (int.TryParse(list[i + 1], out var result))

			{

				P_2[key] = result;

			}

		}

	}



	private static int a(ScriptNode P_0, string P_1)

	{

		List<string> list = A(P_0, P_1).ToList();

		if (list.Count < 2 || !int.TryParse(list[1], out var result))

		{

			return -1;

		}

		return result;

	}



	private static CompoundAvatarPool B(ScriptNode P_0, string P_1)

	{

		CompoundAvatarPool compoundAvatarPool = new CompoundAvatarPool();

		List<string> list = A(P_0, P_1).ToList();

		if (list.Count == 0 || !int.TryParse(list[0], out var result))

		{

			return compoundAvatarPool;

		}

		int i = 1;

		int num = 0;

		while (num < result && i + 1 < list.Count + 1)

		{

			if (int.TryParse(list[i], out var result2) && int.TryParse(list[i + 1], out var result3))

			{

				compoundAvatarPool.RarePool.Add((result2, result3));

			}

			num++;

			i += 2;

		}

		for (; i + 1 < list.Count; i += 2)

		{

			if (int.TryParse(list[i], out var result4) && int.TryParse(list[i + 1], out var result5))

			{

				compoundAvatarPool.UpperPool.Add((result4, result5));

			}

		}

		return compoundAvatarPool;

	}

}

