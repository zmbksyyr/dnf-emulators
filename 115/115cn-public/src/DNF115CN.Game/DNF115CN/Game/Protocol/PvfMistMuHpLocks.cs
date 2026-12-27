using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMistMuHpLocks
{
	private readonly IReadOnlyList<int>[] phases;

	public string Fingerprint { get; }

	private PvfMistMuHpLocks(int[][] values, IReadOnlyList<PvfToken> tokens)
	{
		phases = ((IEnumerable<int[]>)values).Select((Func<int[], IReadOnlyList<int>>)((int[] v) => Array.AsReadOnly(v))).ToArray();
		Fingerprint = PvfModernRaidCatalog.Fingerprint(tokens);
	}

	public IReadOnlyList<int> ForPhase(int phase)
	{
		if ((uint)(phase - 1) > 1u)
		{
			throw new InvalidDataException("Mu HP lock phase is outside its authored vectors");
		}
		return phases[phase - 1];
	}

	internal static PvfMistMuHpLocks Parse(IReadOnlyList<PvfToken> tokens, string field)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, field);
		if (readOnlyList.Any((PvfToken t) => !t.IsInteger))
		{
			throw new InvalidDataException("Invalid Mu HP lock operand");
		}
		int num = 0;
		int[][] array = new int[2][];
		for (int num2 = 0; num2 < array.Length; num2++)
		{
			if (num >= readOnlyList.Count || readOnlyList[num].Bits < 0 || readOnlyList[num].Bits > readOnlyList.Count - num - 1)
			{
				throw new InvalidDataException("Truncated Mu HP lock vector");
			}
			int bits = readOnlyList[num++].Bits;
			array[num2] = (from t in readOnlyList.Skip(num).Take(bits)
				select t.Bits).ToArray();
			if (array[num2].Any((int v) => (v <= 0 || v > 10000) ? true : false))
			{
				throw new InvalidDataException("Mu HP lock threshold is outside normalized HP");
			}
			num += bits;
		}
		if (num != readOnlyList.Count)
		{
			throw new InvalidDataException("Trailing Mu HP lock operands");
		}
		return new PvfMistMuHpLocks(array, readOnlyList);
	}
}
