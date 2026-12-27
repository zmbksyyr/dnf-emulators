using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace DNF115CN.Game.Protocol;

public static class PvfWeiyangResultRate
{
	public const int Scale = 1000000;

	public static int Draw(string rule, IReadOnlyList<int> weights)
	{
		if ((!(rule == "compound.trade") && !(rule == "compound.real.rarity")) || 1 == 0)
		{
			throw new InvalidDataException("Unsupported direct Weiyang result-rate rule: " + rule);
		}
		Validate(weights);
		return Pick(weights, RandomNumberGenerator.GetInt32(1000000));
	}

	public static int Pick(IReadOnlyList<int> weights, int ticket)
	{
		Validate(weights);
		if ((ticket < 0 || ticket >= 1000000) ? true : false)
		{
			throw new ArgumentOutOfRangeException("ticket");
		}
		int num = 0;
		for (int i = 0; i < weights.Count; i++)
		{
			num = checked(num + weights[i]);
			if (ticket < num)
			{
				return i;
			}
		}
		throw new InvalidDataException("Incomplete Weiyang result-rate interval");
	}

	private static void Validate(IReadOnlyList<int> weights)
	{
		if (weights.Count == 0 || weights.Any((int w) => w < 0) || ((IEnumerable<int>)weights).Sum((Func<int, long>)((int w) => w)) != 1000000)
		{
			throw new InvalidDataException("Weiyang result rate must retain the authored million-point vector");
		}
	}
}
