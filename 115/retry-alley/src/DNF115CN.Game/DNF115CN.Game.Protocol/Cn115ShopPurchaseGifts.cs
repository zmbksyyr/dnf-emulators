using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ShopPurchaseGifts(PvfShopPurchaseGiftCatalog catalog, Cn115ShopInventory delivery, SqliteCashShopStore store)
{
	public CashPurchaseGift? Plan(long account, string operation, uint commodity, uint quantity, long now)
	{
		if (!catalog.Commodities.Contains(commodity))
		{
			return null;
		}
		long num = store.PurchaseGiftCount(account, catalog.EventKey);
		IReadOnlyList<CashShopCn115.Bonus> readOnlyList = catalog.ForPurchase(commodity, num, quantity);
		List<MailAttachment> list = new List<MailAttachment>();
		foreach (CashShopCn115.Bonus item in readOnlyList)
		{
			CashShopDelivery[] newItems = (delivery.Plan(Array.Empty<InventoryItemRecord>(), new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((item.Item, item.Quantity))) ?? throw new InvalidDataException("Purchase gift exceeds item delivery capacity")).NewItems;
			foreach (CashShopDelivery cashShopDelivery in newItems)
			{
				list.Add(new MailAttachment(cashShopDelivery.Item, ((object)delivery.Stackable(cashShopDelivery.Item) == null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6)), cashShopDelivery.State, cashShopDelivery.Sockets, cashShopDelivery.Auxiliary));
			}
		}
		Guid request = new Guid(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { account, operation, catalog.EventKey })).AsSpan(0, 16));
		return new CashPurchaseGift(catalog.EventKey, num, quantity, (list.Count == 0) ? null : new PurchaseGiftMail(request, "多买多送", list, checked(now + 2592000)));
	}
}
