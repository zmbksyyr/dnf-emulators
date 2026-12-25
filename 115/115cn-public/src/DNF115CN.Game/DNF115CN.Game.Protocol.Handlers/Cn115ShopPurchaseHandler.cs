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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ShopPurchaseHandler : IGameMessageHandler
{
	private readonly string instance;

	private readonly Cn115ShopPurchaseGifts? purchaseGifts;

	public byte Category => 1;

	public ushort OpCode => 64;

	private Cn115CashShopCatalog catalog_P;
	private Cn115ShopInventory delivery_P;
	private SqliteCashShopStore cash_P;
	private ICharacterStore characters_P;
	private Cn115Inventory inventory_P;
	private Cn115CashBalanceHandler balances_P;
	private IProtocolLog log_P;
	private Cn115Premiums? premiums_P;
	private Cn115Storage? storage_P;
	private Cn115PassEvents? passes_P;

	public Cn115ShopPurchaseHandler(Cn115CashShopCatalog catalog, Cn115ShopInventory delivery, SqliteCashShopStore cash, ICharacterStore characters, Cn115Inventory inventory, Cn115CashBalanceHandler balances, IProtocolLog log, Cn115Premiums? premiums = null, Cn115Storage? storage = null, Cn115PassEvents? passes = null)
	{
		catalog_P = catalog;
		delivery_P = delivery;
		cash_P = cash;
		characters_P = characters;
		inventory_P = inventory;
		balances_P = balances;
		log_P = log;
		premiums_P = premiums;
		storage_P = storage;
		passes_P = passes;
		instance = Guid.NewGuid().ToString("N");
		PvfShopPurchaseGiftCatalog pvfShopPurchaseGiftCatalog = catalog_P.PurchaseGifts;
		purchaseGifts = ((pvfShopPurchaseGiftCatalog != null) ? new Cn115ShopPurchaseGifts(pvfShopPurchaseGiftCatalog, delivery_P, cash_P) : null);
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
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		CharacterRecord character = characters_P.Find(account, id);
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
		for (int index = 0; index < cart.Entries.Count; index++)
		{
			CashShopCn115.PurchaseEntry entry = cart.Entries[index];
			string key = $"shop:{instance}:{connection.ConnectionId}:{sequence}:{index}";
			byte[] requestIdentity = JsonSerializer.SerializeToUtf8Bytes(new
			{
				Flag = cart.Flag,
				Entry = entry
			});
			try
			{
				IReadOnlyList<CashShopCn115.Bonus> bonuses = catalog_P.Bonuses.ForPurchase(entry.Commodity, entry.Quantity);
				byte[] response = BuildSuccess(entry, bonuses);
				CashShopResult cashShopResult = cash_P.FindPurchase(account, id, key, requestIdentity);
				if ((object)cashShopResult != null && cashShopResult.Status == CashShopStatus.Replayed)
				{
					PvfPersonalStorageCatalog.Upgrade upgrade = catalog_P.PersonalStorage?.Find(entry.Commodity);
					if ((object)upgrade != null)
					{
						expandedPersonalStorage.Add(upgrade.Space);
					}
					equipmentChanged |= catalog_P.Find(entry.Commodity)?.Section == "visual";
					await SendSuccess(response);
					continue;
				}
				if ((object)cashShopResult != null)
				{
					await SendFailure(25, entry.Commodity, entry.Quantity);
					continue;
				}
				Cn115CashShopCatalog.Product product = catalog_P.Find(entry.Commodity);
				StorageExpansionGrant storageExpansionGrant = (((object)product == null) ? null : checked(storage_P?.AccountPurchase(character, product.Commodity, product.Count * entry.Quantity) ?? storage_P?.PersonalPurchase(character, product.Commodity, product.Count * entry.Quantity, catalog_P.PersonalStorage)));
				ActivityStateGrant activityStateGrant = ((!(product?.Section == "package pass")) ? null : passes_P?.PaidTier(product.Item));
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
					flag = flag2 && (object)storageExpansionGrant == null && !delivery_P.IsSkinSlotTicket(product.Item);
				}
				if (flag || product.Section == "privilege service" || (product.Section == "package pass" && ((object)activityStateGrant == null || passes_P.OwnsPaidTier(account))) || (product.Cash > 0 && product.Gold > 0) || (product.Cash == 0 && product.Gold == 0L) || (product.SinglePurchaseOnly && entry.Quantity != 1))
				{
					log_P.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity} section={product?.Section ?? "missing"}: unsupported checkout policy", connection.ConnectionId);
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
				Dictionary<uint, byte> avatarOptions = null;
				if (product.Section == "avatar")
				{
					if (product.Raw[2].GetInt32() != entry.Selection[2] || entry.Selection[0] != 0)
					{
						throw new InvalidDataException("Avatar duration requires a supported permanent selection");
					}
					inventory_P.RequirePermanentAvatar(product.Item, entry.Selection[2]);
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
					cashEquipmentActivation = ((product.Section == "visual") ? inventory_P.PlanNameTag(character, product, entry.Quantity) : null);
					if ((object)cashEquipmentActivation != null)
					{
						inventory_P.BuildRefresh(connection, character);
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
					ushort num3 = inventory_P.Expansion(character);
					if (num != 1 || num3 + 8 != num2)
					{
						throw new InvalidDataException("Inventory expansion requires the next stage and quantity one");
					}
					inventoryExpansionGrant = new InventoryExpansionGrant(num3, num2);
				}
				CashPurchaseLimit limit = null;
				int[] restriction = product.Restriction;
				if (restriction != null)
				{
					int num4 = restriction[2];
					flag = (uint)num4 <= 1u;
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
					string window = ((restriction[2] == 0) ? "once" : ("daily:" + DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddHours(-6.0).ToString("yyyy-MM-dd")));
					limit = new CashPurchaseLimit(restriction[4] == 1, window, restriction[3], entry.Quantity);
				}
				inventory_P.BuildBags(connection, character);
				PremiumGrant premiumGrant = catalog_P.Premiums?.Find(product.Item);
				DevilContractGrant[] array;
				if (product.Section == "selectable character premium")
				{
					array = new DevilContractGrant[1] { PvfDevilContractCatalog.Resolve(product, entry.Quantity) };
				}
				else
				{
					array = ((product.Section == "charac premium package") ? PvfDevilContractCatalog.ResolvePackage(product, entry.Quantity, catalog_P, delivery_P) : Array.Empty<DevilContractGrant>());
				}
				if (array.Length != 0 && (catalog_P.DevilContracts == null || premiums_P?.DevilContracts == null))
				{
					throw new InvalidDataException("Devil contract runtime is not configured");
				}
				if (array.Any((DevilContractGrant g) => g.Slot == 2))
				{
					switch (premiums_P?.DevilContracts?.QuestAssistantBonusPercent)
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
				if (product.Section == "premium" && (object)premiumGrant == null)
				{
					throw new InvalidDataException("Premium product has no validated duration");
				}
				if ((object)premiumGrant != null && premiums_P == null)
				{
					throw new InvalidDataException("Premium runtime is not configured");
				}
				PremiumGrant[] array2 = (((object)premiumGrant == null) ? Array.Empty<PremiumGrant>() : new PremiumGrant[1] { premiumGrant with
				{
					Seconds = checked(premiumGrant.Seconds * num)
				} });
				List<(uint, uint)> list = new List<(uint, uint)>();
				if ((object)premiumGrant == null && array.Length == 0 && (object)inventoryExpansionGrant == null && (object)storageExpansionGrant == null && (object)cashEquipmentActivation == null && (object)activityStateGrant == null)
				{
					list.Add((product.Item, num));
				}
				list.AddRange(bonuses.Select((CashShopCn115.Bonus b) => (Item: b.Item, Quantity: b.Quantity)));
				Cn115StackGrantPlanner.Plan plan = delivery_P.Plan(inventory_P.Items(character), list, avatarOptions);
				if ((object)plan == null)
				{
					await SendFailure(4, entry.Commodity, entry.Quantity);
					continue;
				}
				long num6 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
				CashPurchaseGift purchaseGift = purchaseGifts?.Plan(account, key, entry.Commodity, entry.Quantity, num6);
				CashShopResult result = cash_P.Purchase(account, id, key, product.Commodity, price, plan.NewItems, goldPrice, plan.Updates, requestIdentity, limit, array2, num6, inventoryExpansionGrant, purchaseGift, storageExpansionGrant, null, cashEquipmentActivation, array, activityStateGrant);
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
						error = ((result.Status == CashShopStatus.InventoryConflict) ? 4 : 25);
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
					equipmentChanged |= (object)cashEquipmentActivation != null;
					passBought |= (object)activityStateGrant != null;
					await SendSuccess(response);
				}
				log_P.Write(ProtocolLogLevel.Info, "SHOP", $"Purchase commodity={entry.Commodity} quantity={entry.Quantity} result={result.Status} bonuses=[{string.Join(',', bonuses.Select((CashShopCn115.Bonus b) => $"{b.Item}x{b.Quantity}"))}]", connection.ConnectionId);
				if ((object)purchaseGift != null)
				{
					log_P.Write(ProtocolLogLevel.Info, "SHOP-GIFT", $"account={account} character={id} key={key} result={result.Status} count={purchaseGift.ExpectedCount}->{purchaseGift.ExpectedCount + purchaseGift.Quantity} mail=[{string.Join(',', purchaseGift.Mail?.Attachments.Select((MailAttachment a) => $"{a.Item}x{a.Quantity}") ?? Array.Empty<string>())}]", connection.ConnectionId);
				}
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is OverflowException || ex2 is ArgumentException) ? true : false)
			{
				log_P.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity}: {ex2.Message}", connection.ConnectionId);
				await SendFailure(25, entry.Commodity, entry.Quantity);
			}
		}
		await balances_P.SendAsync(connection, account, ct);
		await inventory_P.SendBagsAsync(connection, character, ct);
		if (equipmentChanged)
		{
			await inventory_P.RefreshAsync(connection, character, ct);
		}
		if (premiums_P != null)
		{
			await premiums_P.SendAsync(connection, account, ct);
		}
		if (passBought)
		{
			await passes_P.SendStateAsync(connection, account, ct);
		}
		if (storage_P == null)
		{
			return;
		}
		foreach (byte item2 in expandedPersonalStorage)
		{
			await storage_P.SendPersonalCapacityAsync(connection, character, item2, ct);
		}
		await storage_P.SendAsync(connection, character, ct);
		byte[] BuildSuccess(CashShopCn115.PurchaseEntry purchaseEntry, IReadOnlyList<CashShopCn115.Bonus> bonuses2)
		{
			byte[] array3 = CashShopCn115.BuildSuccess(new CashShopCn115.PurchaseResult(0, uint.MaxValue, purchaseEntry.Commodity, purchaseEntry.Quantity, purchaseEntry.Quantity, uint.MaxValue, bonuses2, checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 0u, purchaseEntry.Quantity, 0), new byte[5]);
			return GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, array3, encrypt: true));
		}
		Task SendFailure(ushort error2, uint commodity, uint quantity)
		{
			return connection.Sink.SendAsync(GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, CashShopCn115.BuildFailure(error2, commodity, quantity, new byte[5]), encrypt: true)), "CN115 rejected shop purchase; no charge", ct);
		}
		Task SendSuccess(byte[] array3)
		{
			return connection.Sink.SendAsync(array3, "CN115 committed shop purchase", ct);
		}
	}
}
