using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpTrainingSupportApc(uint SpecialIndex, uint ApcCode)
{
	public const string Path = "etc/mycharactersapc/mycharacters_special_apc.etc";

	public static PvfBoostUpTrainingSupportApc Build(IReadOnlyList<PvfToken> tokens)
	{
		List<PvfBoostUpTrainingSupportApc> list = new List<PvfBoostUpTrainingSupportApc>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Text != "[character]")
			{
				continue;
			}
			int j;
			for (j = i + 1; j < tokens.Count && tokens[j].Text != "[/character]"; j++)
			{
			}
			if (j == tokens.Count)
			{
				throw new InvalidDataException("Unclosed special APC record");
			}
			PvfToken[] row = tokens.Skip(i + 1).Take(j - i - 1).ToArray();
			if (row.Any((PvfToken t) => t.Text == "boost up event"))
			{
				int num = Array.FindIndex(row, (PvfToken t) => t.Text == "[type]");
				if (num >= 0 && num + 2 < row.Length && !(row[num + 1].Text != "event") && row[num + 2].IsInteger && row[num + 2].Bits == 662)
				{
					list.Add(new PvfBoostUpTrainingSupportApc(Number("[index]"), Number("[apc index]")));
					i = j;
				}
			}
			uint Number(string field)
			{
				int num2 = Array.FindIndex(row, (PvfToken t) => t.Text == field);
				if (num2 < 0 || num2 + 1 >= row.Length || !row[num2 + 1].IsInteger || row[num2 + 1].Bits <= 0)
				{
					throw new InvalidDataException("Missing special APC " + field);
				}
				return checked((uint)row[num2 + 1].Bits);
			}
		}
		if (list.Count != 1)
		{
			throw new InvalidDataException("Training662 requires one authored special APC");
		}
		return list[0];
	}
}
