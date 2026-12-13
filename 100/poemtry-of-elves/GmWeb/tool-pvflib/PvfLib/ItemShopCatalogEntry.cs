namespace PvfLib;

public sealed class ItemShopCatalogEntry
{
	public int ShopId { get; set; }

	public string FilePath { get; set; }

	public string ArchivePath { get; set; }

	public ItemShopFile Shop { get; set; }

	public int NpcId
	{
		get
		{
			if (Shop == null)
			{
				return -1;
			}
			return Shop.NpcId;
		}
	}
}
