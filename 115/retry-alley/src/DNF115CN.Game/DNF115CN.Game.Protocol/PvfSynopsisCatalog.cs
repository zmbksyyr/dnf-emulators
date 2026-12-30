using System.Collections.Generic;
using System.IO;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSynopsisCatalog
{
	public const string Path = "n_quest/chronology/dnfsynopsis.cos";

	public IReadOnlyDictionary<int, int> Quests { get; }

	public PvfSynopsisCatalog(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, int> dictionary = new Dictionary<int, int>();
		bool flag = false;
		int? previous = null;
		int? num = null;
		foreach (PvfSection item in PvfTokens.Sections(tokens, quotedLabels: false))
		{
			switch (item.Name)
			{
			case "list":
				if (flag)
				{
					throw new InvalidDataException("Nested synopsis entry");
				}
				flag = true;
				num = null;
				previous = num;
				break;
			case "index":
				if (flag)
				{
					previous = Scalar(item, previous);
				}
				break;
			case "quest index":
				if (flag)
				{
					num = Scalar(item, num);
				}
				break;
			case "/list":
				if (!flag || !previous.HasValue || previous.GetValueOrDefault() < 0 || !num.HasValue || num.GetValueOrDefault() <= 0 || !dictionary.TryAdd(previous.Value, num.Value))
				{
					throw new InvalidDataException("Invalid or duplicate synopsis entry");
				}
				flag = false;
				break;
			}
		}
		if (flag || dictionary.Count == 0)
		{
			throw new InvalidDataException("Incomplete synopsis catalog");
		}
		Quests = dictionary;
	}

	private static int Scalar(PvfSection section, int? previous)
	{
		if (!previous.HasValue)
		{
			IReadOnlyList<PvfToken> values = section.Values;
			if (values != null && values.Count == 1)
			{
				PvfToken pvfToken = values[0];
				if ((object)pvfToken != null && pvfToken.IsInteger)
				{
					return pvfToken.Bits;
				}
			}
		}
		throw new InvalidDataException("Invalid synopsis scalar");
	}
}
