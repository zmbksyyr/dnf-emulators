using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class ItemShopListFile
{
	private Dictionary<int, ItemShopListEntry> _shopIdIndex;

	public List<ItemShopListEntry> Entries { get; } = new List<ItemShopListEntry>();

	public static ItemShopListFile Parse(string content)
	{
		ItemShopListFile itemShopListFile = new ItemShopListFile();
		foreach (LstEntry entry in LstFile.Parse(content).Entries)
		{
			itemShopListFile.Entries.Add(new ItemShopListEntry
			{
				ShopId = entry.Id,
				FilePath = entry.FilePath
			});
		}
		return itemShopListFile;
	}

	public ItemShopListEntry GetByShopId(int shopId)
	{
		if (!A().TryGetValue(shopId, out var value))
		{
			return null;
		}
		return value;
	}

	public ItemShopListEntry GetByPath(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return null;
		}
		string b = A(path);
		for (int i = 0; i < Entries.Count; i++)
		{
			if (string.Equals(A(Entries[i].FilePath), b, StringComparison.OrdinalIgnoreCase) || string.Equals(A(Entries[i].ArchivePath), b, StringComparison.OrdinalIgnoreCase))
			{
				return Entries[i];
			}
		}
		return null;
	}

	private Dictionary<int, ItemShopListEntry> A()
	{
		if (_shopIdIndex == null)
		{
			_shopIdIndex = new Dictionary<int, ItemShopListEntry>(Entries.Count);
			for (int i = 0; i < Entries.Count; i++)
			{
				ItemShopListEntry itemShopListEntry = Entries[i];
				if (!_shopIdIndex.ContainsKey(itemShopListEntry.ShopId))
				{
					_shopIdIndex[itemShopListEntry.ShopId] = itemShopListEntry;
				}
			}
		}
		return _shopIdIndex;
	}

	private static string A(string P_0)
	{
		return P_0.Replace('\\', '/').TrimStart(new char[2] { '.', '/' });
	}
}
