using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfApocalypseGates
{
	public static int[] Board(PvfLateLegionCatalog.Operation operation, long elapsedMilliseconds)
	{
		if (elapsedMilliseconds < 0)
		{
			throw new InvalidDataException("Negative Apocalypse gate elapsed time");
		}
		long left = checked(((IEnumerable<int[]>)operation.GateScheduleRows).Max((Func<int[], long>)((int[] r) => r[0])) * 1000 - elapsedMilliseconds);
		if (left <= 0)
		{
			return new int[4];
		}
		return operation.GateScheduleRows.Where((int[] r) => (long)r[0] * 1000L >= left).MinBy((int[] r) => r[0])[1..];
	}

	public static int[] Path(PvfLateLegionCatalog.Operation operation, int flow)
	{
		int[] array = operation.GateFlowRows.SingleOrDefault((int[] r) => r[0] == flow) ?? throw new InvalidDataException("Missing Apocalypse gate flow");
		int[] array2 = array[1..].TakeWhile((int p) => p >= 0).ToArray();
		if (array2.Length == 0 || array2.Any((int p) => (p < 2 || p > 5) ? true : false) || !array2.SequenceEqual(array2.Distinct().Order()) || array[(array2.Length + 1)..].Any((int p) => p != -1))
		{
			throw new InvalidDataException("Apocalypse gate flow is not an owned forward route");
		}
		return array2;
	}
}
