using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal static class PvfSpecialFields
{
	public static IReadOnlyList<PvfToken> Field(IReadOnlyList<PvfToken> tokens, string name)
	{
		return PvfTokens.Sections(tokens, quotedLabels: false).FirstOrDefault((PvfSection s) => s.Name == name)?.Values ?? Array.Empty<PvfToken>();
	}

	public static int? OptionalInteger(IReadOnlyList<PvfToken> tokens, string name)
	{
		PvfSection[] array = (from s in PvfTokens.Sections(tokens, quotedLabels: false)
			where s.Name == name
			select s).ToArray();
		if (array.Length == 0)
		{
			return null;
		}
		if (array.Any((PvfSection r) => r.Values.Count != 1 || !r.Values[0].IsInteger) || array.Select((PvfSection r) => r.Values[0].Bits).Distinct().Count() != 1)
		{
			throw new InvalidDataException("Invalid or conflicting [" + name + "]");
		}
		return array[0].Values[0].Bits;
	}

	public static int Integer(IReadOnlyList<PvfToken> tokens, string name)
	{
		return OptionalInteger(tokens, name) ?? throw new InvalidDataException("Missing [" + name + "]");
	}

	public static string Text(IReadOnlyList<PvfToken> tokens, string name)
	{
		IReadOnlyList<PvfToken> readOnlyList = Field(tokens, name);
		if (readOnlyList.Count == 1)
		{
			string text = readOnlyList[0].Text;
			if (text != null && text.Length > 0)
			{
				return text;
			}
		}
		throw new InvalidDataException("Invalid text [" + name + "]");
	}

	public static int[] Integers(IReadOnlyList<PvfToken> tokens, string name)
	{
		IReadOnlyList<PvfToken> source = Field(tokens, name);
		if (source.Any((PvfToken t) => !t.IsInteger))
		{
			throw new InvalidDataException("Invalid integers [" + name + "]");
		}
		return source.Select((PvfToken t) => t.Bits).ToArray();
	}

	public static IEnumerable<IReadOnlyList<PvfToken>> Blocks(IReadOnlyList<PvfToken> tokens, string name)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Kind != 3 || tokens[i].Label != name)
			{
				continue;
			}
			int num = i + 1;
			int num2 = 1;
			while (true)
			{
				int num3 = i + 1;
				i = num3;
				if (num3 >= tokens.Count)
				{
					break;
				}
				if (tokens[i].Kind == 3)
				{
					if (tokens[i].Label == name)
					{
						num2++;
					}
					if (tokens[i].Label == "/" + name && --num2 == 0)
					{
						break;
					}
				}
			}
			if (num2 != 0)
			{
				throw new InvalidDataException("Unclosed [" + name + "]");
			}
			yield return tokens.Skip(num).Take(i - num).ToArray();
		}
	}
}
