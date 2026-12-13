using System.Collections.Generic;

namespace PvfLib;

public sealed class CollectBoxEntry
{
	public int Index { get; set; } = -1;

	public string BaseExpirationDate { get; set; }

	public string MaxExpirationDate { get; set; }

	public List<int> ExtendItemIds { get; } = new List<int>();

	public int SlotCount { get; set; }

	public int SlotsPerRow { get; set; }

	public List<CollectBoxItemSlot> Slots { get; } = new List<CollectBoxItemSlot>();
}
