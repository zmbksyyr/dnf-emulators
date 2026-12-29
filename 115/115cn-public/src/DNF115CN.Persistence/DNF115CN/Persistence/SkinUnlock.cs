using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SkinUnlock(uint Skin, bool AccountWide, uint[]? AdditionalSkins = null)
{
	public IEnumerable<uint> AllSkins()
	{
		yield return Skin;
		if (AdditionalSkins == null)
		{
			yield break;
		}
		HashSet<uint> seen = new HashSet<uint> { Skin };
		foreach (uint extra in AdditionalSkins)
		{
			if (seen.Add(extra))
			{
				yield return extra;
			}
		}
	}
}
