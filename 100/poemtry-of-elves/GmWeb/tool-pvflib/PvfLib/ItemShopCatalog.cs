using System;

using System.Collections.Generic;

using System.Linq;

using System.Runtime.CompilerServices;



namespace PvfLib;



public sealed class ItemShopCatalog

{

	private Dictionary<int, ItemShopCatalogEntry> _shopIdIndex;



	private Dictionary<int, List<ItemShopCatalogEntry>> _npcIdIndex;



	public ItemShopListFile ListFile

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public List<ItemShopCatalogEntry> Entries { get; } = new List<ItemShopCatalogEntry>();



	public static ItemShopCatalog Load(PvfArchive archive, string listPath = "itemshop/itemshop.lst")

	{

		if (archive == null)

		{

			throw new ArgumentNullException("archive");

		}

		ItemShopListFile itemShopListFile = ItemShopListFile.Parse(archive.GetFileContent(listPath));

		ItemShopCatalog itemShopCatalog = new ItemShopCatalog

		{

			ListFile = itemShopListFile

		};

		foreach (ItemShopListEntry entry in itemShopListFile.Entries)

		{

			string text = A(archive, entry);

			itemShopCatalog.Entries.Add(new ItemShopCatalogEntry

			{

				ShopId = entry.ShopId,

				FilePath = entry.FilePath,

				ArchivePath = text,

				Shop = ItemShopFile.Parse(archive.GetFileContent(text))

			});

		}

		return itemShopCatalog;

	}



	public static ItemShopCatalog Parse(string itemShopListContent, Func<string, string> readText)

	{

		if (readText == null)

		{

			throw new ArgumentNullException("readText");

		}

		ItemShopListFile itemShopListFile = ItemShopListFile.Parse(itemShopListContent);

		ItemShopCatalog itemShopCatalog = new ItemShopCatalog

		{

			ListFile = itemShopListFile

		};

		foreach (ItemShopListEntry entry in itemShopListFile.Entries)

		{

			string content = readText(entry.ArchivePath);

			itemShopCatalog.Entries.Add(new ItemShopCatalogEntry

			{

				ShopId = entry.ShopId,

				FilePath = entry.FilePath,

				ArchivePath = entry.ArchivePath,

				Shop = ItemShopFile.Parse(content)

			});

		}

		return itemShopCatalog;

	}



	public ItemShopCatalogEntry GetByShopId(int shopId)

	{

		if (!A().TryGetValue(shopId, out var value))

		{

			return null;

		}

		return value;

	}



	public List<int> GetShopIdsByNpcId(int npcId)

	{

		if (!a().TryGetValue(npcId, out var value))

		{

			return new List<int>();

		}

		return value.Select((ItemShopCatalogEntry P_0) => P_0.ShopId).ToList();

	}



	public int GetShopIdByNpcId(int npcId, int defaultValue = -1)

	{

		List<int> shopIdsByNpcId = GetShopIdsByNpcId(npcId);

		if (shopIdsByNpcId.Count <= 0)

		{

			return defaultValue;

		}

		return shopIdsByNpcId[0];

	}



	public int GetNpcIdByShopId(int shopId, int defaultValue = -1)

	{

		return GetByShopId(shopId)?.NpcId ?? defaultValue;

	}



	public List<List<int>> GetItemListsByShopId(int shopId)

	{

		ItemShopCatalogEntry byShopId = GetByShopId(shopId);

		if (byShopId == null || byShopId.Shop == null)

		{

			return new List<List<int>>();

		}

		return byShopId.Shop.GetItemLists();

	}



	public List<int> GetItemIdsByShopId(int shopId, bool distinct = false)

	{

		ItemShopCatalogEntry byShopId = GetByShopId(shopId);

		if (byShopId == null || byShopId.Shop == null)

		{

			return new List<int>();

		}

		return byShopId.Shop.GetItemIds(distinct);

	}



	private Dictionary<int, ItemShopCatalogEntry> A()

	{

		if (_shopIdIndex == null)

		{

			_shopIdIndex = new Dictionary<int, ItemShopCatalogEntry>(Entries.Count);

			for (int i = 0; i < Entries.Count; i++)

			{

				ItemShopCatalogEntry itemShopCatalogEntry = Entries[i];

				if (!_shopIdIndex.ContainsKey(itemShopCatalogEntry.ShopId))

				{

					_shopIdIndex[itemShopCatalogEntry.ShopId] = itemShopCatalogEntry;

				}

			}

		}

		return _shopIdIndex;

	}



	private Dictionary<int, List<ItemShopCatalogEntry>> a()

	{

		if (_npcIdIndex == null)

		{

			_npcIdIndex = new Dictionary<int, List<ItemShopCatalogEntry>>();

			for (int i = 0; i < Entries.Count; i++)

			{

				ItemShopCatalogEntry itemShopCatalogEntry = Entries[i];

				if (itemShopCatalogEntry.NpcId >= 0)

				{

					if (!_npcIdIndex.TryGetValue(itemShopCatalogEntry.NpcId, out var value))

					{

						value = new List<ItemShopCatalogEntry>();

						_npcIdIndex[itemShopCatalogEntry.NpcId] = value;

					}

					value.Add(itemShopCatalogEntry);

				}

			}

		}

		return _npcIdIndex;

	}



	private static string A(PvfArchive P_0, ItemShopListEntry P_1)

	{

		string archivePath = P_1.ArchivePath;

		if (P_0.FindFileIndex(archivePath) >= 0)

		{

			return archivePath;

		}

		string name = A(archivePath);

		string[] array = new string[2]

		{

			"itemshop/(r)" + name,

			"itemshop/(f)" + name

		};

		foreach (string text in array)

		{

			if (P_0.FindFileIndex(text) >= 0)

			{

				return text;

			}

		}

		List<string> list = (from text2 in P_0.Files.Select(A)

			where text2.StartsWith("itemshop/", StringComparison.OrdinalIgnoreCase) && A(text2).EndsWith(name, StringComparison.OrdinalIgnoreCase)

			orderby (text2.IndexOf("/(r)", StringComparison.OrdinalIgnoreCase) < 0) ? ((text2.IndexOf("/(f)", StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 2) : 0

			select text2).ThenBy((string result) => result, StringComparer.OrdinalIgnoreCase).ToList();

		if (list.Count <= 0)

		{

			return archivePath;

		}

		return list[0];

	}



	private static string A(PvfFileData P_0)

	{

		if (string.IsNullOrEmpty(P_0.Path))

		{

			return P_0.Name ?? string.Empty;

		}

		if (string.IsNullOrEmpty(P_0.Name))

		{

			return a(P_0.Path);

		}

		return a(P_0.Path.TrimEnd(new char[2] { '/', '\\' }) + "/" + P_0.Name);

	}



	private static string A(string P_0)

	{

		P_0 = a(P_0);

		int num = P_0.LastIndexOf('/');

		if (num < 0)

		{

			return P_0;

		}

		return P_0.Substring(num + 1);

	}



	private static string a(string P_0)

	{

		return P_0.Replace('\\', '/').TrimStart(new char[2] { '.', '/' });

	}

}

