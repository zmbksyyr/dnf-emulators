using System.Collections.Generic;

namespace PvfLib;

public sealed class CompoundAvatarPool
{
	public List<(int ItemId, int Weight)> RarePool { get; } = new List<(int, int)>();

	public List<(int ItemId, int Weight)> UpperPool { get; } = new List<(int, int)>();
}
