using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Pvf;

public sealed record PvfSection(string Name, IReadOnlyList<PvfToken> Values)
{
	public int[] Integers => (from t in Values
		where t.IsInteger
		select t.Bits).ToArray();
}
