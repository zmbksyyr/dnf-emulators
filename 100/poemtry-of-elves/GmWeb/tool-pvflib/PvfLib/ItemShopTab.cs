using System.Collections.Generic;

namespace PvfLib;

public sealed class ItemShopTab
{
	public string Name { get; set; }

	public List<int> ItemIds { get; } = new List<int>();
}
