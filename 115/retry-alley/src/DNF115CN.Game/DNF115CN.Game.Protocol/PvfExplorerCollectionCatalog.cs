using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfExplorerCollectionCatalog
{
	public const string ScriptPath = "contents/2023/adventurecollection/etc/adventurecollection.cos";

	public bool ConsumeItem { get; }

	public IReadOnlyList<ExplorerCollectionBook> Books { get; }

	public PvfExplorerCollectionCatalog(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		int num = Scalar(sections, "delete material item");
		if ((uint)num > 1u)
		{
			throw new InvalidDataException("Invalid collection consumption rule");
		}
		ConsumeItem = num == 1;
		List<ExplorerCollectionBook> list = new List<ExplorerCollectionBook>();
		string[] array = new string[2] { "monster card collection", "equip item collection" };
		foreach (string name in array)
		{
			IReadOnlyList<PvfSection> readOnlyList = Block(sections, name);
			List<ExplorerCollectionGroup> list2 = new List<ExplorerCollectionGroup>();
			for (int j = 0; j < readOnlyList.Count; j++)
			{
				if (readOnlyList[j].Name != "group")
				{
					continue;
				}
				int k;
				for (k = j + 1; k < readOnlyList.Count && readOnlyList[k].Name != "/group"; k++)
				{
				}
				if (k == readOnlyList.Count)
				{
					throw new InvalidDataException("Unclosed collection group");
				}
				PvfSection[] array2 = readOnlyList.Skip(j + 1).Take(k - j - 1).ToArray();
				j = k;
				int num2 = Scalar(array2, "index");
				int num3 = Scalar(array2, "need registered item index count");
				uint[] array3 = (from v in Integers(array2.Single((PvfSection s) => s.Name == "need item index").Values)
					select checked((uint)v)).ToArray();
				if (num2 < 0 || num3 <= 0 || num3 > array3.Length || array3.Any((uint v) => v == 0) || array3.Distinct().Count() != array3.Length)
				{
					throw new InvalidDataException("Invalid collection group items");
				}
				int[] array4 = Integers(array2.Single((PvfSection s) => s.Name == "rewards").Values);
				List<ExplorerCollectionReward> list3 = new List<ExplorerCollectionReward>();
				int num4 = 0;
				while (num4 < array4.Length)
				{
					int num5 = array4[num4++];
					int num6;
					switch (num5)
					{
					case 0:
					case 1:
						num6 = 2;
						break;
					case 2:
						num6 = 1;
						break;
					default:
						throw new InvalidDataException("Unknown collection reward type");
					}
					int num7 = num6;
					if (num4 + num7 > array4.Length)
					{
						throw new InvalidDataException("Truncated collection reward");
					}
					int num8 = array4[num4++];
					int num9 = ((num7 != 2) ? 1 : array4[num4++]);
					if (num8 < 0 || num9 < 0 || (num5 == 0 && (num8 == 0 || num9 == 0)))
					{
						throw new InvalidDataException("Invalid collection reward");
					}
					list3.Add(new ExplorerCollectionReward(num5, (uint)num8, (uint)num9));
				}
				list2.Add(new ExplorerCollectionGroup((uint)num2, array3, num3, list3, array2.Any((PvfSection s) => s.Name == "not convert item index"), array2.Any((PvfSection s) => s.Name == "need item compression")));
			}
			int[] pairs = Integers(readOnlyList.Single((PvfSection s) => s.Name == "forced convert table").Values);
			if (pairs.Length % 2 != 0 || list2.Select((ExplorerCollectionGroup g) => g.Id).Distinct().Count() != list2.Count)
			{
				throw new InvalidDataException("Invalid collection conversion/group table");
			}
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			int i2;
			for (i2 = 0; i2 < pairs.Length; i2 += 2)
			{
				if (pairs[i2] <= 0 || pairs[i2 + 1] <= 0 || !list2.Any((ExplorerCollectionGroup g) => g.Items.Contains((uint)pairs[i2 + 1])) || !dictionary.TryAdd((uint)pairs[i2], (uint)pairs[i2 + 1]))
				{
					throw new InvalidDataException("Invalid collection conversion");
				}
			}
			list.Add(new ExplorerCollectionBook(list2, dictionary));
		}
		Books = list;
	}

	private static int[] Integers(IReadOnlyList<PvfToken> v)
	{
		if (!v.All((PvfToken t) => t.IsInteger))
		{
			throw new InvalidDataException("Expected collection integers");
		}
		return v.Select((PvfToken t) => t.Bits).ToArray();
	}

	private static int Scalar(IReadOnlyList<PvfSection> sections, string name)
	{
		int[] array = Integers(sections.Single((PvfSection s) => s.Name == name).Values);
		if (array.Length != 1)
		{
			throw new InvalidDataException("Invalid collection scalar");
		}
		return array[0];
	}

	private static IReadOnlyList<PvfSection> Block(IReadOnlyList<PvfSection> sections, string name)
	{
		int num = Enumerable.Range(0, sections.Count).Single((int i) => sections[i].Name == name);
		int num2 = Enumerable.Range(num + 1, sections.Count - num - 1).First((int i) => sections[i].Name == "/" + name);
		return sections.Skip(num + 1).Take(num2 - num - 1).ToArray();
	}
}
