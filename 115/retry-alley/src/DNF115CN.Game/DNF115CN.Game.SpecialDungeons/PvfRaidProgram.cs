using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public static class PvfRaidProgram
{
	public static RaidRules.Rule[] Read(IReadOnlyList<PvfToken> tokens)
	{
		PvfSection[] array = PvfTokens.Sections(tokens, quotedLabels: false).ToArray();
		List<RaidRules.Rule> list = new List<RaidRules.Rule>();
		for (int i = 0; i < array.Length; i++)
		{
			if (!(array[i].Name != "trigger"))
			{
				int num = ++i;
				for (; i < array.Length && array[i].Name != "/trigger"; i++)
				{
				}
				if (i + 1 >= array.Length || array[i + 1].Name != "behavior")
				{
					throw new InvalidDataException("Unpaired raid trigger");
				}
				PvfSection[] subArray = array[num..i];
				num = (i += 2);
				for (; i < array.Length && array[i].Name != "/behavior"; i++)
				{
				}
				if (i >= array.Length)
				{
					throw new InvalidDataException("Unclosed raid behavior");
				}
				list.Add(new RaidRules.Rule(subArray, array[num..i]));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Missing raid program");
		}
		return list.ToArray();
	}

	public static IReadOnlyDictionary<string, int> Symbols(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count == 0 || tokens.Count % 2 != 0)
		{
			throw new InvalidDataException("Truncated raid symbols");
		}
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		int num = 0;
		while (num < tokens.Count)
		{
			if (tokens[num].IsInteger && tokens[num].Bits >= 0 && tokens[num + 1].Kind == 3)
			{
				string label = tokens[num + 1].Label;
				if (label != null && label.Length > 0 && dictionary.TryAdd(label, tokens[num].Bits))
				{
					num += 2;
					continue;
				}
			}
			throw new InvalidDataException("Invalid raid symbol pair");
		}
		if (dictionary.Values.Distinct().Count() != dictionary.Count)
		{
			throw new InvalidDataException("Duplicate raid symbol ID");
		}
		return dictionary;
	}

	public static RaidRules.Dungeon[] Dungeons(IReadOnlyList<PvfToken> phase, Func<int, bool> exists)
	{
		return PvfSpecialFields.Blocks(phase, "dungeon info").Select(delegate(IReadOnlyList<PvfToken> block)
		{
			PvfSection[] array = PvfTokens.Sections(block, quotedLabels: false).ToArray();
			int num = Array.FindIndex(array, (PvfSection s) => s.Name == "hp info");
			if (num >= 0 && num + 1 < array.Length)
			{
				int[] integers = array[num + 1].Integers;
				if (integers != null && integers.Length == 1)
				{
					int num2 = integers[0];
					int num3 = PvfSpecialFields.Integer(block, "index");
					string text = PvfSpecialFields.Text(block, "init state");
					bool flag = !exists(num3);
					if (!flag)
					{
						bool flag2;
						switch (text)
						{
						case "open":
						case "hide":
						case "close":
							flag2 = true;
							break;
						default:
							flag2 = false;
							break;
						}
						flag = !flag2;
					}
					if (flag || num2 < 0)
					{
						throw new InvalidDataException($"Invalid raid dungeon {num3}");
					}
					return new RaidRules.Dungeon(num3, PvfSpecialFields.Field(block, "type").FirstOrDefault()?.Text ?? "", text, array[num + 1].Name, num2, PvfSpecialFields.Integer(block, "party max"), PvfSpecialFields.OptionalInteger(block, "return village time").GetValueOrDefault(), PvfSpecialFields.OptionalInteger(block, "member retry time").GetValueOrDefault())
					{
						RetryGroup = PvfSpecialFields.OptionalInteger(block, "retry time group").GetValueOrDefault()
					};
				}
			}
			throw new InvalidDataException("Invalid raid HP symbol");
		}).ToArray();
	}

	public static RaidRules.Reward[] Rewards(IReadOnlyList<PvfToken> phase, int width, string tag = "clear reward item")
	{
		int num = width;
		if ((num != 0 && (uint)(num - 5) > 1u) || 1 == 0)
		{
			throw new ArgumentOutOfRangeException("width");
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(phase, tag).SingleOrDefault();
		if (readOnlyList == null)
		{
			return Array.Empty<RaidRules.Reward>();
		}
		return (from s in PvfTokens.Sections(readOnlyList, quotedLabels: false)
			where s.Name == "state reward"
			select s).Select(delegate(PvfSection s)
		{
			bool flag2;
			if (width == 0)
			{
				int count = s.Values.Count;
				bool flag = (uint)(count - 5) <= 1u;
				flag2 = !flag;
			}
			else
			{
				flag2 = s.Values.Count != width;
			}
			if (flag2 || s.Values[0].Text == null || s.Values.Skip(1).Any((PvfToken t) => !t.IsInteger) || s.Values[2].Bits < 0)
			{
				throw new InvalidDataException("Invalid raid reward row");
			}
			return new RaidRules.Reward(s.Values[0].Text, s.Values[1].Bits, s.Values[2].Bits, s.Values[3].Bits, s.Values[4].Bits, (s.Values.Count == 6) ? new int?(s.Values[5].Bits) : ((int?)null));
		}).ToArray();
	}
}
