using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class AzureMainLocalRewardPolicy
{
	public int[] CountWeights { get; set; } = new int[4] { 1, 3, 3, 2 };

	public string Source { get; set; } = "Nonofficial local test policy: 1/2/3/4 equipment rewards weighted 1/3/3/2, using current PVF normal equipment pools; not official probabilities";

	public void Validate()
	{
		bool flag = CountWeights.Length != 4 || CountWeights.Any((int w) => w < 0);
		if (!flag)
		{
			long num = ((IEnumerable<int>)CountWeights).Sum((Func<int, long>)((int w) => w));
			bool flag2 = ((num <= 0 || num > int.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || string.IsNullOrWhiteSpace(Source))
		{
			throw new InvalidDataException("Invalid explicitly nonofficial Azure Main reward policy");
		}
	}
}
