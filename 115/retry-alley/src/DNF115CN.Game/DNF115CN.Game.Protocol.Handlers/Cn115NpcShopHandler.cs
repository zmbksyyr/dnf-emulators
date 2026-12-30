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

	public Func<bool>? MiracleShopEnabled { get; init; }

	public Func<GameConnectionState, int?>? ChannelType { get; init; }

	public Func<DateTimeOffset, string>? PurchaseDay { get; init; }

	public Func<DateTimeOffset, string>? PurchaseWeek { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }

    private sealed class RolePurchaseClock(Func<DateTimeOffset> utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow();
    }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        try { await HandleCurrentAsync(connection, frame, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { log.Write(ProtocolLogLevel.Info, "NPC", "Selection superseded; any committed transaction retained", connection.ConnectionId); }
    }

    private async Task HandleCurrentAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
        ct.ThrowIfCancellationRequested();
		if (frame.Length < 21 || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != OpCode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3, 4)) != frame.Length
            || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		// [T3] 恢复 8B 对齐守卫：商店族 body 必须 8B 对齐；
		// 仅卖出(op=22)允许 20B（9B 头 + 1B 行数 + 11B 行，正好 20B）。
		int bodyLength = frame.Length - 13;
		if (bodyLength < 0 || (bodyLength % 8 != 0 && !(OpCode == 22 && bodyLength == 20)))
		{
			log.Write(ProtocolLogLevel.Warn, "NPC", $"Rejected op={OpCode} body={bodyLength} 未按 8B 对齐", connection.ConnectionId);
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
        var selection = Cn115TitleSync.CaptureSelection(connection);
        string? operationToken = connection.Session.Token;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        ct = lifetime.Token;
        bool Current() => !ct.IsCancellationRequested
            && connection.Session.State == SessionState.CharacterSelected
            && connection.Session.AccountId == valueOrDefault && connection.Session.SelectedCharacterId == valueOrDefault2
            && Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, selection)
            && ReferenceEquals(connection.Session.Token, operationToken)
            && ReferenceEquals(connection.Cn115KeyMaterial, keys);
        void EnsureCurrent() { ct.ThrowIfCancellationRequested(); if (!Current()) throw new OperationCanceledException("NPC selection superseded"); }
        EnsureCurrent();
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
		string key = $"npc:{instance}:{connection.ConnectionId}:{valueOrDefault}:{valueOrDefault2}:{opcode}:{value}";
        bool committed = false;
		try
		{
			if (replies.TryGetValue(key, out (byte[], byte[]) value2))
			{
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value2.Item1))
				{
					throw new InvalidDataException("Repeated sequence with different request");
				}
				committed = true;
                TitleGrantReportCn115 replayTitles = ReconcilePurchasedTitles();
                await Send(value2.Item2);
                if (!Current()) return;
				await inventory.SendBagsAsync(connection, character, ct, Current);
                if (Current() && opcode == 21)
                    await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(
                        connection, valueOrDefault, valueOrDefault2, replayTitles, log, ct, selection, Current);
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
					void EnsureShopOpen()
					{
						if (request.Shop == PvfGameContent.MiracleNoteShopId && MiracleShopEnabled?.Invoke() != true)
							throw new InvalidDataException("Miracle exploration shop is not active");
					}
					EnsureShopOpen();
					if (request.Mode != 18 || NpcAllowed != null)
					{
						Func<GameConnectionState, uint, bool>? npcAllowed = NpcAllowed;
						if (npcAllowed == null || npcAllowed(connection, request.Npc))
						{
							PvfNpcShopCatalog.Offer offer = catalog.PurchaseOffer(request.Shop, request.Npc, request.Item, request.Row, request.Mode, ChannelType?.Invoke(connection));
							if (offer == null)
							{
								log.Write(ProtocolLogLevel.Warn, "NPC", $"Buy offer miss shop={request.Shop} npc={request.Npc} item={request.Item} row={request.Row} mode={request.Mode} value={request.Value} catalogPair={catalog.Offers(request.Shop, request.Npc, request.Item)}", connection.ConnectionId);
								throw new InvalidDataException("Item not offered on this NPC/shop row");
							}
							byte requiredExpertJobLevel = catalog.RequiredExpertJobLevel(request.Shop, request.Npc);
							if (requiredExpertJobLevel != 0)
							{
								CharacterExpertJobRecord? expert = characters.FindExpertJob(valueOrDefault, valueOrDefault2);
								if (expert == null || expert.Level < requiredExpertJobLevel)
								{
									throw new InvalidDataException("NPC expert shop requires an unlocked expert job at the PVF minimum level");
								}
							}
							PvfContentRecord equip = equipment.FindEquipment(request.Item);
							PvfContentRecord pvfContentRecord = equip ?? delivery.Stackable(request.Item) ?? throw new InvalidDataException("Missing item rules");
							uint minimumPurchaseLevel = PvfNpcShopCatalog.Scalar(pvfContentRecord, "[purchase minimum level]");
							if (character.Level < minimumPurchaseLevel)
							{
								throw new InvalidDataException("Character does not meet the PVF minimum purchase level");
							}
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
							TimeProvider purchaseClock = IsolatedFixtureUtc == null ? Clock :
                                new RolePurchaseClock(() => IsolatedFixtureUtc(valueOrDefault,valueOrDefault2) ?? Clock.GetUtcNow());
                            DateTimeOffset utcNow = purchaseClock.GetUtcNow();
							PvfContentRecord? purchaseLimitSource = offer.PurchaseLimitItem == 0 ? null : delivery.Stackable(offer.PurchaseLimitItem) ?? throw new InvalidDataException($"Missing replacement purchase-limit item {offer.PurchaseLimitItem}");
							uint? purchaseLimitCount = offer.PurchaseLimitItem == 0 ? null : request.Value;
							Cn115NpcPurchase.Payment payment = Cn115NpcPurchase.Plan(pvfContentRecord, num, inventory.MaterialItems(character), balances, delivery, inventory.ItemsNeverExpire, PurchaseDay?.Invoke(utcNow), dictionary, PurchaseWeek?.Invoke(utcNow), purchaseLimitSource, purchaseLimitCount, inventory.LocalCalendar);
							void CheckPurchase()
							{
								EnsureCurrent();
								EnsureShopOpen();
								Cn115NpcPurchase.EnsureMonthlyDay(payment.Limit, PurchaseDay, utcNow, purchaseClock);
							}
							uint gold = payment.Gold;
							Cn115StackGrantPlanner.Plan plan = delivery.Plan(payment.Remaining, new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((request.Item, num))) ?? throw new InvalidDataException("Inventory full");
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
							CashShopResult cashShopResult = cash.Purchase(valueOrDefault, valueOrDefault2, key, request.Item, 0, plan.NewItems, gold, plan.Updates, array, materials: payment.Materials, limit: payment.Limit, premiums: null, nowSeconds: 0L, ensureCurrentSelection: CheckPurchase);
							if (cashShopResult.Status != CashShopStatus.Applied)
							{
								throw new InvalidDataException($"Purchase transaction {cashShopResult.Status}");
							}
                            committed = true;
							if (SqliteAccountCommonItemStore.IsAccountSpace(itemAddress.Space))
							{
								InventoryItemRecord inventoryItemRecord = cashShopResult.CommonDeliveries.Single();
								array2 = inventoryItemRecord.State;
								itemAddress = inventoryItemRecord.Address;
								array3 = NpcBuyCn115.Success(num2 - gold, array2);
							}
							log.Write(ProtocolLogLevel.Info, "NPC", $"Bought shop={request.Shop} item={request.Item} count={num} purchaseCount={request.Value} limitItem={offer.PurchaseLimitItem} gold={gold} materialStacks={payment.Materials?.Items.Count ?? 0} sharedMaterials={payment.Materials?.Shared.Count ?? 0} slot={itemAddress.Slot}", connection.ConnectionId);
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
                InventoryUseResult sale = store.SellOnce(valueOrDefault, valueOrDefault2, key, array, list, num9, num3, array3, ensureCurrentSelection: EnsureCurrent)
                    ?? throw new InvalidDataException("Sale conflicted with current inventory");
                array3 = sale.Response;
                committed = true;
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
            // Reconcile committed inventory facts before the first transport. The visual
            // pending queue must survive an ACK/bag failure without repeating the purchase.
            TitleGrantReportCn115 purchasedTitles = ReconcilePurchasedTitles();
			await Send(array3);
            if (!Current()) return;
            await inventory.SendBagsAsync(connection, character, ct, Current);
            if (Current() && opcode == 21)
                await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(
                    connection, valueOrDefault, valueOrDefault2, purchasedTitles, log, ct, selection, Current);
            return;
		}
		catch (Exception ex2) when (!committed && (ex2 is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException))
		{
			log.Write(ProtocolLogLevel.Warn, "NPC", $"Rejected op={opcode}: {ex2.Message}", connection.ConnectionId);
			await Send(new byte[8] { 0, 17, 0, 0, 0, 0, 0, 0 });
		}
		await inventory.SendBagsAsync(connection, character, ct, Current);
        TitleGrantReportCn115 ReconcilePurchasedTitles()
        {
            TitleGrantReportCn115 report = new(0, 0, 0, 0, 0, 0);
            if (opcode != 21 || !committed || !Current()) return report;
            try
            {
                report = Cn115TitleCollectWiring.Achievements()?.ReportAfterInventoryChange(
                    valueOrDefault, valueOrDefault2, connection.ConnectionId) ?? report;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Purchase authority already committed. Projection must not become a false
                // failed purchase; replay/login can reconcile the same persistent facts.
                log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT",
                    $"origin=npc-purchase character={valueOrDefault2} committed=1 reconciliation failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
            }
            Cn115TitleCollectWiring.StageCommittedEntries(connection, valueOrDefault, valueOrDefault2,
                report, selection, Current, log);
            return report;
        }
        async Task Send(byte[] response)
        {
            EnsureCurrent();
            byte[] packet = GamePacketCn115.Seal(1, opcode, Transform(response, decrypt: false));
            if (connection.Sink is IGuardedPacketSink guarded)
                await guarded.SendGuardedAsync(packet, "CN115 NPC transaction result", Current, ct).ConfigureAwait(false);
            else
                await connection.Sink.SendAsync(packet, "CN115 NPC transaction result", ct).ConfigureAwait(false);
        }
		byte[] Transform(ReadOnlySpan<byte> body, bool decrypt)
		{
			return Cn115PacketCipher.Transform(keys, opcode, body, !decrypt);
		}
	}
}
