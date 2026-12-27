using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRaidSymbols
{
	public IReadOnlyDictionary<string, int> Ids { get; }

	public IReadOnlyDictionary<int, string> Names { get; }

	public IReadOnlyList<int[]> Groups { get; }

	public PvfRaidSymbols(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		Dictionary<int, string> dictionary2 = new Dictionary<int, string>();
		int at = 0;
		while (at < tokens.Count && tokens[at].IsInteger)
		{
			int bits = tokens[at++].Bits;
			if (bits > 0 && at != tokens.Count && tokens[at].Kind == 3)
			{
				string label = tokens[at].Label;
				if (label != null && label.Length > 0 && !label.StartsWith('/'))
				{
					string text = label;
					at++;
					if (!dictionary.TryAdd(text, bits) || !dictionary2.TryAdd(bits, text))
					{
						throw new InvalidDataException("Duplicate raid symbol identity");
					}
					continue;
				}
			}
			throw new InvalidDataException("Invalid raid symbol declaration");
		}
		List<int[]> list = new List<int[]>();
		if (at < tokens.Count)
		{
			Expect("symbol table");
			while (at < tokens.Count && tokens[at].Label != "/symbol table")
			{
				Expect("symbol group");
				List<int> list2 = new List<int>();
				while (at < tokens.Count && tokens[at].Label != "/symbol group")
				{
					PvfToken pvfToken = tokens[at++];
					if (pvfToken.IsInteger)
					{
						list2.Add(pvfToken.Bits);
						continue;
					}
					if (pvfToken.Kind == 3)
					{
						string label2 = pvfToken.Label;
						if (label2 != null && dictionary.TryGetValue(label2, out var value))
						{
							list2.Add(value);
							continue;
						}
					}
					throw new InvalidDataException("Unresolved raid symbol group operand");
				}
				Expect("/symbol group");
				list.Add(list2.ToArray());
			}
			Expect("/symbol table");
		}
		if (at != tokens.Count)
		{
			throw new InvalidDataException("Unexpected raid symbol table suffix");
		}
		Ids = dictionary;
		Names = dictionary2;
		Groups = list;
		void Expect(string text2)
		{
			if (at == tokens.Count || tokens[at].Kind != 3 || tokens[at++].Label != text2)
			{
				throw new InvalidDataException("Missing raid symbol table marker: " + text2);
			}
		}
	}
}
