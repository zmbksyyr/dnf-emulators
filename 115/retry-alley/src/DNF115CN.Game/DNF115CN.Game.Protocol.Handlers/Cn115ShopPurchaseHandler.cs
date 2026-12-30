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

	private readonly Cn115CashBalanceHandler _balances;
	private readonly SqliteCashShopStore _cash;
	private readonly Cn115CashShopCatalog _catalog;
	private readonly ICharacterStore _characters;
	private readonly Cn115ShopInventory _delivery;
	private readonly Cn115Inventory _inventory;
	private readonly Cn115CashShopLimits _limits;
	private readonly IProtocolLog _log;
	private readonly Cn115PassEvents? _passes;
#nullable enable
	public Cn115PassActivities? ActivityPasses { get; init; }
#nullable restore
	private readonly Cn115Premiums? _premiums;
	private readonly Cn115Storage? _storage;

	public Cn115ShopPurchaseHandler(Cn115CashShopCatalog catalog, Cn115ShopInventory delivery, SqliteCashShopStore cash, ICharacterStore characters, Cn115Inventory inventory, Cn115CashBalanceHandler balances, IProtocolLog log, Cn115Premiums? premiums = null, Cn115Storage? storage = null, Cn115PassEvents? passes = null)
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
		instance = Guid.NewGuid().ToString("N");
		_limits = new Cn115CashShopLimits(new Cn115CashShopLimitRules(catalog.Products.Select((Cn115CashShopCatalog.Product p) => p.Restriction), catalog.SourceSha256, Cn115P0Switches.CashShopLimitsStrict));
		Cn115P0Switches.Announce(log, "DFO_CASHSHOP_LIMITS", Cn115P0Switches.CashShopLimits, $"rules={_limits.Rules.RowCount} unsupported={_limits.Rules.UnsupportedPeriods.Count} strict={(Cn115P0Switches.CashShopLimitsStrict ? 1 : 0)}");
		PvfShopPurchaseGiftCatalog pvfShopPurchaseGiftCatalog = _catalog.PurchaseGifts;
		purchaseGifts = ((pvfShopPurchaseGiftCatalog != null) ? new Cn115ShopPurchaseGifts(pvfShopPurchaseGiftCatalog, _delivery, _cash) : null);
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        try { await HandleCurrentAsync(connection, frame, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { _log.Write(ProtocolLogLevel.Warn, "SHOP", "Purchase selection superseded; committed receipt retained for replay", connection.ConnectionId); }
    }

    private async Task HandleCurrentAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < 21 || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != OpCode
            || BinaryPrimitives.ReadInt32LittleEndian(frame.Span.Slice(3, 4)) != frame.Length
            || (frame.Length - 13) % 8 != 0
            || connection.Session.State != SessionState.CharacterSelected)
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
		CharacterRecord character = _characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
        string? token = connection.Session.Token;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        ct = lifetime.Token;
        bool Current() => !ct.IsCancellationRequested && !connection.Disconnected.IsCancellationRequested
            && connection.Session.State == SessionState.CharacterSelected
            && connection.Session.AccountId == account && connection.Session.SelectedCharacterId == id
            && ReferenceEquals(connection.Session.Token, token) && ReferenceEquals(connection.Cn115KeyMaterial, keys)
            && Cn115TitleSync.IsCurrentSelection(connection, account, id, selection);
        void EnsureCurrent() { ct.ThrowIfCancellationRequested(); if (!Current()) throw new OperationCanceledException("Shop selection superseded"); }
        EnsureCurrent();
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
		HashSet<int> passEventsChanged = new HashSet<int>();
		bool equipmentChanged = false;
        // A name-tag-only cart does not alter premium, storage or auxiliary equipment state.
        bool nameTagOnly = cart.Entries.Count != 0 && cart.Entries.All(entry => _catalog.Find(entry.Commodity)?.Section == "visual" && _catalog.Bonuses.ForPurchase(entry.Commodity, entry.Quantity).Count == 0);
		for (int index = 0; index < cart.Entries.Count; index++)
		{
			EnsureCurrent();
			CashShopCn115.PurchaseEntry entry = cart.Entries[index];
			string key = $"shop:{instance}:{connection.ConnectionId}:{sequence}:{index}";
			byte[] requestIdentity = JsonSerializer.SerializeToUtf8Bytes(new
			{
				Flag = cart.Flag,
				Entry = entry
			});
			bool committed = false;
			try
			{
				IReadOnlyList<CashShopCn115.Bonus> bonuses = _catalog.Bonuses.ForPurchase(entry.Commodity, entry.Quantity);
				byte[] response = BuildSuccess(entry, bonuses);
				CashShopResult cashShopResult = _cash.FindPurchase(account, id, key, requestIdentity);
				if ((object)cashShopResult != null && cashShopResult.Status == CashShopStatus.Replayed)
				{
                    committed = true;
					PvfPersonalStorageCatalog.Upgrade upgrade = _catalog.PersonalStorage?.Find(entry.Commodity);
					if ((object)upgrade != null)
					{
						expandedPersonalStorage.Add(upgrade.Space);
					}
					equipmentChanged |= _catalog.Find(entry.Commodity)?.Section == "visual";
					await SendSuccess(response);
					continue;
				}
				if ((object)cashShopResult != null)
				{
					await SendFailure(25, entry.Commodity, entry.Quantity);
					continue;
				}
				Cn115CashShopCatalog.Product product = _catalog.Find(entry.Commodity);
				StorageExpansionGrant storageExpansionGrant = (((object)product == null) ? null : checked(_storage?.AccountPurchase(character, product.Commodity, product.Count * entry.Quantity) ?? _storage?.PersonalPurchase(character, product.Commodity, product.Count * entry.Quantity, _catalog.PersonalStorage)));
				ActivityStateGrant activityStateGrant = ((!(product?.Section == "package pass")) ? null : _passes?.PaidTier(product.Item));
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var boost = product?.Section == "package pass" && activityStateGrant == null
                    ? ActivityPasses?.PlanBoostCheckout(account, product, entry.Quantity, now) : null;
                if (boost != null) activityStateGrant = boost.Grant;
				IReadOnlyList<ActivityStateGrant> purchaseMissionGrants = product == null ? Array.Empty<ActivityStateGrant>() : _passes?.PurchaseMissionGrants(product.Item, activityStateGrant?.Event) ?? Array.Empty<ActivityStateGrant>();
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
					flag = flag2 && (object)storageExpansionGrant == null && !_delivery.IsSkinSlotTicket(product.Item);
				}
				if (flag || product.Section == "privilege service" || (product.Section == "package pass" && ((object)activityStateGrant == null || (boost == null && _passes.OwnsPaidTier(account, product.Item)))) || (product.Cash > 0 && product.Gold > 0) || (product.Cash == 0 && product.Gold == 0L) || (product.SinglePurchaseOnly && entry.Quantity != 1))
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
				Dictionary<uint, byte> avatarOptions = null;
				if (product.Section == "avatar")
				{
					if (product.Raw[2].GetInt32() != entry.Selection[2] || entry.Selection[0] != 0)
					{
						throw new InvalidDataException("Avatar duration requires a supported permanent selection");
					}
					_inventory.RequirePermanentAvatar(product.Item, entry.Selection[2]);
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
						2660296u => 8, 
						2660297u => 16, 
						_ => 24, 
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
				if (restriction != null)
				{
					if (Cn115P0Switches.CashShopLimits)
					{
						// 限购引擎：period=0 一次性 / N≥1 每 N 天一个窗口（UTC+08 06:00 起算），scope 1=账号 0=角色。
						// 真正的原子校验+记账在 _cash.Purchase(limit:) 里，超限返回 PurchaseLimit 且整笔事务回滚。
						if (!_limits.TryPlan(restriction, entry.Quantity, out limit, out string limitReason, DateTimeOffset.UtcNow))
						{
							_log.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity}: {limitReason}", connection.ConnectionId);
							await SendFailure(25, entry.Commodity, entry.Quantity);
							continue;
						}
					}
					else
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
				}
				_inventory.BuildBags(connection, character);
				PremiumGrant premiumGrant = _catalog.Premiums?.Find(product.Item);
				DevilContractGrant[] array = ((!(product.Section == "selectable character premium")) ? ((product.Section == "charac premium package") ? PvfDevilContractCatalog.ResolvePackage(product, entry.Quantity, _catalog, _delivery) : Array.Empty<DevilContractGrant>()) : new DevilContractGrant[1] { PvfDevilContractCatalog.Resolve(product, entry.Quantity) });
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
				if (product.Section == "premium" && (object)premiumGrant == null)
				{
					throw new InvalidDataException("Premium product has no validated duration");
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
				if ((object)premiumGrant == null && array.Length == 0 && (object)inventoryExpansionGrant == null && (object)storageExpansionGrant == null && (object)cashEquipmentActivation == null && (object)activityStateGrant == null)
				{
					list.Add((product.Item, num));
				}
				list.AddRange(bonuses.Select((CashShopCn115.Bonus b) => (Item: b.Item, Quantity: b.Quantity)));
				Cn115StackGrantPlanner.Plan plan = _delivery.Plan(_inventory.Items(character), list, avatarOptions);
				if ((object)plan == null)
				{
					await SendFailure(4, entry.Commodity, entry.Quantity);
					continue;
				}
				long num6 = boost == null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : now;
				CashPurchaseGift purchaseGift = purchaseGifts?.Plan(account, key, entry.Commodity, entry.Quantity, num6);
                if (boost != null)
                {
                    if (purchaseGift != null) throw new InvalidDataException("Conflicting purchase gift rules");
                    purchaseGift = boost.Gift;
                }
				CashShopResult result = _cash.Purchase(account, id, key, product.Commodity, price, plan.NewItems, goldPrice, plan.Updates, requestIdentity, limit, array2, num6, inventoryExpansionGrant, purchaseGift, storageExpansionGrant, null, cashEquipmentActivation, array, activityStateGrant, activityStates: purchaseMissionGrants, ensureCurrentSelection: EnsureCurrent);
				CashShopStatus status = result.Status;
                committed = status is CashShopStatus.Applied or CashShopStatus.Replayed;
				if (status == CashShopStatus.PurchaseLimit)
				{
					_log.Write(ProtocolLogLevel.Warn, "SHOP", $"Purchase-limit exceeded commodity={entry.Commodity} quantity={entry.Quantity} window={limit?.Window ?? "none"} max={limit?.Maximum ?? 0} scope={(limit?.AccountWide == true ? "account" : "character")} (no charge)", connection.ConnectionId);
				}
				if ((uint)status > 1u)
				{
					await SendFailure((ushort)((result.Status == CashShopStatus.InsufficientCash) ? 11 : ((result.Status == CashShopStatus.InventoryConflict) ? 4 : 25)), entry.Commodity, entry.Quantity);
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
					if (activityStateGrant != null && boost == null)
					{
						passEventsChanged.Add(activityStateGrant.Event);
					}
					foreach (ActivityStateGrant grant in purchaseMissionGrants)
					{
						passEventsChanged.Add(grant.Event);
					}
					await SendSuccess(response);
				}
				_log.Write(ProtocolLogLevel.Info, "SHOP", $"Purchase commodity={entry.Commodity} quantity={entry.Quantity} result={result.Status} bonuses=[{string.Join(',', bonuses.Select((CashShopCn115.Bonus b) => $"{b.Item}x{b.Quantity}"))}]", connection.ConnectionId);
				if ((object)purchaseGift != null)
				{
					_log.Write(ProtocolLogLevel.Info, "SHOP-GIFT", $"account={account} character={id} key={key} result={result.Status} count={purchaseGift.ExpectedCount}->{purchaseGift.ExpectedCount + purchaseGift.Quantity} mail=[{string.Join(',', purchaseGift.Mail?.Attachments.Select((MailAttachment a) => $"{a.Item}x{a.Quantity}") ?? Array.Empty<string>())}]", connection.ConnectionId);
				}
			}
			catch (Exception ex2) when (!committed && (ex2 is InvalidDataException or OverflowException or ArgumentException or Microsoft.Data.Sqlite.SqliteException))
			{
				_log.Write(ProtocolLogLevel.Warn, "SHOP", $"Rejected commodity={entry.Commodity}: {ex2.Message}", connection.ConnectionId);
				await SendFailure(25, entry.Commodity, entry.Quantity);
			}
		}
		EnsureCurrent();
		await _balances.SendAsync(connection, account, ct, Current);
        EnsureCurrent();
		await _inventory.SendBagsAsync(connection, character, ct, Current, includeAncillary: !nameTagOnly);
        EnsureCurrent();
		if (equipmentChanged)
		{
			await _inventory.RefreshAsync(connection, character, ct, Current, includeAncillary: !nameTagOnly);
            EnsureCurrent();
		}
		if (_premiums != null && !nameTagOnly)
		{
			await _premiums.SendAsync(connection, account, ct);
		}
		if (_passes != null && passEventsChanged.Count != 0)
		{
			await _passes.SendEventsAsync(connection, account, passEventsChanged, ct);
		}
		if (_storage == null || nameTagOnly)
		{
			return;
		}
		foreach (byte item2 in expandedPersonalStorage)
		{
			await _storage.SendPersonalCapacityAsync(connection, character, item2, ct);
		}
		await _storage.SendAsync(connection, character, ct);
		byte[] BuildSuccess(CashShopCn115.PurchaseEntry purchaseEntry, IReadOnlyList<CashShopCn115.Bonus> bonuses2)
		{
			byte[] array3 = CashShopCn115.BuildSuccess(new CashShopCn115.PurchaseResult(0, uint.MaxValue, purchaseEntry.Commodity, purchaseEntry.Quantity, purchaseEntry.Quantity, uint.MaxValue, bonuses2, checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 0u, purchaseEntry.Quantity, 0), new byte[5]);
			return GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, array3, encrypt: true));
		}
        async Task SendCurrent(byte[] packet, string label)
        {
            EnsureCurrent();
            if (connection.Sink is IGuardedPacketSink guarded)
            {
                if (!await guarded.SendGuardedAsync(packet, label, Current, ct).ConfigureAwait(false))
                    throw new OperationCanceledException("Shop projection selection changed while queued");
            }
            else { EnsureCurrent(); await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false); }
            EnsureCurrent();
        }
		Task SendFailure(ushort error, uint commodity, uint quantity)
		{
            return SendCurrent(GamePacketCn115.Seal(1, 64, Cn115PacketCipher.Transform(keys, 64, CashShopCn115.BuildFailure(error, commodity, quantity, new byte[5]), encrypt: true)), "CN115 rejected shop purchase; no charge");
		}
		Task SendSuccess(byte[] array3)
		{
			return SendCurrent(array3, "CN115 committed shop purchase");
		}
	}
}
