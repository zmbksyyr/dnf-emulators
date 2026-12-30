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
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly TimeProvider clock = time ?? TimeProvider.System;

    // [SERVER_POLICY] These ordinary scrolls name one equipment instance, not a
    // quantity in core[6..10]. The request does not select between duplicate copies.
    private InventoryItemRecord? EquipmentCost(PvfContentRecord source, PvfCompoundItemRules.Rule formula,
        CompoundItemCn115.Request request, IReadOnlyList<InventoryItemRecord> items)
    {
        (uint input, uint output, string kind) = source.Id switch
        {
            10155565 => (440343u, 100344410u, "[support]"),
            10155566 => (450114u, 100352741u, "[magic stone]"),
            10155569 => (440343u, 100344408u, "[support]"),
            10155570 => (450114u, 100352739u, "[magic stone]"),
            10155573 => (440343u, 100344409u, "[support]"),
            10155574 => (450114u, 100352740u, "[magic stone]"),
            10155603 => (440343u, 100344422u, "[support]"),
            10155604 => (450114u, 100352753u, "[magic stone]"),
            10155607 => (440343u, 100344423u, "[support]"),
            10155608 => (450114u, 100352754u, "[magic stone]"),
            10155611 => (440343u, 100344424u, "[support]"),
            10155612 => (450114u, 100352755u, "[magic stone]"),
            8065 => (26530u, 26531u, "[title name]"),
            8066 => (26532u, 26533u, "[title name]"),
            8067 => (26534u, 26535u, "[title name]"),
            8207 => (57561u, 57562u, "[waist avatar]"),
            8208 => (57563u, 57564u, "[waist avatar]"),
            _ => (0u, 0u, "")
        };
        if (input == 0) return null;
        if (request.Count != 1 || request.Context != 0 || request.Option != 0 || formula.Outputs.Length != 1 ||
            formula.Outputs[0] != (output, 1u) || formula.Materials.Length == 0 || formula.Materials[0] != (input, 1u) ||
            formula.Materials.Skip(1).Any(m => m.Item == input || inventory.Rule(m.Item) != null) ||
            inventory.Rule(input)?.Type != kind || inventory.Rule(output)?.Type != kind ||
            delivery.Stackable(input) != null || delivery.Stackable(output) != null)
            throw new InvalidDataException("Equipment recipe does not match the scoped conversion");
        var category = PvfCompoundItemRules.Values(source, "[item category]");
        bool secondary = kind is "[support]" or "[magic stone]";
        if (secondary ? category.Length != 1 || category[0].ValueKind != JsonValueKind.String ||
                category[0].GetString() != "use 2nd upgrade table" : category.Length != 0)
            throw new InvalidDataException("Unexpected conversion category");
        var range = delivery.Destination(input);
        var matches = items.Where(r => r.Item == input && r.Address.Space == range.Space).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("Exactly one unequipped input is required");
        var row = matches[0];
        if (row.Address.Slot < range.First || row.Address.Slot > range.Last || row.State.Length != 212 ||
            row.AvatarSuffix != 0 || row.Sockets.Length != 0 || row.Auxiliary.Length != 0 || row.Fusion is { Length: > 0 } ||
            inventory.TrainingRestrictions?.Restricts(row, "restrict compound") == true ||
            delivery.Destination(output).Space != range.Space || range.Space != (kind == "[waist avatar]" ? 1 : 0))
            throw new InvalidDataException("Protected or misplaced equipment input");
        // An ordinary roll or the selected avatar option is carried over. Do not
        // reinterpret enhancement, socket, rental, locking or fusion data as a roll.
        byte[] plain = range.Space == 1
            ? inventory.NewAvatarState(input, row.State[11])
            : inventory.NewItemState(input, BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)));
        if (!row.State.AsSpan(2).SequenceEqual(plain.AsSpan(2)))
            throw new InvalidDataException("Only an unmodified plain input may be converted");
        return row;
    }


	public byte Category => 1;

	public ushort OpCode => 25;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (frame.Length != 29 || frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
		{
			return;
		}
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
		var selection = Cn115TitleSync.CaptureSelection(c);
		string? operationToken = c.Session.Token;
		CancellationToken requestCancellation = ct;
		using var operationLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, c.Disconnected);
		ct = operationLifetime.Token;
		bool Current() => !ct.IsCancellationRequested
			&& c.Session.State == SessionState.CharacterSelected
			&& Cn115TitleSync.IsCurrentSelection(c, valueOrDefault, valueOrDefault2, selection)
			&& ReferenceEquals(c.Session.Token, operationToken)
			&& ReferenceEquals(c.Cn115KeyMaterial, keys);
		void BeforeCommit()
		{
			ct.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Recipe selection changed inside transaction");
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || !Current())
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
				long sequence = GameDispatcher.ObserveRequestSequence(c, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
				string key = $"compound:{instance}:{c.ConnectionId}:{selection.Epoch}:{sequence}";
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
					PvfCompoundItemRules.Rule rule = PvfCompoundItemRules.Read(source);
					JsonElement[] array2 = PvfCompoundItemRules.Values(source, "[action usable place]");
					if (array2.Length != 0 && !array2.Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "[village]"))
					{
						throw new InvalidDataException("Recipe cannot be used in town");
					}
					if (!Usable(inventoryItemRecord) || characterRecord.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(characterRecord))))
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
					InventoryItemRecord? gear = EquipmentCost(source, rule, request, readOnlyList);
                    (uint, uint)[] required = (from m in source2.Where(((uint Item, uint Count) m) => m.Item != 0 && m.Item != gear?.Item && !SqliteAccountMaterialStore.Contains(m.Item)).Append((inventoryItemRecord.Item, 1u))
						group m by m.Item into g
						select (Key: g.Key, (uint)g.Sum(((uint Item, uint) m) => m.Item2))).ToArray();
					Func<InventoryItemRecord, bool> canConsume = Usable;
					Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList, inventoryItemRecord, required, null, canConsume);
					(uint, uint)[] array4 = rule.Outputs.Select(((uint Item, uint Count) r) => (Item: r.Item, r.Count * request.Count)).ToArray();
					if (array4.Any(((uint Item, uint) r) => delivery.Destination(r.Item).Space != (gear?.Address.Space ?? 0) || r.Item <= 2))
					{
						throw new InvalidDataException("Unsupported recipe output category");
					}
					var available = cn115ItemExchange.AfterCosts();
                    if (gear != null) available = available.Where(r => r.Instance != gear.Instance || r.Address.Space != gear.Address.Space).ToArray();
                    var avatarOptions = gear?.Address.Space == 1 ? new Dictionary<uint, byte> { [array4[0].Item1] = gear.State[11] } : null;
                    uint? quality = gear?.Address.Space == 0 ? BinaryPrimitives.ReadUInt32LittleEndian(gear.State.AsSpan(6)) : null;
                    Cn115StackGrantPlanner.Plan plan = delivery.Plan(available, array4, avatarOptions, equipmentQuality: quality)
                        ?? throw new InvalidDataException("Recipe output inventory is full");
                    if (gear != null && (plan.Updates.Length != 0 || plan.NewItems.Length != 1 || plan.NewItems[0].Item != array4[0].Item1 ||
                        plan.NewItems[0].Address.Space != gear.Address.Space))
                        throw new InvalidDataException("Equipment output must be one fresh instance");
					(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple = cn115ItemExchange.Resolve(inventoryItemRecord, plan);
					byte[][] array5 = plan.NewItems.Select((CashShopDelivery i) => (Address: i.Address, State: i.State)).Concat<(ItemAddress, byte[])>(plan.Updates.Select((InventoryStackUpdate i) => (Address: i.Before.Address, After: i.After))).Select<(ItemAddress, byte[]), byte[]>(delegate((ItemAddress Address, byte[]) i)
					{
						byte[] array8 = i.Item2.ToArray();
						BinaryPrimitives.WriteInt16LittleEndian(array8, i.Address.Slot);
						return array8;
					})
						.ToArray();
					response = CompoundItemCn115.Success(array5);
					EquipmentReplacement[] array6 = tuple.Item2.Select((InventoryConsumption m) => new EquipmentReplacement(m.Before, m.Remaining)).Concat(tuple.Item3.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After))).ToArray();
					if (gear != null) array6 = array6.Append(new EquipmentReplacement(gear, null)).ToArray();
                    SqliteInventoryStore sqliteInventoryStore = store;
					byte[]? remaining = tuple.Item1.Remaining;
					EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
					byte[] response2 = response;
					IReadOnlyList<CashShopDelivery> newItems = plan.NewItems;
					IReadOnlyList<EquipmentReplacement> replacements = array6;
					ct.ThrowIfCancellationRequested();
					if (!Current()) return;
					response = sqliteInventoryStore.EnhanceOnce(valueOrDefault, valueOrDefault2, key, array, inventoryItemRecord, remaining, materials, num2, num, array3, response2, null, null, newItems, replacements, ensureCurrentSelection: BeforeCommit)?.Response ?? throw new InvalidDataException("Recipe inventory changed");
					log.Write(ProtocolLogLevel.Info, "COMPOUND", $"Created recipe={inventoryItemRecord.Item} count={request.Count} outputRows={array5.Length}; atomic", c.ConnectionId);
				}
			}
			catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
			{
				return;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "COMPOUND", "Recipe not consumed: " + ex.Message, c.ConnectionId);
				response = CompoundItemCn115.Failure(19);
			}
		}
		if (!Current()) return;
		try
		{
			await inventory.SendBagsAsync(c, characterRecord, ct, Current);
			if (!Current()) return;
			byte[] array7 = new byte[(response.Length + 7) / 8 * 8];
			response.CopyTo(array7, 0);
			byte[] packet = GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array7, encrypt: true));
			if (c.Sink is IGuardedPacketSink guarded)
			{
				await guarded.SendGuardedAsync(packet, "CN115 blueprint result", Current, ct).ConfigureAwait(false);
			}
			else
			{
				await c.Sink.SendAsync(packet, "CN115 blueprint result", ct).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
		{
			// Keep the committed receipt; only the old selection's projection is cancelled.
		}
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
