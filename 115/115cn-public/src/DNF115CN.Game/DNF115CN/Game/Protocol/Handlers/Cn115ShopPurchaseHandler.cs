using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ShopPurchaseHandler : IGameMessageHandler
{
	private readonly Cn115CashShopCatalog _catalog;
	private readonly Cn115ShopInventory _delivery;
	private readonly SqliteCashShopStore _cash;
	private readonly ICharacterStore _characters;
	private readonly Cn115Inventory _inventory;
	private readonly Cn115CashBalanceHandler _balances;
	private readonly IProtocolLog _log;
	private readonly Cn115Premiums? _premiums;
	private readonly Cn115Storage? _storage;
	private readonly Cn115PassEvents? _passes;
	private readonly Cn115BoostUpPass? _boostUpPass;

	private readonly string instance;

	private readonly Cn115ShopPurchaseGifts? purchaseGifts;

	public Cn110CharacterNameStore? CharacterNames { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

    // Phase9: exact test commodity -> existing atomic R47 account-day gift transaction.
    public Cn110DailyGiftR47? SystemMallGift { get; set; }
    public Cn115CashBalanceHandler? SystemMallGiftBalance { get; set; }
    // Phase9 option: 156-fatigue recovery potion, unlimited purchases, one gold each.
    public uint SystemMallFatigueItem { get; set; }

	public byte Category => 1;

	public ushort OpCode => 64;

	public Cn115ShopPurchaseHandler(Cn115CashShopCatalog catalog, Cn115ShopInventory delivery, SqliteCashShopStore cash, ICharacterStore characters, Cn115Inventory inventory, Cn115CashBalanceHandler balances, IProtocolLog log, Cn115Premiums? premiums = null, Cn115Storage? storage = null, Cn115PassEvents? passes = null, Cn115BoostUpPass? boostUpPass = null)
	{
		_catalog = catalog;
		_delivery = delivery;
		_cash = cash;
		_characters = characters;
		_inventory = inventory;
		_balances = balances;
		_log = log;
		_premiums = premiums;
		_storage = storage;
		_passes = passes;
		_boostUpPass = boostUpPass;
		instance = Guid.NewGuid().ToString("N");
		PvfShopPurchaseGiftCatalog pvfShopPurchaseGiftCatalog = _catalog.PurchaseGifts;
		purchaseGifts = ((pvfShopPurchaseGiftCatalog != null) ? new Cn115ShopPurchaseGifts(pvfShopPurchaseGiftCatalog, _delivery, _cash) : null);
	}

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
		var storageIdentity = connection.Session.ReadIdentity();
		if (storageIdentity.Account is not long account || storageIdentity.Character is not long id || !connection.Session.Owns(storageIdentity))
		{
			return;
		}
		CharacterRecord character = _characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
		CashShopCn115.PurchaseCart cart;
		try
		{
			cart = CashShopCn115.ParseCart(Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false));
		}
		catch (InvalidDataException)
		{
			await SendFailure(25, 0u, 0u);
			return;
		}
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        HashSet<byte> expandedPersonalStorage = new HashSet<byte>();
		bool equipmentChanged = false;
		bool passBought = false;
		bool boostUpPassBought = false;
		for (int index = 0; index < cart.Entries.Count; index++)
		{
			// Each row is a separate transaction; the previous reply may have switched characters.
			if (!connection.Session.Owns(storageIdentity)) return;
			CashShopCn115.PurchaseEntry entry = cart.Entries[index];
			byte[] requestIdentity = JsonSerializer.SerializeToUtf8Bytes(new
			{
				Flag = cart.Flag,
				Entry = entry
			});
            string key = Cn110AccountServiceWireReplayR148.CashShop(account, id, sequence, index, requestIdentity);
			try
			{
                if (entry.Commodity == 15900001u)
                {
                    // Never route an arbitrary cash-shop purchase to the free wallet reward.
                    // Exact isolated Phase9 commodity only; R47 enforces 1 gold and daily quota atomically.
                    // Validate against the same native no-options layout accepted below
                    // for ordinary cash-shop purchases. 0xFFFF markers are expected.
                    bool validGiftOptions = entry.Options.Length == 46 &&
                        entry.Options[0] == 0 && entry.Options[1] == 0 &&
                        BinaryPrimitives.ReadUInt32LittleEndian(entry.Options.AsSpan(2, 4)) == 0;
                    if (validGiftOptions)
                    {
                        for (int optionAt = 6; optionAt < 46; optionAt += 10)
                        {
                            if (BinaryPrimitives.ReadUInt16LittleEndian(entry.Options.AsSpan(optionAt + 4, 2)) != ushort.MaxValue ||
                                BinaryPrimitives.ReadUInt32LittleEndian(entry.Options.AsSpan(optionAt + 6, 4)) != 0)
                            {
                                validGiftOptions = false;
                                break;
                            }
                        }
                    }
                    if (SystemMallGift == null || SystemMallGiftBalance == null || cart.Flag != 0 ||
                        entry.Quantity != 1 || entry.Selection.Length != 3 ||
                        entry.Selection.Any(b => b != 0) || !validGiftOptions)
                    {
                        _log.Write(ProtocolLogLevel.Warn, "SHOP-GIFT",
                            $"Phase9 gift rejected by request gate: enabled={SystemMallGift != null && SystemMallGiftBalance != null} " +
                            $"cartFlag={cart.Flag} qty={entry.Quantity} selection={Convert.ToHexString(entry.Selection)} " +
                            $"optionsLength={entry.Options.Length} validOptions={validGiftOptions}", connection.ConnectionId);
                        await SendFailure(25, entry.Commodity, entry.Quantity);
                        continue;
                    }
                    string giftRequestKey = Cn110DailyGiftRequestR111.Key(
                        SystemMallGift.Today(), id, requestIdentity);
                    if (!connection.Session.Owns(storageIdentity)) return;
                    var daily = SystemMallGift.PurchaseReplaySafe(account, id, giftRequestKey,
                        Convert.ToHexString(SHA256.HashData(requestIdentity)));
                    if (daily.Status is not (Cn110DailyGiftR47.PurchaseStatus.Applied or Cn110DailyGiftR47.PurchaseStatus.Replayed))
                    {
                        _log.Write(ProtocolLogLevel.Info, "SHOP-GIFT",
                            $"System mall daily gift rejected: {daily.Status}", connection.ConnectionId);
                        await SendFailure(daily.Status == Cn110DailyGiftR47.PurchaseStatus.AlreadyBought
                            ? (ushort)20 : (ushort)25, entry.Commodity, entry.Quantity);
                        continue;
                    }
                    if (!connection.Session.Owns(storageIdentity)) return;
                    await SendSuccess(BuildSuccess(entry, Array.Empty<CashShopCn115.Bonus>()));
                    if (!connection.Session.Owns(storageIdentity)) return;
                    await SystemMallGiftBalance.SendAsync(connection, account, ct);
                    if (!connection.Session.Owns(storageIdentity)) return;
                    await _inventory.SendGroundGoldAsync(connection, character, ct);
                    _log.Write(ProtocolLogLevel.Info, "SHOP-GIFT",
                        $"System mall daily gift applied account={account} character={id} gold={daily.Gold} cash={daily.Cash}",
                        connection.ConnectionId);
                    continue;
                }
				IReadOnlyList<CashShopCn115.Bonus> bonuses = _catalog.Bonuses.ForPurchase(entry.Commodity, entry.Quantity);
				byte[] response = BuildSuccess(entry, bonuses);
				CashShopResult cashShopResult = _cash.FindPurchase(account, id, key, requestIdentity);
				if ((object)cashShopResult != null && cashShopResult.Status == CashShopStatus.Replayed)
				{
					PvfPersonalStorageCatalog.Upgrade upgrade = _catalog.PersonalStorage?.Find(entry.Commodity);
					if ((object)upgrade != null)
					{
						expandedPersonalStorage.Add(upgrade.Space);
					}
					var replayProduct = _catalog.Find(entry.Commodity);
					var replaySection = replayProduct?.Section;
                    equipmentChanged |= replaySection == "visual";
                    passBought |= replaySection == "package pass" && replayProduct != null && _passes != null && _passes.IsPassCertificate(replayProduct.Item);
                    boostUpPassBought |= replaySection == "package pass" && replayProduct != null && _boostUpPass != null && _boostUpPass.IsCertificateItem(replayProduct.Item);
					await SendSuccess(response);
					continue;
				}
				if ((object)cashShopResult != null)
				{
					await SendFailure(25, entry.Commodity, entry.Quantity);
					continue;
				}
                Cn115CashShopCatalog.Product product = entry.Commodity == 15900002u && SystemMallFatigueItem == 10362564u
                    ? new Cn115CashShopCatalog.Product(15900002u, 10362564u, 1u, 0, 1,
                        "item event third category", false, false, false, null, Array.Empty<JsonElement>())
                    : _catalog.Find(entry.Commodity);
                bool isRenameTicket = product != null && Cn110CharacterRename.IsTicket(_delivery.Stackable(product.Item));
                if (isRenameTicket &&
                    CharacterNames?.InCooldown(account, id, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) == true)
                    throw new InvalidDataException("Character rename has a 90-day cooldown");
				AvatarExpansionGrant avatarExpansionGrant = product != null && _inventory.AvatarCapacity?.Rule(product.Item) != null
                    ? _inventory.AvatarCapacity.Plan(character, product.Item, checked(product.Count * entry.Quantity)) : null;
                StorageExpansionGrant storageExpansionGrant = (((object)product == null) ? null : checked(_storage?.AccountPurchase(character, product.Commodity, product.Count * entry.Quantity) ?? _storage?.PersonalPurchase(character, product.Commodity, product.Count * entry.Quantity, _catalog.PersonalStorage)));
				bool isPassCertificate = product?.Section == "package pass" && _passes != null && _passes.IsPassCertificate(product.Item);
				bool isBoostUpPassCertificate = product?.Section == "package pass" && _boostUpPass != null && _boostUpPass.IsCertificateItem(product.Item);
				ActivityStateGrant activityStateGrant = isPassCertificate
					? _passes?.PaidTier(product!.Item)
					: (isBoostUpPassCertificate ? _boostUpPass?.PaidTierGrant(character, product!.Item) : null);
				bool flag = cart.Flag != 0 || (object)product == null || product.PointsOnly;
				uint item;
				if (!flag)
				{
					bool flag2 = product.Section == "extend";
					if (flag2)
					{
						item = product.Item;
						bool flag3 = ((item - 2660296 <= 1 || item == 2683675) ? true : false);
						flag2 = !flag3;
					}
					flag = flag2 && (object)storageExpansionGrant == null && (object)avatarExpansionGrant == null && !_delivery.IsSkinSlotTicket(product.Item) && !isRenameTicket && !Cn110TownConsumables.IsOwl(_delivery.Stackable(product.Item)) && _inventory.CharacterSlotCapacity?.Rule(product.Item) == null && (_inventory.AvatarPresets == null || !Cn110AvatarPresets.IsExpansionTicket(_delivery.Stackable(product.Item)));
				}
				if (!flag && isPassCertificate && _passes != null &&
                    (activityStateGrant == null || _passes.OwnsPaidTier(account)))
                {
                    await SendFailure(20, entry.Commodity, entry.Quantity);
                    continue;
                }
				if (!flag && isBoostUpPassCertificate && _boostUpPass != null &&
                    (activityStateGrant == null || _boostUpPass.OwnsPaidTier(account, id)))
                {
                    await SendFailure(20, entry.Commodity, entry.Quantity);
                    continue;
                }
                if (flag || product.Section == "privilege service" || ((isPassCertificate || isBoostUpPassCertificate) && activityStateGrant == null) || (product.Cash > 0 && product.Gold > 0) || (product.Cash == 0 && product.Gold == 0L) || (product.SinglePurchaseOnly && entry.Quantity != 1))
				{
					_log.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity} section={product?.Section ?? "missing"}: unsupported checkout policy", connection.ConnectionId);
					await SendFailure(25, entry.Commodity, entry.Quantity);
					continue;
				}
				if (entry.Selection[0] != 0 || entry.Options.Length != 46 || entry.Options[0] != 0 || entry.Options[1] != 0 || BinaryPrimitives.ReadUInt32LittleEndian(entry.Options.AsSpan(2)) != 0)
				{
					throw new InvalidDataException("Purchase requires additional item options");
				}
				for (int i = 6; i < 46; i += 10)
				{
					if (BinaryPrimitives.ReadUInt16LittleEndian(entry.Options.AsSpan(i + 4)) != ushort.MaxValue || BinaryPrimitives.ReadUInt32LittleEndian(entry.Options.AsSpan(i + 6)) != 0)
					{
						throw new InvalidDataException("Purchase requires an option service");
					}
				}
				uint avatarExpiry = 0;
				Dictionary<uint, byte> avatarOptions = null;
				if (product.Section == "avatar")
				{
					if (product.Raw[2].GetInt32() != entry.Selection[2] || entry.Selection[0] != 0)
					{
						throw new InvalidDataException("Avatar duration does not match the selected commodity");
					}
					avatarExpiry = _inventory.CashAvatarExpiry(product.Item, entry.Selection[2]);
					avatarOptions = new Dictionary<uint, byte> { [product.Item] = entry.Selection[1] };
				}
				int price;
				long goldPrice;
				uint num;
				CashEquipmentActivation cashEquipmentActivation;
				InventoryExpansionGrant inventoryExpansionGrant;
				checked
				{
					price = product.Cash * (int)entry.Quantity;
					goldPrice = product.Gold * entry.Quantity;
					num = product.Count * entry.Quantity;
					if (product.Section == "visual" && entry.Selection.Any((byte value) => value != 0))
					{
						throw new InvalidDataException("Name tag purchase has unsupported selection");
					}
					cashEquipmentActivation = ((product.Section == "visual") ? _inventory.PlanNameTag(character, product, entry.Quantity) : null);
					if ((object)cashEquipmentActivation != null)
					{
						_inventory.BuildRefresh(connection, character);
					}
					inventoryExpansionGrant = null;
					item = product.Item;
				}
				if ((item - 2660296 <= 1 || item == 2683675) ? true : false)
				{
					ushort num2 = product.Item switch
					{
						2660296u => (ushort)8, 
						2660297u => (ushort)16, 
						_ => (ushort)24, 
					};
					ushort num3 = _inventory.Expansion(character);
					if (num != 1 || num3 + 8 != num2)
					{
						throw new InvalidDataException("Inventory expansion requires the next stage and quantity one");
					}
					inventoryExpansionGrant = new InventoryExpansionGrant(num3, num2);
				}
				CashPurchaseLimit limit = null;
				int[] restriction = product.Restriction;
				if (restriction != null && GmDrops?.Access.IgnoreItemPeriodLimits != true)
				{
					int num4 = restriction[2];
					flag = num4 is 0 or 1 or 101 or 102 || (num4 == 90 && isRenameTicket);
					bool flag2 = !flag;
					if (!flag2)
					{
						int num5 = restriction[4];
						bool flag3 = (uint)num5 <= 1u;
						flag2 = !flag3;
					}
					if (flag2)
					{
						throw new InvalidDataException("Unverified purchase-limit period");
					}
					string window = Cn110ShopItemWindows.Window(num4, DateTimeOffset.UtcNow);
					limit = new CashPurchaseLimit(restriction[4] == 1, window, restriction[3], entry.Quantity);
				}
				_inventory.BuildBags(connection, character);
				PremiumGrant premiumGrant = _catalog.Premiums?.Find(product.Item);
				DevilContractGrant[] array;
				if (product.Section == "selectable character premium")
				{
					array = new DevilContractGrant[1] { PvfDevilContractCatalog.Resolve(product, entry.Quantity) };
				}
				else
				{
					array = ((product.Section == "charac premium package") ? PvfDevilContractCatalog.ResolvePackage(product, entry.Quantity, _catalog, _delivery) : Array.Empty<DevilContractGrant>());
				}
				if (array.Length != 0 && (_catalog.DevilContracts == null || _premiums?.DevilContracts == null))
				{
					throw new InvalidDataException("Devil contract runtime is not configured");
				}
				if (array.Any((DevilContractGrant g) => g.Slot == 2))
				{
					switch (_premiums?.DevilContracts?.QuestAssistantBonusPercent)
					{
					default:
						throw new InvalidDataException("Quest helper material bonus requires an explicit local rule before purchase");
					case 1:
					case 2:
					case 3:
					case 4:
					case 5:
					case 6:
					case 7:
					case 8:
					case 9:
					case 10:
					case 11:
					case 12:
					case 13:
					case 14:
					case 15:
					case 16:
					case 17:
					case 18:
					case 19:
					case 20:
					case 21:
					case 22:
					case 23:
					case 24:
					case 25:
					case 26:
					case 27:
					case 28:
					case 29:
					case 30:
					case 31:
					case 32:
					case 33:
					case 34:
					case 35:
					case 36:
					case 37:
					case 38:
					case 39:
					case 40:
					case 41:
					case 42:
					case 43:
					case 44:
					case 45:
					case 46:
					case 47:
					case 48:
					case 49:
					case 50:
					case 51:
					case 52:
					case 53:
					case 54:
					case 55:
					case 56:
					case 57:
					case 58:
					case 59:
					case 60:
					case 61:
					case 62:
					case 63:
					case 64:
					case 65:
					case 66:
					case 67:
					case 68:
					case 69:
					case 70:
					case 71:
					case 72:
					case 73:
					case 74:
					case 75:
					case 76:
					case 77:
					case 78:
					case 79:
					case 80:
					case 81:
					case 82:
					case 83:
					case 84:
					case 85:
					case 86:
					case 87:
					case 88:
					case 89:
					case 90:
					case 91:
					case 92:
					case 93:
					case 94:
					case 95:
					case 96:
					case 97:
					case 98:
					case 99:
					case 100:
						break;
					}
				}
				if (product.Section == "premium" && (object)premiumGrant == null && !isRenameTicket)
				{
					var boxDefinition = _delivery.Stackable(product.Item);
					if (boxDefinition == null || PvfStackableInventoryRules.Read(boxDefinition).Type != "[booster]")
						throw new InvalidDataException("Premium product has no validated duration");
					if (!_inventory.ItemsNeverExpire && boxDefinition.Sections.TryGetProperty("[daily delete item]", out _))
						throw new InvalidDataException("Premium package daily expiry is not supported");
				}
				if ((object)premiumGrant != null && _premiums == null)
				{
					throw new InvalidDataException("Premium runtime is not configured");
				}
				PremiumGrant[] array2 = (((object)premiumGrant == null) ? Array.Empty<PremiumGrant>() : new PremiumGrant[1] { premiumGrant with
				{
					Seconds = checked(premiumGrant.Seconds * num)
				} });
				List<(uint, uint)> list = new List<(uint, uint)>();
				if ((object)premiumGrant == null && array.Length == 0 && (object)inventoryExpansionGrant == null && (object)storageExpansionGrant == null && (object)avatarExpansionGrant == null && (object)cashEquipmentActivation == null && (object)activityStateGrant == null)
				{
					list.Add((product.Item, num));
				}
				list.AddRange(bonuses.Select((CashShopCn115.Bonus b) => (Item: b.Item, Quantity: b.Quantity)));
				Cn115StackGrantPlanner.Plan plan = _delivery.Plan(_inventory.Items(character), list, avatarOptions, avatarLastSlot: _inventory.AvatarLastSlot(character));
				if ((object)plan == null)
				{
					await SendFailure(4, entry.Commodity, entry.Quantity);
					continue;
				}
				if (avatarExpiry != 0)
					Cn115Inventory.StampPurchasedAvatars(plan.NewItems, product.Item, num, avatarExpiry);
				long num6 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
				CashPurchaseGift purchaseGift = purchaseGifts?.Plan(account, key, entry.Commodity, entry.Quantity, num6);
				if (!connection.Session.Owns(storageIdentity)) return;
				CashShopResult result = _cash.Purchase(account, id, key, product.Commodity, price, plan.NewItems, goldPrice, plan.Updates, requestIdentity, limit, array2, num6, inventoryExpansionGrant, purchaseGift, storageExpansionGrant, null, cashEquipmentActivation, array, activityStateGrant, avatarExpansionGrant, renameTicket: isRenameTicket);
				CashShopStatus status = result.Status;
				if ((uint)status > 1u)
				{
					int error;
					if (result.Status == CashShopStatus.InsufficientCash)
					{
						error = 11;
					}
					else
					{
						error = result.Status switch
                        {
                            CashShopStatus.InsufficientGold => 10,
                            CashShopStatus.PurchaseLimit => 20,
                            CashShopStatus.InventoryConflict => 4,
                            _ => 25
                        };
					}
					await SendFailure((ushort)error, entry.Commodity, entry.Quantity);
				}
				else
				{
					bool flag2;
					switch (storageExpansionGrant?.Space)
					{
					case 2:
					case 49:
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					if (flag2)
					{
						expandedPersonalStorage.Add(storageExpansionGrant.Space);
					}
					if (storageExpansionGrant?.Space == 12 && result.Status == CashShopStatus.Applied && connection.Session.Owns(storageIdentity))
                    {
                        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 306,
                            Cn115PacketCipher.Transform(keys, 306, StorageCommandCn115.UpgradeSuccess(306), encrypt: true)),
                            "CN115 committed account storage expansion", ct);
                    }
                    equipmentChanged |= (object)cashEquipmentActivation != null;
					passBought |= isPassCertificate && (object)activityStateGrant != null;
					boostUpPassBought |= isBoostUpPassCertificate && (object)activityStateGrant != null;
					await SendSuccess(response);
				}
				_log.Write(ProtocolLogLevel.Info, "SHOP", $"Purchase commodity={entry.Commodity} quantity={entry.Quantity} result={result.Status} bonuses=[{string.Join(',', bonuses.Select((CashShopCn115.Bonus b) => $"{b.Item}x{b.Quantity}"))}]", connection.ConnectionId);
				if ((object)purchaseGift != null)
				{
					_log.Write(ProtocolLogLevel.Info, "SHOP-GIFT", $"account={account} character={id} key={key} result={result.Status} count={purchaseGift.ExpectedCount}->{purchaseGift.ExpectedCount + purchaseGift.Quantity} mail=[{string.Join(',', purchaseGift.Mail?.Attachments.Select((MailAttachment a) => $"{a.Item}x{a.Quantity}") ?? Array.Empty<string>())}]", connection.ConnectionId);
				}
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is OverflowException || ex2 is ArgumentException) ? true : false)
			{
				_log.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity}: {ex2.Message}", connection.ConnectionId);
				await SendFailure(25, entry.Commodity, entry.Quantity);
			}
		}
		if (!connection.Session.Owns(storageIdentity)) return;
		await _balances.SendAsync(connection, account, ct);
		if (!connection.Session.Owns(storageIdentity)) return;
		await _inventory.SendBagsAsync(connection, character, ct);
		if (equipmentChanged)
		{
			if (!connection.Session.Owns(storageIdentity)) return;
			await _inventory.RefreshAsync(connection, character, ct);
		}
		if (_premiums != null)
		{
			if (!connection.Session.Owns(storageIdentity)) return;
			await _premiums.SendAsync(connection, account, ct);
		}
		if (passBought && _passes != null)
		{
			if (!connection.Session.Owns(storageIdentity)) return;
			await _passes.SendStateAsync(connection, account, ct);
		}
		if (boostUpPassBought && _boostUpPass != null)
		{
			if (!connection.Session.Owns(storageIdentity)) return;
			await _boostUpPass.EnsurePurchaseRewardAndNotifyAsync(connection, character, ct);
		}
		if (_storage == null)
		{
			return;
		}
		foreach (byte item2 in expandedPersonalStorage)
		{
			if (!connection.Session.Owns(storageIdentity)) return;
			await _storage.SendPersonalCapacityAsync(connection, character, item2, ct);
		}
		if (!connection.Session.Owns(storageIdentity)) return;
		await _storage.SendAsync(connection, character, ct);
		byte[] BuildSuccess(CashShopCn115.PurchaseEntry purchaseEntry, IReadOnlyList<CashShopCn115.Bonus> bonuses2)
		{
			byte[] array3 = CashShopCn115.BuildSuccess(new CashShopCn115.PurchaseResult(0, uint.MaxValue, purchaseEntry.Commodity, purchaseEntry.Quantity, purchaseEntry.Quantity, uint.MaxValue, bonuses2, checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 0u, purchaseEntry.Quantity, 0), new byte[5]);
			return GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, array3, encrypt: true));
		}
		Task SendFailure(ushort error2, uint commodity, uint quantity)
		{
			if (!connection.Session.Owns(storageIdentity)) return Task.CompletedTask;
			// Native 151ca80 uses the same S64 layout for reasons 10 and 20.
            // The deployed Protocol DLL accepts only the three older template reasons.
            byte[] body = CashShopCn115.BuildFailure(error2 is 10 or 20 ? (ushort)25 : error2, commodity, quantity, new byte[5]);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error2);
            return connection.Sink.SendAsync(GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, body, encrypt: true)), "CN115 rejected shop purchase; no charge", ct);
		}
		Task SendSuccess(byte[] array3)
		{
			if (!connection.Session.Owns(storageIdentity)) return Task.CompletedTask;
			return connection.Sink.SendAsync(array3, "CN115 committed shop purchase", ct);
		}
	}
}
