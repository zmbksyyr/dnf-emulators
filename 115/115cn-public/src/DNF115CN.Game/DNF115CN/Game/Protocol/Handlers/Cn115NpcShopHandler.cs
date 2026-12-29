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

	private readonly ConcurrentDictionary<string, (byte[] Identity, byte[] Response, bool Refresh)> replies = new();

	public byte Category => 1;

	public ushort OpCode => opcode;

	public Func<GameConnectionState, uint, bool>? NpcAllowed { get; set; }

	public Func<DateTimeOffset, string>? PurchaseDay { get; set; }

	public Func<DateTimeOffset, string>? PurchaseWeek { get; set; }

	public TimeSpan PurchaseOffset { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

    // Opt-in virtual-currency gift shelf (not active without approved runtime contract).
    public Cn110SeriaGiftShelf? DailyGiftShelf { get; set; }
    public Cn115Marriage? Marriage { get; set; }
    public Cn110DailyGiftR47? DailyGift { get; set; }
    public Cn115CashBalanceHandler? DailyGiftBalance { get; set; }
    private readonly Lazy<PvfContentRecord[]> carryDefinitions = new(() => Cn110NpcCarry.Definitions(delivery));

    public TimeProvider Clock { get; set; } = TimeProvider.System;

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
		var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != valueOrDefault || stamp.Character != valueOrDefault2 || !connection.Session.Owns(stamp)) return;
        NpcCarryCalendar? Calendar(DateTimeOffset now) =>
            PurchaseDay is { } day && cash.NpcAccountCreated(valueOrDefault,valueOrDefault2) is { } created
                ? new(now,created,PurchaseOffset,day) : null;
        Task Counts(bool query)
        {
            if (GmDrops?.Access.IgnoreItemPeriodLimits == true)
            {
                if (stamp.Account is null || stamp.Character is null || !connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } k)
                {
                    return Task.CompletedTask;
                }
                byte[] emptyBody = Cn110NpcQuota.Response(Array.Empty<NpcQuotaCount>(), query);
                ushort op = query ? (ushort)707 : (ushort)1569;
                byte[] emptyFrame = GamePacketCn115.Seal(query ? (byte)1 : (byte)0, op,
                    Cn115PacketCipher.Transform(k, op, SkillLearningCn115.Pad(emptyBody, 8), true));
                return connection.Session.Owns(stamp) ? connection.Sink.SendAsync(emptyFrame, "CN115 NPC purchase counts (waived)", ct) : Task.CompletedTask;
            }
            DateTimeOffset now = Clock.GetUtcNow();
            var defs = carryDefinitions.Value;
            var carry = defs.Length == 0 ? null : Cn110NpcCarry.ForDisplay(defs, Calendar(now));
            IReadOnlyList<NpcQuotaCount>? giftCounts = DailyGiftShelf is { } giftShelf && DailyGift != null
                ? new NpcQuotaCount[] { new(1, giftShelf.Item, DailyGift.BoughtToday(valueOrDefault) ? 1u : 0u) }
                : null;
            return Cn110NpcQuota.SendAsync(connection, stamp, cash, PurchaseDay?.Invoke(now), PurchaseWeek?.Invoke(now), query, ct, carry, giftCounts);
        }
        if (opcode == 707)
        {
            if (array.Length == 8 && BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(4)) == 0) await Counts(true);
            return;
        }
        bool refreshCounts = false;
        MarriageRelation? furniture = null;
        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        string key = Cn110EconomicWireReplayR130.Resolve(valueOrDefault,valueOrDefault2,$"npc:{opcode}",value,array);
		try
		{
			if (replies.TryGetValue(key, out var value2))
			{
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value2.Item1))
				{
					throw new InvalidDataException("Repeated sequence with different request");
				}
				if (!connection.Session.Owns(stamp)) return;
                await Send(value2.Response);
                if (opcode == 21 && DailyGiftShelf != null && DailyGiftBalance != null &&
                    DailyGiftShelf.Matches(Cn110NpcOverview.Parse(array)))
                {
                    if (!connection.Session.Owns(stamp)) return;
                    await DailyGiftBalance.SendAsync(connection, valueOrDefault, ct);
                    if (connection.Session.Owns(stamp)) await inventory.SendGroundGoldAsync(connection, character, ct);
                }
                if (value2.Refresh) await Counts(false);
                if (!connection.Session.Owns(stamp)) return;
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
					NpcBuyCn115.Request request = Cn110NpcOverview.Parse(array);
					if (request.Mode is not (9 or 16 or 18) || NpcAllowed != null)
					{
						Func<GameConnectionState, uint, bool>? npcAllowed = NpcAllowed;
						if (npcAllowed == null || npcAllowed(connection, request.Mode == 4 ? 0u : request.Npc))
						{
							if (DailyGiftShelf is { } shelf && request.Item == shelf.Item)
                            {
                                // This route is only allowed for the exact Seria security-shop item,
                                // row, mode and single quantity. The daily purchase quota is account-wide
                                // and the gold / account cash are committed in one SQLite transaction.
                                if (!shelf.Matches(request) || DailyGift == null || DailyGiftBalance == null)
                                    throw new InvalidDataException("Unverified Seria daily gift purchase route");
                                if (connection.QuestAdventure != null || connection.QuestDungeonMenu)
                                    throw new InvalidDataException("Seria daily gift purchase requires town");
                                var giftIdentity = Cn110DailyGiftNpcReplayR112.Identity(
                                    DailyGift.Today(), valueOrDefault2, key, array);
                                var result = DailyGift.PurchaseReplaySafe(valueOrDefault, valueOrDefault2,
                                    giftIdentity.Key, giftIdentity.Fingerprint);
                                if (result.Status is not (Cn110DailyGiftR47.PurchaseStatus.Applied or Cn110DailyGiftR47.PurchaseStatus.Replayed))
                                    throw new InvalidDataException($"Seria daily gift purchase {result.Status}");
                                byte[] reply = shelf.BuildPurchaseReply(result.Gold);
                                replies[key] = (array, reply, true);
                                log.Write(ProtocolLogLevel.Info, "NPC",
                                    $"Seria gift shop={request.Shop} row={request.Row} item={request.Item} gold={result.Gold} cash={result.Cash}",
                                    connection.ConnectionId);
                                if (!connection.Session.Owns(stamp)) return;
                                await Send(reply);
                                if (!connection.Session.Owns(stamp)) return;
                                await DailyGiftBalance.SendAsync(connection, valueOrDefault, ct);
                                if (!connection.Session.Owns(stamp)) return;
                                await inventory.SendGroundGoldAsync(connection, character, ct);
                                if (connection.Session.Owns(stamp)) await Counts(false);
                                if (connection.Session.Owns(stamp))
                                    await inventory.SendBagsAsync(connection, character, ct);
                                return;
                            }
                            PvfNpcShopCatalog.Offer offer = catalog.PurchaseOffer(request.Shop, request.Npc, request.Item, request.Row, request.Mode) ?? throw new InvalidDataException("Item not offered on this NPC/shop row");
							PvfContentRecord equip = equipment.FindEquipment(request.Item);
							PvfContentRecord pvfContentRecord = equip ?? delivery.Stackable(request.Item) ?? throw new InvalidDataException("Missing item rules");
							Cn110NpcCommerce.ValidatePurchaseLevel(pvfContentRecord, character.Level);
							Cn110ItemBulk.ValidateBoundShelf(offer, pvfContentRecord);
                            if ((offer.RequiresBoundMaterialItem || Cn110RaidShopExchangeReplayR179.DurableMode(request.Mode)) &&
                                cash.FindRaidShopExchangeR179(valueOrDefault, valueOrDefault2, key, array) is { } replayR179)
                            {
                                replies[key] = (array, replayR179, true);
                                if (!connection.Session.Owns(stamp)) return;
                                await Send(replayR179);
                                if (!connection.Session.Owns(stamp)) return;
                                await Counts(false);
                                if (connection.Session.Owns(stamp))
                                    await inventory.SendBagsAsync(connection, character, ct);
                                return;
                            }
                            uint num = (((object)equip != null) ? 1u : checked(request.Value * offer.Amount));
							if ((object)equip != null && offer.Amount != 1)
							{
								throw new InvalidDataException("Unsupported equipment offer quantity");
							}
							Dictionary<uint, uint> dictionary = offer.Materials?.ToDictionary((KeyValuePair<uint, uint> p) => p.Key, (KeyValuePair<uint, uint> p) => checked(p.Value * (((object)equip != null) ? 1u : request.Value)));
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
							string? day = PurchaseDay?.Invoke(utcNow), week = PurchaseWeek?.Invoke(utcNow);
                            var quotaItem = offer.LimitItem == 0 ? pvfContentRecord : delivery.Stackable(offer.LimitItem)
                                ?? throw new InvalidDataException("Missing replacement purchase limit item");
                            var calendar = quotaItem.Sections.TryGetProperty("[purchase carry over]", out _) ? Calendar(utcNow) : null;
                            uint loveCost = equip == null && Cn115Marriage.IsFurnitureItem(request.Item)
                                ? Cn115Marriage.FurnitureCost(request.Item, dictionary,
                                    dictionary == null ? PvfNpcShopCatalog.FindRootIntegers(pvfContentRecord, "[need material]") : null, num)
                                : 0;
                            Cn115NpcPurchase.Payment payment;
                            if (loveCost != 0)
                            {
                                // Verify the exact shelf, template, place and quota; other purchases retain normal pricing.
                                if (connection.QuestAdventure != null || (connection.QuestTownId ?? character.TownId) != 101 ||
                                    Marriage?.Married(character.Id) is not { } pair)
                                    throw new InvalidDataException("Wedding furniture is only available in your wedding room");
                                var limit = Cn115NpcPurchase.DailyLimit(pvfContentRecord, num, day, week, calendar);
                                var costs = Cn115NpcPurchase.MaterialCosts(pvfContentRecord, num, limit != null);
                                if ((costs != null && (costs.Count != 1 || !costs.ContainsKey(10002606))) ||
                                    (dictionary == null && costs == null) || offer.RequiresBoundMaterialItem ||
                                    pvfContentRecord.Sections.TryGetProperty("[price]", out _))
                                    throw new InvalidDataException("Unverified wedding furniture cost");
                                furniture = pair;
                                payment = new Cn115NpcPurchase.Payment(0, null, inventory.MaterialItems(character)) { Limit = limit };
                            }
                            else
                                payment = Cn115NpcPurchase.Plan(pvfContentRecord, num, inventory.MaterialItems(character),
                                    balances, delivery, inventory.ItemsNeverExpire, day, dictionary, week, calendar);
                            if (offer.LimitItem != 0)
                            {
                                // A replacement quota counts exchanges. The inventory receives the full group.
                                uint exchanges = equip == null ? request.Value : 1u;
                                var limit = Cn115NpcPurchase.DailyLimit(quotaItem, exchanges, day, week, calendar)
                                    ?? throw new InvalidDataException("Replacement item has no verified purchase limit");
                                if (payment.Limit != null && payment.Limit != limit)
                                    throw new InvalidDataException("Conflicting item and shelf quota rules");
                                payment.Limit = limit with { CounterItem = offer.LimitItem };
                            }
                            if (GmDrops?.Access.IgnoreItemPeriodLimits == true)
                            {
                                payment.Limit = null;
                            }
                            uint gold = payment.Gold;
							Cn115StackGrantPlanner.Plan plan = delivery.Plan(payment.Remaining, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((request.Item, num)), allowQuestItems: true, avatarLastSlot: inventory.AvatarLastSlot(character)) ?? throw new InvalidDataException("Inventory full");
							// S21 carries one item core and the purchased quantity. The bag snapshot
							// following it sends the final count in every affected slot.
							int slots = plan.NewItems.Length + plan.Updates.Length;
							if (slots == 0 || (slots > 1 && (equip != null || delivery.Destination(request.Item).Space != 0)))
								throw new InvalidDataException("Unsupported multi-slot NPC delivery");
							byte[] array2 = plan.NewItems.Length != 0 ? plan.NewItems[0].State.ToArray() : plan.Updates[0].After.ToArray();
							ItemAddress itemAddress = plan.NewItems.Length != 0 ? plan.NewItems[0].Address : plan.Updates[0].Before.Address;
							BinaryPrimitives.WriteInt16LittleEndian(array2, itemAddress.Slot);
							uint num2 = (uint)store.Gold(valueOrDefault, valueOrDefault2);
							if (gold > num2)
							{
								throw new InvalidDataException("Insufficient gold");
							}
                            byte[] predictedReplyR173 = NpcBuyCn115.Success(num2 - gold,
                                Cn110NpcOverview.ReplyItem(array2, num, equip != null),
                                (request.Mode == 18) ? request.Npc : 0u,
                                (request.Mode == 18) ? request.Item : 0u);
                            CashPurchaseWireReceiptR173? wireReceiptR173 =
                                Cn110RaidShopExchangeReplayR179.NeedsWireReceipt(request.Mode,
                                    offer.RequiresBoundMaterialItem, itemAddress.Space)
                                ? new CashPurchaseWireReceiptR173(array, predictedReplyR173) : null;
							CashShopResult cashShopResult = cash.Purchase(valueOrDefault, valueOrDefault2, key, request.Item, 0, plan.NewItems, gold, plan.Updates, array, materials: payment.Materials, limit: payment.Limit, premiums: null, nowSeconds: 0L, wireReceiptR173: wireReceiptR173,
                                commitCondition: furniture == null ? null : (db, tx) => slots == 1 && itemAddress.Space == 0 &&
                                    SqliteMarriageStore.BuyFurniture(db, tx, furniture.Id, character.Id, request.Item, num, itemAddress.Slot, loveCost));
							if (cashShopResult.Status != CashShopStatus.Applied)
							{
								throw new InvalidDataException($"Purchase transaction {cashShopResult.Status}");
							}
							refreshCounts = payment.Limit != null;
                            if (SqliteAccountCommonItemStore.IsAccountSpace(itemAddress.Space))
							{
								InventoryItemRecord inventoryItemRecord = cashShopResult.CommonDeliveries.Single();
								array2 = inventoryItemRecord.State;
								itemAddress = inventoryItemRecord.Address;
							}
                            array3 = wireReceiptR173 is null
                                ? NpcBuyCn115.Success(num2 - gold, Cn110NpcOverview.ReplyItem(array2, num, equip != null),
                                    (request.Mode == 18) ? request.Npc : 0u, (request.Mode == 18) ? request.Item : 0u)
                                : predictedReplyR173;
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
					if (row.Space is not (0 or 47 or 48) || row.Space == 0 && row.Slot < 3)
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
						if (row.Space != 0 && !Cn110SpecialDungeonTransitions.SaleAllowed(inventory, inventoryItemRecord2, pvfContentRecord3))
                            throw new InvalidDataException("Only unequipped Weiyang inventory items can be sold");
                        if (SqliteAccountMaterialStore.Contains(inventoryItemRecord2.Item) || (row.Space == 0 && row.Slot < 9 && ((object)pvfContentRecord2 != null || PvfStackableInventoryRules.Read(pvfContentRecord3).Type != "[waste]")))
						{
							throw new InvalidDataException("Sale source is not an ordinary bag item or quick-slot consumable");
						}
						if (pvfContentRecord3.Sections.TryGetProperty("[not sell]", out value3) || pvfContentRecord3.Sections.TryGetProperty("[cannot sell]", out value3))
						{
							throw new InvalidDataException("Item cannot be sold");
						}
						// CN1.1.0 RVA14f0f20: absent price is zero only for a stackable, never an unknown equipment value.
                        num5 = PvfNpcShopCatalog.FindSaleValue(pvfContentRecord3) ??
                            ((pvfContentRecord2 == null && pvfContentRecord3.Sections.TryGetProperty("[stackable type]", out var _))
                                ? 0u : throw new InvalidDataException($"Missing root sale value for item={inventoryItemRecord2.Item} slot={row.Slot}"));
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
			replies[key] = (array, array3, refreshCounts);
			if (replies.Count > 4096)
			{
				foreach (string item in replies.Keys.Where((string k) => k != key).Take(1024))
				{
					replies.TryRemove(item, out _);
				}
			}
			if (!connection.Session.Owns(stamp)) return;
            await Send(array3);
            if (furniture != null && Marriage != null && connection.Session.Owns(stamp))
                await Marriage.AfterTownTravelAsync(connection, character.Id, 101, 0, ct);
		}
		catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "NPC", $"Rejected op={opcode}: {ex2.Message}", connection.ConnectionId);
			if (!connection.Session.Owns(stamp)) return;
			await Send(new byte[8] { 0, 17, 0, 0, 0, 0, 0, 0 });
		}
		if (refreshCounts && connection.Session.Owns(stamp)) await Counts(false);
		if (!connection.Session.Owns(stamp)) return;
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
