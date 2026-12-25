using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115NpcShopHandler(ushort opcode, ICharacterStore characters, SqliteInventoryStore store, SqliteCashShopStore cash, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore equipment, PvfNpcShopCatalog catalog, IProtocolLog log, uint sellPermille = 200u) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly ConcurrentDictionary<string, (byte[] Identity, byte[] Response)> replies = new ConcurrentDictionary<string, (byte[], byte[])>();

	public byte Category => 1;

	public ushort OpCode => opcode;

	public Func<GameConnectionState, uint, bool>? NpcAllowed { get; init; }

	public Func<DateTimeOffset, string>? PurchaseDay { get; init; }

	public Func<DateTimeOffset, string>? PurchaseWeek { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 21)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		byte[] array;
		try
		{
			array = Transform(frame.Span.Slice(13), decrypt: true);
		}
		catch (ArgumentException)
		{
			return;
		}
		ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		string key = $"npc:{instance}:{connection.ConnectionId}:{opcode}:{value}";
		try
		{
			if (replies.TryGetValue(key, out (byte[], byte[]) value2))
			{
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value2.Item1))
				{
					throw new InvalidDataException("Repeated sequence with different request");
				}
				await Send(value2.Item2);
				await inventory.SendBagsAsync(connection, character, ct);
				return;
			}
			byte[] array3;
			NpcSellCn115.Request request2;
			List<InventorySale> list;
			uint num3;
			uint num9;
			checked
			{
				JsonElement value3;
				if (opcode == 21)
				{
					NpcBuyCn115.Request request = NpcBuyCn115.Parse(array);
					if (request.Mode != 18 || NpcAllowed != null)
					{
						Func<GameConnectionState, uint, bool>? npcAllowed = NpcAllowed;
						if (npcAllowed == null || npcAllowed(connection, request.Npc))
						{
							PvfNpcShopCatalog.Offer offer = catalog.PurchaseOffer(request.Shop, request.Npc, request.Item, request.Row, request.Mode) ?? throw new InvalidDataException("Item not offered on this NPC/shop row");
							PvfContentRecord equip = equipment.FindEquipment(request.Item);
							PvfContentRecord pvfContentRecord = equip ?? delivery.Stackable(request.Item) ?? throw new InvalidDataException("Missing item rules");
							uint num = (((object)equip != null) ? 1u : (request.Value * offer.Amount));
							if ((object)equip != null && offer.Amount != 1)
							{
								throw new InvalidDataException("Unsupported equipment offer quantity");
							}
							Dictionary<uint, uint> dictionary = offer.Materials?.ToDictionary((KeyValuePair<uint, uint> p) => p.Key, (KeyValuePair<uint, uint> p) => p.Value * (((object)equip != null) ? 1 : request.Value));
							if (num > 9999)
							{
								throw new InvalidDataException("Excessive purchase count");
							}
							IReadOnlyDictionary<uint, uint> readOnlyDictionary2;
							if (dictionary == null && !pvfContentRecord.Sections.TryGetProperty("[need material]", out value3))
							{
								IReadOnlyDictionary<uint, uint> readOnlyDictionary = new Dictionary<uint, uint>();
								readOnlyDictionary2 = readOnlyDictionary;
							}
							else
							{
								readOnlyDictionary2 = inventory.SharedMaterials(character);
							}
							IReadOnlyDictionary<uint, uint> balances = readOnlyDictionary2;
							DateTimeOffset utcNow = Clock.GetUtcNow();
							Cn115NpcPurchase.Payment payment = Cn115NpcPurchase.Plan(pvfContentRecord, num, inventory.MaterialItems(character), balances, delivery, inventory.ItemsNeverExpire, PurchaseDay?.Invoke(utcNow), dictionary, PurchaseWeek?.Invoke(utcNow));
							uint gold = payment.Gold;
							Cn115StackGrantPlanner.Plan plan = delivery.Plan(payment.Remaining, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((request.Item, num))) ?? throw new InvalidDataException("Inventory full");
							if (unchecked(plan.NewItems.Length + plan.Updates.Length) != 1)
							{
								throw new InvalidDataException("Purchase exceeds one inventory stack");
							}
							byte[] array2 = ((plan.NewItems.Length == 1) ? plan.NewItems[0].State.ToArray() : plan.Updates[0].After.ToArray());
							ItemAddress itemAddress = ((plan.NewItems.Length == 1) ? plan.NewItems[0].Address : plan.Updates[0].Before.Address);
							BinaryPrimitives.WriteInt16LittleEndian(array2, itemAddress.Slot);
							uint num2 = (uint)store.Gold(valueOrDefault, valueOrDefault2);
							if (gold > num2)
							{
								throw new InvalidDataException("Insufficient gold");
							}
							array3 = NpcBuyCn115.Success(num2 - gold, array2, (request.Mode == 18) ? request.Npc : 0u, (request.Mode == 18) ? request.Item : 0u);
							CashShopResult cashShopResult = cash.Purchase(valueOrDefault, valueOrDefault2, key, request.Item, 0, plan.NewItems, gold, plan.Updates, array, materials: payment.Materials, limit: payment.Limit, premiums: null, nowSeconds: 0L);
							if (cashShopResult.Status != CashShopStatus.Applied)
							{
								throw new InvalidDataException($"Purchase transaction {cashShopResult.Status}");
							}
							if (SqliteAccountCommonItemStore.IsAccountSpace(itemAddress.Space))
							{
								InventoryItemRecord inventoryItemRecord = cashShopResult.CommonDeliveries.Single();
								array2 = inventoryItemRecord.State;
								itemAddress = inventoryItemRecord.Address;
								array3 = NpcBuyCn115.Success(num2 - gold, array2);
							}
							log.Write(ProtocolLogLevel.Info, "NPC", $"Bought shop={request.Shop} item={request.Item} count={num} gold={gold} materialStacks={payment.Materials?.Items.Count ?? 0} sharedMaterials={payment.Materials?.Shared.Count ?? 0} slot={itemAddress.Slot}", connection.ConnectionId);
							goto IL_0dee;
						}
					}
					throw new InvalidDataException("NPC shop is unavailable in this encounter");
				}
				request2 = NpcSellCn115.Parse(array);
				Func<GameConnectionState, uint, bool>? npcAllowed2 = NpcAllowed;
				if (npcAllowed2 != null && !npcAllowed2(connection, request2.Npc))
				{
					throw new InvalidDataException("NPC shop is unavailable in this encounter");
				}
				IReadOnlyList<InventoryItemRecord> source = inventory.Items(character);
				list = new List<InventorySale>();
				List<NpcSellCn115.Row> list2 = new List<NpcSellCn115.Row>();
				num3 = 0u;
				NpcSellCn115.Row[] rows = request2.Rows;
				foreach (NpcSellCn115.Row row in rows)
				{
					if (row.Space != 0 || row.Slot < 3)
					{
						throw new InvalidDataException("Only ordinary bag items can be sold");
					}
					InventoryItemRecord inventoryItemRecord2;
					uint num5;
					uint num7;
					byte[] array4;
					unchecked
					{
						inventoryItemRecord2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(row.Space, (short)row.Slot)) ?? throw new InvalidDataException("Sale slot is empty");
						log.Write(ProtocolLogLevel.Info, "NPC", $"Sale requested npc={request2.Npc} shop={request2.Shop} slot={row.Slot} item={inventoryItemRecord2.Item} count={row.Count}", connection.ConnectionId);
						inventory.TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, "restrict sell");
						PvfContentRecord pvfContentRecord2 = equipment.FindEquipment(inventoryItemRecord2.Item);
						PvfContentRecord pvfContentRecord3 = pvfContentRecord2 ?? delivery.Stackable(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Missing sale rules");
						if (SqliteAccountMaterialStore.Contains(inventoryItemRecord2.Item) || (row.Slot < 9 && ((object)pvfContentRecord2 != null || PvfStackableInventoryRules.Read(pvfContentRecord3).Type != "[waste]")))
						{
							throw new InvalidDataException("Sale source is not an ordinary bag item or quick-slot consumable");
						}
						if (pvfContentRecord3.Sections.TryGetProperty("[not sell]", out value3) || pvfContentRecord3.Sections.TryGetProperty("[cannot sell]", out value3))
						{
							throw new InvalidDataException("Item cannot be sold");
						}
						num5 = PvfNpcShopCatalog.FindSaleValue(pvfContentRecord3) ?? throw new InvalidDataException($"Missing root sale value/stackable price for item={inventoryItemRecord2.Item} slot={row.Slot}");
						uint num6 = (((object)pvfContentRecord2 != null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(6)));
						if (row.Count > num6)
						{
							throw new InvalidDataException("Sale quantity exceeds owned quantity");
						}
						num7 = num6 - row.Count;
						array4 = null;
						if (num7 != 0)
						{
							array4 = inventoryItemRecord2.State.ToArray();
							BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(6), num7);
						}
						if (sellPermille > 1000)
						{
							throw new InvalidDataException("Invalid configured sale ratio");
						}
					}
					uint num8 = ((!PvfBoostUpTrainingItemRestrictions.ZeroPrice(inventoryItemRecord2.State)) ? ((uint)unchecked(checked(unchecked((ulong)num5) * unchecked((ulong)sellPermille)) / 1000)) : 0u);
					num3 += num8 * row.Count;
					list.Add(new InventorySale(inventoryItemRecord2, array4));
					list2.Add(row with
					{
						Count = num7
					});
				}
				num9 = (uint)store.Gold(valueOrDefault, valueOrDefault2);
				array3 = NpcSellCn115.Success(num9 + num3, list2);
				if ((object)store.SellOnce(valueOrDefault, valueOrDefault2, key, array, list, num9, num3, array3) == null)
				{
					throw new InvalidDataException("Sale conflicted with current inventory");
				}
			}
			log.Write(ProtocolLogLevel.Info, "NPC", $"Sold npc={request2.Npc} shop={request2.Shop} rows={list.Count} proceeds={num3} gold={num9 + num3}", connection.ConnectionId);
			goto IL_0dee;
			IL_0dee:
			replies[key] = (array, array3);
			if (replies.Count > 4096)
			{
				foreach (string item in replies.Keys.Where((string k) => k != key).Take(1024))
				{
					replies.TryRemove(item, out (byte[], byte[]) _);
				}
			}
			await Send(array3);
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "NPC", $"Rejected op={opcode}: {ex2.Message}", connection.ConnectionId);
			await Send(new byte[8] { 0, 17, 0, 0, 0, 0, 0, 0 });
		}
		await inventory.SendBagsAsync(connection, character, ct);
		Task Send(byte[] response)
		{
			return connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Transform(response, decrypt: false)), "CN115 NPC transaction result", ct);
		}
		byte[] Transform(ReadOnlySpan<byte> body, bool decrypt)
		{
			return Cn115PacketCipher.Transform(keys, opcode, body, !decrypt);
		}
	}
}
