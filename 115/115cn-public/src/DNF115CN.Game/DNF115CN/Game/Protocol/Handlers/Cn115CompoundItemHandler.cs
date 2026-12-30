using System;
using System.Buffers.Binary;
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
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115CompoundItemHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, IProtocolLog log, TimeProvider? time = null) : IGameMessageHandler
{
	public Cn110EquipmentRecipes? EquipmentRecipes { get; init; }

	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

	public byte Category => 1;

	public ushort OpCode => 25;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null)
		{
			return;
		}
		byte[] response;
		checked
		{
			try
			{
				if (frame.Length != 29 || !c.QuestTownId.HasValue || c.QuestDungeonMenu || c.QuestAdventure != null || (c.SceneEntrySent && !c.TutorialReturnSent))
				{
					throw new InvalidDataException("Recipe requires an owned town character");
				}
				byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				CompoundItemCn115.Request request = CompoundItemCn115.Parse(array);
				ushort sequenceR360 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key = Cn110EquipmentUtilityWireReplayR360.Compound(valueOrDefault, valueOrDefault2, sequenceR360, array);
				InventoryUseResult inventoryUseResult = store.FindUse(valueOrDefault, valueOrDefault2, key, array);
				if ((object)inventoryUseResult != null)
				{
					response = inventoryUseResult.Response;
				}
				else
				{
					IReadOnlyDictionary<uint, uint> shared = inventory.SharedMaterials(characterRecord);
					IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.MaterialItems(characterRecord);
					InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.Slot)) ?? throw new InvalidDataException("Recipe source is missing");
					PvfContentRecord? source = delivery.Stackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Recipe PVF is missing");
                    if (EquipmentRecipes != null && Cn110EquipmentRecipes.Supports(source))
                    {
                        response = EquipmentRecipes.Use(characterRecord, key, array).Response;
                    }
                    else
                    {
					PvfCompoundItemRules.Rule rule = PvfCompoundItemRules.Read(source,
						item => inventory.Rule(item) == null ? delivery.Stackable(item) : null);
					JsonElement[] array2 = PvfCompoundItemRules.Values(source, "[action usable place]");
					if (array2.Length != 0 && !array2.Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "[village]"))
					{
						throw new InvalidDataException("Recipe cannot be used in town");
					}
					if (!Usable(inventoryItemRecord) || characterRecord.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(characterRecord))))
					{
						throw new InvalidDataException("Recipe is expired or unavailable to this character");
					}
					(uint Item, uint Count)[] source2 = (from m in rule.Materials
						group m by m.Item into g
						select (Item: g.Key, Count: (uint)(g.Sum(((uint Item, uint Count) m) => m.Count) * request.Count))).ToArray();
					uint num = source2.Where(((uint Item, uint Count) m) => m.Item == 0).Aggregate(0u, (uint sum, (uint Item, uint Count) m) => sum + m.Count);
					uint num2 = (uint)store.Gold(valueOrDefault, valueOrDefault2);
					if (num > num2)
					{
						throw new InvalidDataException("Insufficient recipe gold");
					}
					EquipmentSharedConsumption[] array3 = (from m in source2
						where SqliteAccountMaterialStore.Contains(m.Item)
						select new EquipmentSharedConsumption(m.Item, shared.GetValueOrDefault(m.Item), m.Count)).ToArray();
					if (array3.Any((EquipmentSharedConsumption m) => m.Count > m.Expected))
					{
						throw new InvalidDataException("Insufficient shared recipe material");
					}
					(uint, uint)[] required = source2.Where(((uint Item, uint Count) m) => m.Item != 0 && !SqliteAccountMaterialStore.Contains(m.Item)).Append((inventoryItemRecord.Item, request.Count)).GroupBy(((uint Item, uint) m) => m.Item)
						.Select((IGrouping<uint, (uint Item, uint)> g) => (Key: g.Key, (uint)g.Sum(((uint Item, uint) m) => m.Item2)))
						.ToArray();
					Func<InventoryItemRecord, bool> canConsume = Usable;
					Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList, inventoryItemRecord, required, null, canConsume);
					(uint, uint)[] array4 = rule.Outputs.Select(((uint Item, uint Count) r) => (Item: r.Item, r.Count * request.Count)).ToArray();
					if (array4.Any(((uint Item, uint) r) => delivery.Destination(r.Item).Space != 0 || r.Item <= 2))
					{
						throw new InvalidDataException("Unsupported recipe output category");
					}
					Cn115StackGrantPlanner.Plan plan = delivery.Plan(cn115ItemExchange.AfterCosts(), array4, avatarLastSlot: inventory.AvatarLastSlot(characterRecord)) ?? throw new InvalidDataException("Recipe output inventory is full");
					(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple = cn115ItemExchange.Resolve(inventoryItemRecord, plan);
					byte[][] array5 = plan.NewItems.Select((CashShopDelivery i) => (Address: i.Address, State: i.State)).Concat(plan.Updates.Select((InventoryStackUpdate i) => (Address: i.Before.Address, After: i.After))).Select(((ItemAddress Address, byte[]) i) =>
					{
						byte[] array8 = i.Item2.ToArray();
						BinaryPrimitives.WriteInt16LittleEndian(array8, i.Address.Slot);
						return array8;
					})
						.ToArray();
					response = CompoundItemCn115.Success(array5);
					EquipmentReplacement[] array6 = tuple.Item2.Select((InventoryConsumption m) => new EquipmentReplacement(m.Before, m.Remaining)).Concat(tuple.Item3.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After))).ToArray();
					SqliteInventoryStore sqliteInventoryStore = store;
					byte[]? remaining = tuple.Item1.Remaining;
					EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
					byte[] response2 = response;
					IReadOnlyList<CashShopDelivery> newItems = plan.NewItems;
					IReadOnlyList<EquipmentReplacement> replacements = array6;
					response = sqliteInventoryStore.EnhanceOnce(valueOrDefault, valueOrDefault2, key, array, inventoryItemRecord, remaining, materials, num2, num, array3, response2, null, null, newItems, replacements)?.Response ?? throw new InvalidDataException("Recipe inventory changed");
					log.Write(ProtocolLogLevel.Info, "COMPOUND", $"Created recipe={inventoryItemRecord.Item} count={request.Count} outputRows={array5.Length}; atomic", c.ConnectionId);
                    }
				}
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "COMPOUND", "Recipe not consumed: " + ex.Message, c.ConnectionId);
				response = CompoundItemCn115.Failure(19);
			}
			await inventory.SendBagsAsync(c, characterRecord, ct);
            if (EquipmentRecipes != null) await EquipmentRecipes.SendStorageAsync(c, characterRecord, ct);
		}
		byte[] array7 = new byte[(response.Length + 7) / 8 * 8];
		response.CopyTo(array7, 0);
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array7, encrypt: true)), "CN115 blueprint result", ct);
		bool Usable(InventoryItemRecord item)
		{
			PvfBoostUpTrainingItemRestrictions? trainingRestrictions = inventory.TrainingRestrictions;
			if (trainingRestrictions == null || !trainingRestrictions.Restricts(item, "restrict compound"))
			{
				PvfContentRecord pvfContentRecord = delivery.Stackable(item.Item);
				if ((object)pvfContentRecord != null && ((item.Address.Space == 0 && Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(pvfContentRecord), item.Address.Slot, options)) || (SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) && Cn115MaterialInventory.CanConsume(item, PvfStackableInventoryRules.Read(pvfContentRecord)))))
				{
					return !Cn115ItemExpiration.IsExpired(item.State, PvfStackableInventoryRules.Read(pvfContentRecord).ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire);
				}
			}
			return false;
		}
	}
}
