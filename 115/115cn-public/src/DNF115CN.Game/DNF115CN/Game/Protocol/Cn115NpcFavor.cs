using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115NpcFavor(SqliteInventoryStore inventory, SqliteNpcFavorStore store, Cn115ShopInventory delivery, PvfNpcFavorCatalog catalog, Cn115BootstrapOptions options, TimeProvider? time = null, Func<int, int, int>? random = null)
{
	public InventoryUseResult Execute(CharacterRecord character, string key, byte[] identity)
	{
		NpcFavorCn115.Request request = NpcFavorCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = inventory.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		PvfNpcFavorCatalog.Npc npc = (request.Operation == 1 ? catalog.Find(request.Npc) : catalog.GiftRecipient(request.Npc)) ?? throw new InvalidDataException("NPC has no current favor rules");
		if (character.Level < catalog.MinimumLevel)
		{
			throw new InvalidDataException("Character below NPC favor level");
		}
		NpcFavorRecord npcFavorRecord = store.List(character.AccountId, character.Id).SingleOrDefault((NpcFavorRecord n) => n.Npc == npc.Id);
		DateTimeOffset dateTimeOffset = (time ?? TimeProvider.System).GetUtcNow().ToOffset(TimeSpan.FromHours(8));
		int num = dateTimeOffset.Year * 10000 + dateTimeOffset.Month * 100 + dateTimeOffset.Day;
		if ((object)npcFavorRecord != null && npcFavorRecord.GiftDay > num)
		{
			throw new InvalidDataException("Favor gift clock moved backwards");
		}
		uint num2 = npcFavorRecord?.Point ?? 0;
		byte[] array = npcFavorRecord?.Colors.ToArray() ?? new byte[4];
		byte b = (byte)(((object)npcFavorRecord != null && npcFavorRecord.GiftDay == num) ? npcFavorRecord.DailyCount : 0);
		Dictionary<uint, long> costs = new Dictionary<uint, long>();
		ItemAddress? itemAddress = null;
		IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.List(character.AccountId, character.Id);
		byte[] array2;
		if (request.Operation == 1)
		{
			if (num2 < npc.Maximum || request.Colors.Any((NpcFavorCn115.Color c) => !catalog.Colors.Contains(c.Value)))
			{
				throw new InvalidDataException("NPC dye not unlocked or palette entry absent");
			}
			NpcFavorCn115.Color[] colors = request.Colors;
			foreach (NpcFavorCn115.Color color in colors)
			{
				if (color.Slot == 4)
				{
					Array.Clear(array);
				}
				else
				{
					array[color.Slot] = color.Value;
				}
			}
			array2 = NpcFavorCn115.DyeResult(request);
		}
		else
		{
			uint num5;
			if (request.Operation == 0 && request.Space == 36)
			{
				int num4 = request.Slot - 363;
				if (num4 < 0 || num4 >= SqliteAccountMaterialStore.ItemIds.Count)
				{
					throw new InvalidDataException("Invalid shared gift slot");
				}
				num5 = SqliteAccountMaterialStore.ItemIds[num4];
			}
			else
			{
				if (request.Operation != 2 || request.Space != 0)
				{
					throw new InvalidDataException("Invalid favor gift operation/address");
				}
				itemAddress = new ItemAddress(0, request.Slot);
				num5 = (readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.Slot)) ?? throw new InvalidDataException("Gift item is not owned")).Item;
			}
			PvfNpcFavorCatalog.Gift gift = catalog.Quote(npc.Id, num5) ?? throw new InvalidDataException("Gift absent from current NPC table");
			if (b >= catalog.DailyLimit || num2 >= npc.Maximum)
			{
				throw new InvalidDataException("NPC gift quota or favor cap reached");
			}
			int num6 = (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(gift.Minimum, gift.Maximum + 1);
			if (num6 < gift.Minimum || num6 > gift.Maximum)
			{
				throw new InvalidDataException("Invalid favor roll");
			}
			ushort num7 = checked((ushort)Math.Min(num6, npc.Maximum - num2));
			num2 += num7;
			b++;
			costs[num5] = gift.Count;
			array2 = NpcFavorCn115.GiftResult(request.Operation, request.Npc, num7, num2, options.NpcFavorOpaqueByte);
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList3;
		if (itemAddress.HasValue)
		{
			ItemAddress address = itemAddress.GetValueOrDefault();
			IReadOnlyList<InventoryItemRecord> readOnlyList2 = readOnlyList.Where((InventoryItemRecord i) => !costs.ContainsKey(i.Item) || i.Address == address).ToArray();
			readOnlyList3 = readOnlyList2;
		}
		else
		{
			readOnlyList3 = readOnlyList;
		}
		IReadOnlyList<InventoryItemRecord> items = readOnlyList3;
		Cn115EquipmentCosts.Plan plan = new Cn115EquipmentCosts(inventory, delivery, options).Quote(character, items, costs);
		SqliteInventoryStore sqliteInventoryStore = inventory;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint gold = plan.Gold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		byte[] response = array2;
		NpcFavorChange npcFavor = new NpcFavorChange(npcFavorRecord, new NpcFavorRecord(npc.Id, num2, num, b, array, checked((npcFavorRecord?.Revision ?? 0) + 1)));
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, gold, goldCost, shared, response, null, null, null, null, null, null, null, npcFavor) ?? throw new InvalidDataException("Favor state, ownership or gift materials changed before commit");
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		NpcFavorCn115.Entry[] entries = (from row in store.List(character.AccountId, character.Id)
			where catalog.Leaders.Contains(row.Npc)
			select new NpcFavorCn115.Entry(row.Npc, row.Point, options.NpcFavorOpaqueByte, row.Colors.Select((byte value, int index) => new NpcFavorCn115.Color((byte)index, value)).ToArray())).ToArray();
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 733, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 733, NpcFavorCn115.Snapshot(entries), encrypt: true)), "CN115 persisted NPC favor and dye", ct);
	}
}
