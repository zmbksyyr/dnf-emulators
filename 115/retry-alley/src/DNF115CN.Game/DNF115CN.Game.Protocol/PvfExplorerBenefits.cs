using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfExplorerBenefits
{
	public IReadOnlyDictionary<int, ExplorerLevelBenefit> Levels { get; }

	public PvfExplorerBenefits(IReadOnlyList<PvfToken> tokens, int maximum)
	{
		Dictionary<int, ExplorerLevelBenefit> levels = new Dictionary<int, ExplorerLevelBenefit>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Kind != 3 || tokens[i].Label != "attribute")
			{
				continue;
			}
			int j;
			for (j = i + 1; j < tokens.Count && (tokens[j].Kind != 3 || !(tokens[j].Label == "/attribute")); j++)
			{
			}
			if (j == tokens.Count || i + 1 == j || !tokens[i + 1].IsInteger || tokens[i + 1].Bits < 1)
			{
				throw new InvalidDataException("Unclosed/invalid explorer attribute");
			}
			int bits = tokens[i + 1].Bits;
			Dictionary<string, int> dictionary = new Dictionary<string, int>();
			decimal clearExperiencePercent = 0m;
			bool flag = false;
			foreach (PvfSection item in PvfTokens.Sections(tokens.Skip(i + 2).Take(j - i - 2), quotedLabels: false))
			{
				string name = item.Name;
				if ((!(name == "stat") && !(name == "grow")) || 1 == 0)
				{
					continue;
				}
				IReadOnlyList<PvfToken> values = item.Values;
				if (values.Count < 3 || !values[0].IsInteger || values[0].Bits < 1 || values[0].Bits > bits)
				{
					throw new InvalidDataException("Invalid explorer benefit level");
				}
				if (item.Name == "stat")
				{
					bool flag2;
					switch (values[1].Text)
					{
					case "str":
					case "con":
					case "int":
					case "wis":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					if (!flag2 || !values[2].IsInteger || values[2].Bits < 0 || !dictionary.TryAdd(values[1].Text, values[2].Bits))
					{
						throw new InvalidDataException("Invalid explorer stat benefit");
					}
				}
				else
				{
					if (flag || values[1].Text != "clear result exp up")
					{
						throw new InvalidDataException("Unknown explorer growth benefit");
					}
					clearExperiencePercent = PvfDungeonExperience.Number(values[2]);
					flag = true;
				}
			}
			if (dictionary.Count != 4 || !levels.TryAdd(bits, new ExplorerLevelBenefit(dictionary, clearExperiencePercent)))
			{
				throw new InvalidDataException("Incomplete/duplicate explorer benefits");
			}
			i = j;
		}
		if (maximum < 1 || Enumerable.Range(1, maximum).Any((int l) => !levels.ContainsKey(l)))
		{
			throw new InvalidDataException("Incomplete explorer benefit table");
		}
		Levels = levels;
	}
}
