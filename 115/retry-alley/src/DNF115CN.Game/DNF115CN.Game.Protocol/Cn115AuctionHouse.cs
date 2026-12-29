using System;

using System.IO;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Local auction fees, timeouts, quotas and delivery rules.</summary>
public sealed class Cn115AuctionOptions
{
	/// <summary>[SERVER_POLICY] 手续费千分比，默认 50 即 5%。</summary>
	public int FeePermille { get; init; } = 50;

	/// <summary>[SERVER_POLICY] 挂单有效期 24 小时。</summary>
	public int ListingSeconds { get; init; } = 86400;

	/// <summary>[SERVER_POLICY] 同一角色最多 10 笔挂单。</summary>
	public int MaxListings { get; init; } = 10;

	/// <summary>[SERVER_POLICY] 单笔至多 1000 件。</summary>
	public uint MaxQuantity { get; init; } = 1000u;

	
	public int MailLifetimeSeconds { get; init; } = 2592000;

	/// <summary>每轮到期扫描条数。</summary>
	public int ExpireBatch { get; init; } = 50;

	
	public int ConfirmIntervalMilliseconds { get; init; } = 1000;

	public long Fee(long total)
    {
        if (total <= 1) return 0;
        // Decimal arithmetic avoids overflow for a configured large total.
        return (long)Math.Clamp((decimal)total * Math.Clamp(FeePermille, 0, 1000) / 1000, 0, total - 1);
    }

	internal static int IntFromEnv(string name, int fallback)
	{
		string? raw = Environment.GetEnvironmentVariable(name);
		return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0 ? value : fallback;
	}
}

/// <summary>一次拍卖操作的结论。Reject 非零时客户端只会看到拒绝码，不产生任何资产变动。</summary>
public sealed record Cn115AuctionOutcome(bool Ok, Cn115AuctionReject Reject, long ListingId, long Gold, uint Quantity)
{
	public static Cn115AuctionOutcome Fail(Cn115AuctionReject reject) => new Cn115AuctionOutcome(false, reject, 0L, 0L, 0u);
}






public enum Cn115AuctionReject
{
	None = 0,
	Unavailable = 1,
	InvalidRequest = 2,
	NotEnoughGold = 3,
	ListingMissing = 4,
	ListingClosed = 5,
	NotOwner = 6,
	TooManyListings = 7,
	MailboxFull = 8,
	InventoryChanged = 9,
	Busy = 10
}












public sealed class Cn115AuctionHouse(
	ICn115AuctionStore store,
	SqliteInventoryStore inventory,
	IProtocolLog log,
	Cn115AuctionOptions options, TimeProvider? time = null)
{
	public const string SenderExpired = "拍卖行到期";
	public const string SenderCancelled = "拍卖行取消";
	public const string SenderSold = "拍卖行售出";
	public const string SenderBought = "拍卖行购买";

	private readonly TimeProvider clock = time ?? TimeProvider.System;
	// Both native and legacy adapters share this process-wide admission gate.
	// Pending source debits count toward capacity until durable listing acknowledgement.
	private static readonly object PublishGate = new();

	public Cn115AuctionOptions Options => options;

	private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

	/// <summary>
	/// Resumes a listing whose item debit and immutable draft were committed to the main-database
	/// outbox before the caller or process stopped. The handler uses this before looking in the
	/// inventory, because the source stack has already been consumed in that crash window.
	/// </summary>
	public Cn115AuctionOutcome? ResumePublish(long account, long character, string key)
	{
		lock (PublishGate) return ResumePublishCore(account, character, key);
	}

	private Cn115AuctionOutcome? ResumePublishCore(long account, long character, string key)
	{
		if (string.IsNullOrWhiteSpace(key) || key.Length > 112)
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
		AuctionPublishEscrow? escrow = inventory.AuctionPublishEscrowByOperation("auction-publish:" + key);
		if (escrow == null)
			return null;
		if (escrow.SellerAccount != account || escrow.SellerCharacter != character)
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner);
		return CompletePublishEscrow(escrow);
	}

	/// <summary>挂单。src 必须是卖家背包里真实的实例（调用方已从 SqliteInventoryStore.List 取出）。</summary>
	public Cn115AuctionOutcome Publish(long account, long character, InventoryItemRecord source, uint quantity, long unitPrice, string key, byte[] identity,
		int? listingSeconds = null, bool equipment = false)
	{
		lock (PublishGate)
			return PublishCore(account, character, source, quantity, unitPrice, key, identity, listingSeconds, equipment);
	}

	private Cn115AuctionOutcome PublishCore(long account, long character, InventoryItemRecord source, uint quantity, long unitPrice, string key, byte[] identity,
		int? listingSeconds, bool equipment)
	{
		ArgumentNullException.ThrowIfNull(source);
		ArgumentNullException.ThrowIfNull(key);
		ArgumentNullException.ThrowIfNull(identity);
		if (key.Length > 112 || identity.Length == 0 || identity.Length > 65536
			|| options.MaxListings <= 0 || listingSeconds is not (null or 86400 or 172800)
			|| (equipment && (source.State.Length != 212 || quantity != 1))
			|| quantity == 0 || quantity > options.MaxQuantity || quantity > source.Quantity(equipment) || unitPrice <= 0 || unitPrice > uint.MaxValue)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
		}
		string operationKey = "auction-publish:" + key;
		byte[] requestIdentity = PublishRequestIdentity(account, character, source, quantity, unitPrice, key, identity,
			listingSeconds, equipment);
		byte[] requestHash = SHA256.HashData(requestIdentity);
		AuctionPublishEscrow? existing = inventory.AuctionPublishEscrowByOperation(operationKey);
		if (existing != null)
		{
			if (existing.SellerAccount != account || existing.SellerCharacter != character
				|| !CryptographicOperations.FixedTimeEquals(existing.RequestHash, requestHash))
				return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
			return CompletePublishEscrow(existing);
		}
		if (store.CountOnSale(character) + inventory.CountPendingAuctionPublishEscrows(account, character) >= options.MaxListings)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.TooManyListings);
		}
		long now = Now;
		// 主库事务：仅扣除挂单数量，同时写入不可变挂单草稿outbox和UseOnce回执。之后由
		// auction.db按 operation key 幂等建单；无论进程在两个数据库提交之间何处退出，都有
		// 一侧的持久状态供重试恢复，不退邮件/重开物品来掩盖不确定提交。
		byte[] receipt = new byte[1] { 1 };
		byte[]? remaining = RemainingState(source, quantity, equipment);
		Cn115AuctionListing draft = new Cn115AuctionListing(
			0L,
			account,
			character,
			source.Instance,
			source.Item,
			quantity,
			unitPrice,
			TrimState(source.State, quantity, equipment),
			source.Sockets,
			source.Auxiliary,
			source.Fusion ?? Array.Empty<byte>(),
			source.AvatarSuffix,
			now,
			now + (listingSeconds ?? options.ListingSeconds),
			(int)Cn115AuctionStatus.OnSale);
		AuctionPublishEscrowDraft escrowDraft = new AuctionPublishEscrowDraft(
			operationKey, account, character, source.Instance, source.Item, quantity, unitPrice, draft.State,
			draft.Sockets, draft.Auxiliary, draft.Fusion, draft.AvatarSuffix, draft.CreatedAt, draft.ExpiresAt);
		InventoryUseResult? consumed;
		try
		{
			consumed = inventory.UseOnce(
				account,
				character,
				operationKey,
				requestIdentity,
				source,
				remaining,
				Array.Empty<InventoryGrant>(),
				receipt,
				auctionPublishEscrow: escrowDraft);
		}
		catch (InvalidDataException)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged);
		}
		catch (Microsoft.Data.Sqlite.SqliteException ex)
		{
			// A main-database commit error can be ambiguous. If the transaction committed, its
			// escrow row is the source of truth and must be resumed; if not, no source debit occurred.
			try
			{
				AuctionPublishEscrow? afterError = inventory.AuctionPublishEscrowByOperation(operationKey);
				if (afterError != null && CryptographicOperations.FixedTimeEquals(afterError.RequestHash, requestHash))
					return CompletePublishEscrow(afterError);
			}
			catch (Exception lookupError) when (lookupError is not OperationCanceledException)
			{
				log.Write(ProtocolLogLevel.Error, "AUCTION", $"publish commit outcome unknown operation={operationKey}: {ex.GetType().Name}/{lookupError.GetType().Name}; source was not compensated", null);
				return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
			}
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"publish debit was not confirmed operation={operationKey}: {ex.GetType().Name}", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
		}
		if (consumed == null)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InventoryChanged);
		}
		AuctionPublishEscrow? persisted = inventory.AuctionPublishEscrowByOperation(operationKey);
		if (persisted == null || !CryptographicOperations.FixedTimeEquals(persisted.RequestHash, requestHash))
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
		return CompletePublishEscrow(persisted);
	}

	private Cn115AuctionOutcome CompletePublishEscrow(AuctionPublishEscrow escrow)
	{
		if (escrow.Status == 1 && escrow.ListingId is long acknowledgedId)
		{
			Cn115AuctionListing? acknowledged = store.FindListing(acknowledgedId);
			return acknowledged == null
				? Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable)
				: new Cn115AuctionOutcome(true, Cn115AuctionReject.None, acknowledged.ListingId, 0L, acknowledged.Quantity);
		}
		Cn115AuctionListing draft = new Cn115AuctionListing(
			0L, escrow.SellerAccount, escrow.SellerCharacter, escrow.InstanceId, escrow.ItemId, escrow.Quantity,
			escrow.UnitPrice, escrow.State, escrow.Sockets, escrow.Auxiliary, escrow.Fusion, escrow.AvatarSuffix,
			escrow.CreatedAt, escrow.ExpiresAt, (int)Cn115AuctionStatus.OnSale);
		string fingerprint = Convert.ToHexString(escrow.RequestHash).ToLowerInvariant();
		try
		{
			Cn115AuctionListing listing = store.InsertListingOnce(draft, escrow.OperationKey, fingerprint);
			if (!inventory.MarkAuctionPublishEscrowListed(escrow.OperationKey, escrow.RequestHash, listing.ListingId))
			{
				log.Write(ProtocolLogLevel.Warn, "AUCTION", $"publish outbox acknowledgement pending operation={escrow.OperationKey} listing={listing.ListingId}; retry is idempotent", null);
				return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
			}
			log.Write(ProtocolLogLevel.Info, "AUCTION", $"C{escrow.SellerCharacter} 上架 listing={listing.ListingId} item={escrow.ItemId} x{escrow.Quantity} unit={escrow.UnitPrice} durable=1", null);
			return new Cn115AuctionOutcome(true, Cn115AuctionReject.None, listing.ListingId, 0L, listing.Quantity);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// Never refund/reopen here: the insert may have committed before an ambiguous connection
			// error. Keep the main outbox pending so recovery can query the unique operation key.
			log.Write(ProtocolLogLevel.Error, "AUCTION", $"publish outbox unresolved operation={escrow.OperationKey}: {ex.GetType().Name}: {ex.Message}; durable retry retained", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
		}
	}

	/// <summary>检索：官方 ORDER BY unit_price,listing_id LIMIT。itemId 为 null 时按全品类检索。</summary>
	public IReadOnlyList<Cn115AuctionListing> Search(uint? itemId, long minPrice, long maxPrice, int limit) =>
		store.SearchOnSale(itemId, Math.Max(minPrice, 1L), Math.Max(maxPrice, minPrice), limit, Now);

	public IReadOnlyList<Cn115AuctionListing> Mine(long account, long character) =>
		store.ListingsBySeller(account, character);

	public Cn115AuctionListing? Find(long listingId) => store.FindListing(listingId);

	/// <summary>购买整单。gold 走买家角色钱包，物品与卖家所得都走邮件。</summary>
	public Cn115AuctionOutcome Buy(long account, long character, long listingId, string key, byte[] identity)
	{
		ArgumentNullException.ThrowIfNull(key);
		ArgumentNullException.ThrowIfNull(identity);
		if (string.IsNullOrWhiteSpace(key) || key.Length > 100 || identity.Length == 0 || identity.Length > 65536)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
		}
		Cn115AuctionListing? listing = store.FindListing(listingId);
		if (listing is null) return Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingMissing);
		string operationKey = "buy:" + key;
		string fingerprint = Fingerprint("buy", listingId, account, character, Convert.ToHexString(SHA256.HashData(identity)));
		Cn115AuctionPurchaseStartResult start = store.BeginPurchase(listingId, account, character, operationKey, fingerprint, options.Fee(listing.TotalPrice), Now);
		switch (start.Status)
		{
			case Cn115AuctionPurchaseStart.ListingMissing: return Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingMissing);
			case Cn115AuctionPurchaseStart.ListingClosed: return Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingClosed);
			case Cn115AuctionPurchaseStart.NotOwner: return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner);
			case Cn115AuctionPurchaseStart.RequestConflict: return Cn115AuctionOutcome.Fail(Cn115AuctionReject.InvalidRequest);
		}
		if (start.Purchase is null || start.Listing is null) return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Unavailable);
		if (start.Purchase.Status == 1) return PurchaseSuccess(start.Purchase, start.Listing);
		if (start.Purchase.Status == 2) return Cn115AuctionOutcome.Fail((Cn115AuctionReject)start.Purchase.Reject);
		return ProcessPurchase(start.Purchase, start.Listing);
	}

	private Cn115AuctionOutcome ProcessPurchase(Cn115AuctionPurchase purchase, Cn115AuctionListing listing)
	{
		string leaseToken = Guid.NewGuid().ToString("N");
		if (!store.TryAcquirePurchase(purchase.ListingId, purchase.OperationKey, leaseToken, Now, 60))
		{
			Cn115AuctionPurchase? current = store.PurchaseByOperation(purchase.OperationKey);
			return current?.Status switch
			{
				1 => PurchaseSuccess(current, listing),
				2 => Cn115AuctionOutcome.Fail((Cn115AuctionReject)current.Reject),
				_ => Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy)
			};
		}
		long now = Now;
		Guid sellerRequest = MailRequest("sold:" + purchase.ListingId);
		Guid buyerRequest = MailRequest("bought:" + purchase.ListingId);
		byte[] identity = Encoding.UTF8.GetBytes(purchase.Fingerprint);
		AuctionPurchaseApplyResult apply;
		try
		{
			apply = inventory.ApplyAuctionPurchaseOnce(
				purchase.BuyerAccount, purchase.BuyerCharacter, "auction-buy:" + purchase.ListingId, identity,
				purchase.GoldCost, purchase.SellerAccount, purchase.SellerCharacter, purchase.SellerGold,
				sellerRequest, SenderSold, MailAttachment.Gold(checked((uint)purchase.SellerGold)),
				buyerRequest, SenderBought, Cn115NativeAuctionPreview.ForBuyer(listing), now, now + options.MailLifetimeSeconds);
		}
		catch (Microsoft.Data.Sqlite.SqliteException ex)
		{
			// A SQLite commit error can be ambiguous: never reopen the listing merely because the
			// caller did not observe the commit. The next tick will replay the same operation key.
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"purchase apply outcome unknown listing={purchase.ListingId}: {ex.GetType().Name}; journal retained for idempotent replay", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
		}
		catch (InvalidDataException ex)
		{
			// Receipt/idempotency conflicts are not ordinary mailbox failures. Retain the sold listing
			// and journal for diagnosis/replay rather than risk undoing a possibly committed debit.
			log.Write(ProtocolLogLevel.Error, "AUCTION", $"purchase apply identity conflict listing={purchase.ListingId}: {ex.GetType().Name}; journal retained", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
		}
		if (apply.Status == AuctionPurchaseApplyStatus.RequestConflict)
		{
			// A preexisting main receipt can already represent committed assets. Its
			// identity conflict is not proof of rollback; never reopen for another buyer.
			log.Write(ProtocolLogLevel.Error, "AUCTION", $"purchase main receipt identity conflict listing={purchase.ListingId} operation={purchase.OperationKey}; sold journal retained", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
		}
		try
		{
			if (!apply.Succeeded)
			{
				Cn115AuctionReject reject = apply.Status == AuctionPurchaseApplyStatus.InsufficientGold
					? Cn115AuctionReject.NotEnoughGold
					: apply.Status is AuctionPurchaseApplyStatus.MailboxFull or AuctionPurchaseApplyStatus.DeliveryRequestConflict
						? Cn115AuctionReject.MailboxFull
						: Cn115AuctionReject.Unavailable;
				if (!store.FailPurchase(purchase.ListingId, purchase.OperationKey, leaseToken, (int)reject))
				{
					return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
				}
				string mailApplySuffix = apply.Status == AuctionPurchaseApplyStatus.DeliveryRequestConflict ? " mailApply=DeliveryRequestConflict" : "";
				log.Write(ProtocolLogLevel.Warn, "AUCTION", $"purchase journal failed listing={purchase.ListingId} reject={reject}; no buyer debit or mail committed{mailApplySuffix}", null);
				return Cn115AuctionOutcome.Fail(reject);
			}
			if (!store.CompletePurchase(purchase.ListingId, purchase.OperationKey, leaseToken))
			{
				Cn115AuctionPurchase? current = store.PurchaseByOperation(purchase.OperationKey);
				if (current?.Status != 1) return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
				purchase = current;
			}
		}
		catch (Microsoft.Data.Sqlite.SqliteException ex)
		{
			// Only the journal can establish its own final state. A committed main receipt
			// remains authoritative; do not compensate, reopen, or abort other recoveries.
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"purchase finalization uncertain listing={purchase.ListingId} applied={apply.Succeeded} sqlite={ex.SqliteErrorCode}; check journal on retry", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.Busy);
		}
		log.Write(ProtocolLogLevel.Info, "AUCTION", $"C{purchase.BuyerCharacter} 成交 listing={purchase.ListingId} gold={purchase.GoldCost} fee={purchase.Fee} seller={purchase.SellerCharacter} durable=1", null);
		return PurchaseSuccess(purchase, listing);
	}

	private static Cn115AuctionOutcome PurchaseSuccess(Cn115AuctionPurchase purchase, Cn115AuctionListing listing) =>
		new Cn115AuctionOutcome(true, Cn115AuctionReject.None, purchase.ListingId, purchase.GoldCost, listing.Quantity);

	private int RecoverPurchases()
	{
		int handled = 0;
		foreach (Cn115AuctionPurchase purchase in store.PendingPurchases(Now, options.ExpireBatch))
		{
			Cn115AuctionListing? listing = store.FindListing(purchase.ListingId);
			if (listing is null)
			{
				log.Write(ProtocolLogLevel.Error, "AUCTION", $"purchase recovery missing listing={purchase.ListingId}", null);
				continue;
			}
			Cn115AuctionOutcome outcome = ProcessPurchase(purchase, listing);
			if (outcome.Ok || outcome.Reject is Cn115AuctionReject.NotEnoughGold or Cn115AuctionReject.MailboxFull or Cn115AuctionReject.Unavailable) handled++;
		}
		return handled;
	}

	/// <summary>撤单：只有卖家本人，且仍在售。</summary>
	public Cn115AuctionOutcome Cancel(long account, long character, long listingId)
	{
		Cn115AuctionListing? listing = store.FindListing(listingId);
		if (listing == null)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingMissing);
		}
		if (listing.SellerCharacter != character || listing.SellerAccount != account)
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.NotOwner);
		}
		// The listing transition and outbox insert are one auction-DB transaction. A repeated
		// cancellation may resume the same durable return operation, but cannot create a second one.
		if (!store.TryQueueCancellationReturn(listingId, account, character, Now))
		{
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.ListingClosed);
		}
		long now = Now;
		if (!DeliverCancellationReturn(listing, now))
		{
			log.Write(ProtocolLogLevel.Warn, "AUCTION", $"撤单返还邮件失败 listing={listingId}（持久化队列将重试）", null);
			return Cn115AuctionOutcome.Fail(Cn115AuctionReject.MailboxFull);
		}
		log.Write(ProtocolLogLevel.Info, "AUCTION", $"C{character} 撤单 listing={listingId}", null);
		return new Cn115AuctionOutcome(true, Cn115AuctionReject.None, listingId, 0L, listing.Quantity);
	}

	/// <summary>
	/// 到期返还扫描。由 dispatcher 的空闲/心跳路径周期调用（每批 ExpireBatch 条）。
	/// 已经是 status!=0 的单子不会被重复处理（TryClose 条件更新保证）。
	/// </summary>
	public int ExpireDue(bool recoverPurchases = true)
	{
		lock (PublishGate) return ExpireDueCore(recoverPurchases);
	}

	private int ExpireDueCore(bool recoverPurchases)
	{
		long now = Now;
		int handled = 0;
		foreach (Cn115AuctionListing listing in store.DueForExpiry(now, options.ExpireBatch))
		{
			if (!store.TryClose(listing.ListingId, Cn115AuctionStatus.Expired))
			{
				continue;
			}
			if (!ReturnItem(listing.SellerAccount, listing.SellerCharacter, listing, SenderExpired, now, "expire:" + listing.ListingId))
			{
				store.ReopenListing(listing.ListingId, Cn115AuctionStatus.Expired);
				log.Write(ProtocolLogLevel.Warn, "AUCTION", $"到期返还邮件失败 listing={listing.ListingId}（下轮重试）", null);
				continue;
			}
			if (store.MarkExpiryReturned(listing.ListingId, now))
			{
				handled++;
			}
		}
		// Status=Expired is committed in auction.db before mail is written to the main DB. Drain the
		// durable outbox on every tick so a process crash between those commits cannot strand an item.
		foreach (Cn115AuctionListing listing in store.PendingExpiryReturns(options.ExpireBatch))
		{
			if (!ReturnItem(listing.SellerAccount, listing.SellerCharacter, listing, SenderExpired, now, "expire:" + listing.ListingId))
			{
				log.Write(ProtocolLogLevel.Warn, "AUCTION", $"到期返还恢复邮件失败 listing={listing.ListingId}（下轮重试）", null);
				continue;
			}
			if (store.MarkExpiryReturned(listing.ListingId, Now))
			{
				handled++;
			}
		}
		foreach (Cn115AuctionListing listing in store.PendingCancellationReturns(options.ExpireBatch))
		{
			if (!DeliverCancellationReturn(listing, now))
			{
				log.Write(ProtocolLogLevel.Warn, "AUCTION", $"撤单返还恢复邮件失败 listing={listing.ListingId}（持久化队列将重试）", null);
				continue;
			}
			handled++;
		}
		if (recoverPurchases) handled += RecoverPurchases();
		handled += RecoverPublishEscrows();
		return handled;
	}

	private int RecoverPublishEscrows()
	{
		int handled = 0;
		foreach (AuctionPublishEscrow escrow in inventory.PendingAuctionPublishEscrows(options.ExpireBatch))
		{
			Cn115AuctionOutcome outcome = CompletePublishEscrow(escrow);
			if (outcome.Ok)
				handled++;
		}
		return handled;
	}

	private bool DeliverCancellationReturn(Cn115AuctionListing listing, long now)
	{
		string key = string.Join(':', "cancel", listing.ListingId, listing.SellerAccount, listing.SellerCharacter, listing.CreatedAt, listing.InstanceId, listing.ItemId);
		if (!ReturnItem(listing.SellerAccount, listing.SellerCharacter, listing, SenderCancelled, now, key))
		{
			return false;
		}
		return store.MarkCancellationReturned(listing.ListingId, Now);
	}

	private bool ReturnItem(long account, long character, Cn115AuctionListing listing, string sender, long now, string key) =>
		DeliverItem(account, character, listing, sender, now, key);

	private bool DeliverItem(long account, long character, Cn115AuctionListing listing, string sender, long now, string key) =>
		Send(account, character, sender, new[] { listing.ToAttachment() }, now, key);

	private bool DeliverGold(long account, long character, long amount, string sender, long now, string key)
	{
		if (amount <= 0)
		{
			return true;
		}
		if (amount > uint.MaxValue)
		{
			// 单封邮件装不下；拆成多封，每封最多 uint.MaxValue。
			long left = amount;
			int part = 0;
			while (left > 0)
			{
				uint chunk = (uint)Math.Min(left, uint.MaxValue);
				if (!Send(account, character, sender, new[] { MailAttachment.Gold((uint)chunk) }, now, $"{key}:{part++}"))
				{
					return false;
				}
				left -= chunk;
			}
			return true;
		}
		return Send(account, character, sender, new[] { MailAttachment.Gold((uint)amount) }, now, key);
	}

	private bool Send(long account, long character, string sender, IReadOnlyList<MailAttachment> attachments, long now, string key)
	{
		try
		{
			return inventory.QueueMail(account, character, MailRequest(key), sender, attachments, now, now + options.MailLifetimeSeconds);
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}

	/// <summary>邮件请求号由业务 key 决定 → 同一事件重放不会重复发信（character_mail 按 request_id 去重）。</summary>
	internal static Guid MailRequest(string key)
	{
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("cn115-auction:" + key));
		return new Guid(hash.AsSpan(0, 16));
	}

	private static string Fingerprint(params object[] parts) =>
		Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts)))).ToLowerInvariant();

	private static byte[] PublishRequestIdentity(long account, long character, InventoryItemRecord source, uint quantity, long unitPrice, string key, byte[] identity,
		int? listingSeconds, bool equipment)
	{
		// Preserve byte-for-byte legacy request identity when no native duration
		// override is supplied, including recovery of already-persisted escrows.
		string legacy = Fingerprint(
			"publish-v1", key, account, character, source.Instance, source.Item, source.Address.Space, source.Address.Slot,
			quantity, unitPrice, Convert.ToHexString(SHA256.HashData(identity)),
			Convert.ToHexString(SHA256.HashData(source.State)), Convert.ToHexString(SHA256.HashData(source.Sockets)),
			Convert.ToHexString(SHA256.HashData(source.Auxiliary)), Convert.ToHexString(SHA256.HashData(source.Fusion ?? Array.Empty<byte>())), source.AvatarSuffix);
		// Type is selected by the native adapter from authoritative PVF, and must
		// remain part of an immutable operation. Old stackable identities stay exact.
		if (equipment) legacy = Fingerprint("publish-equipment-v1", legacy);
		return Encoding.UTF8.GetBytes(listingSeconds is null ? legacy
			: Fingerprint("publish-duration-v2", legacy, listingSeconds.Value));
	}

	/// <summary>可堆叠物：把 state 里的数量字段（偏移 6，u32 LE，见 MailAttachment.Gold 的写法）改成实际挂单数量。</summary>
	private static byte[] TrimState(byte[] state, uint quantity, bool equipment)
	{
		if (state.Length != 212)
		{
			return state;
		}
		byte[] copy = (byte[])state.Clone();
		if (!equipment) BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(6), quantity);
		return copy;
	}

	private static byte[]? RemainingState(InventoryItemRecord source, uint quantity, bool equipment)
	{
		if (equipment || source.State.Length != 212)
		{
			return null;
		}
		uint available = source.Quantity(equipment: false);
		if (quantity >= available)
		{
			return null;
		}
		byte[] remaining = (byte[])source.State.Clone();
		BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), available - quantity);
		return remaining;
	}
}

internal static class Cn115AuctionItemExtensions
{
	/// <summary>Authoritative PVF equipment is one instance; only stackables use state6 as count.</summary>
	public static uint Quantity(this InventoryItemRecord item, bool equipment)
	{
		if (equipment || item.State.Length != 212)
		{
			return 1u;
		}
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
		return count == 0u ? 1u : count;
	}
}
