using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;





public enum Cn115AuctionStatus
{
	OnSale = 0,
	Sold = 1,
	Cancelled = 2,
	Expired = 3
}











public sealed record Cn115AuctionListing(
	long ListingId,
	long SellerAccount,
	long SellerCharacter,
	long InstanceId,
	uint ItemId,
	uint Quantity,
	long UnitPrice,
	byte[] State,
	byte[] Sockets,
	byte[] Auxiliary,
	byte[] Fusion,
	uint AvatarSuffix,
	long CreatedAt,
	long ExpiresAt,
	int Status)
{
	public bool OnSale => Status == (int)Cn115AuctionStatus.OnSale;

	public long TotalPrice => checked(UnitPrice * Quantity);

	/// <summary>挂单行还原成邮件附件（撤单/到期/成交投递用）。state 必须正好 212 字节，见官方 CHECK(length(state)=212)。</summary>
	public MailAttachment ToAttachment() =>
		new MailAttachment(ItemId, Quantity, State, Sockets, Auxiliary)
		{
			Fusion = Fusion.Length == 0 ? null : Fusion,
			AvatarSuffix = AvatarSuffix
		};
}

/// <summary>成交流水行，对应官方 auction_trade 表。</summary>
public sealed record Cn115AuctionTrade(
	long TradeId,
	long ListingId,
	uint ItemId,
	uint Quantity,
	long UnitPrice,
	long Fee,
	long BuyerCharacter,
	long SellerCharacter,
	long At);

/// <summary>Durable state for a cross-database item-auction purchase.</summary>
public sealed record Cn115AuctionPurchase(
	long ListingId,
	string OperationKey,
	string Fingerprint,
	long BuyerAccount,
	long BuyerCharacter,
	long SellerAccount,
	long SellerCharacter,
	long GoldCost,
	long SellerGold,
	long Fee,
	long CreatedAt,
	int Status,
	int Reject,
	long LeaseUntil,
	string? LeaseToken);

public enum Cn115AuctionPurchaseStart
{
	Started = 0,
	Existing = 1,
	ListingClosed = 2,
	ListingMissing = 3,
	NotOwner = 4,
	RequestConflict = 5
}

public sealed record Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart Status, Cn115AuctionPurchase? Purchase, Cn115AuctionListing? Listing);


public sealed record Cn115GoldOrder(
	long OrderId,
	long SellerAccount,
	long SellerCharacter,
	long Gold,
	long Price,
	long CreatedAt,
	long ExpiresAt,
	int Status);

/// <summary>
/// 域名层要求的最小存储契约。抽出来是为了让 Cn115AuctionHouse / Cn115GoldConsignment
/// 能在不碰数据库的情况下被单测驱动。
/// </summary>
public interface ICn115AuctionStore
{
	long InsertListing(Cn115AuctionListing draft);

	/// <summary>Idempotently persists a listing produced by a durable main-database inventory escrow.</summary>
	Cn115AuctionListing InsertListingOnce(Cn115AuctionListing draft, string operationKey, string fingerprint);

	Cn115AuctionListing? FindListing(long listingId);

	IReadOnlyList<Cn115AuctionListing> ListingsBySeller(long sellerAccount, long sellerCharacter);

	IReadOnlyList<Cn115AuctionListing> SearchOnSale(uint? itemId, long minPrice, long maxPrice, int limit, long now);

	long CountOnSale(long sellerCharacter);

	IReadOnlyList<Cn115AuctionListing> DueForExpiry(long now, int limit);

	/// <summary>Expired listings closed before a process interruption but not yet confirmed as returned by idempotent mail request.</summary>
	IReadOnlyList<Cn115AuctionListing> PendingExpiryReturns(int limit);

	/// <summary>Durable outbox acknowledgement written only after the main-database mail request is confirmed.</summary>
	bool MarkExpiryReturned(long listingId, long returnedAt);

	/// <summary>Atomically closes an on-sale listing as cancelled and records its durable item-return outbox entry.</summary>
	bool TryQueueCancellationReturn(long listingId, long sellerAccount, long sellerCharacter, long queuedAt);

	/// <summary>Unacknowledged cancellation returns, for immediate delivery and process-restart recovery.</summary>
	IReadOnlyList<Cn115AuctionListing> PendingCancellationReturns(int limit);

	/// <summary>Durably acknowledges a cancellation return after the main-database mail request is confirmed.</summary>
	bool MarkCancellationReturned(long listingId, long returnedAt);

	/// <summary>条件更新：只有当前仍是 status=0 才会改，返回是否真的改了（乐观并发，照官方 UPDATE ... AND status=0）。</summary>
	bool TryClose(long listingId, Cn115AuctionStatus status);

	/// <summary>补偿用：把已关的单打回在售（只有 status=Sold/Cancelled/Expired 且没人重开过才成功）。</summary>
	bool ReopenListing(long listingId, Cn115AuctionStatus from);

	/// <summary>条件扣减数量（部分购买）：只有 quantity 仍等于 before 时才改。</summary>
	bool TryReduceQuantity(long listingId, uint before, uint left, byte[] state);

	long InsertTrade(Cn115AuctionTrade trade);

	Cn115AuctionListing? ClaimListing(long listingId, long buyerCharacter, long unitPrice, long fee, long now, out Cn115AuctionTrade trade);

	Cn115AuctionPurchaseStartResult BeginPurchase(long listingId, long buyerAccount, long buyerCharacter, string operationKey, string fingerprint, long fee, long now);

	Cn115AuctionPurchase? PurchaseByOperation(string operationKey);

	Cn115AuctionPurchase? PurchaseByListing(long listingId);

	IReadOnlyList<Cn115AuctionPurchase> PendingPurchases(long now, int limit);

	bool TryAcquirePurchase(long listingId, string leaseToken, long now, int leaseSeconds);

	bool TryAcquirePurchase(long listingId, string operationKey, string leaseToken, long now, int leaseSeconds);

	bool CompletePurchase(long listingId, string leaseToken);

	bool CompletePurchase(long listingId, string operationKey, string leaseToken);

	bool FailPurchase(long listingId, string leaseToken, int reject);

	bool FailPurchase(long listingId, string operationKey, string leaseToken, int reject);

	bool TryReadReceipt(string key, out byte[] response);

	bool WriteReceipt(string key, string kind, string fingerprint, byte[] response);

	long InsertGoldOrder(Cn115GoldOrder draft);

	Cn115GoldOrder? FindGoldOrder(long orderId);

	IReadOnlyList<Cn115GoldOrder> GoldOrdersOnSale(uint goldHint, long now, int limit);

	IReadOnlyList<Cn115GoldOrder> GoldOrdersBySeller(long sellerAccount, long sellerCharacter);

	IReadOnlyList<Cn115GoldOrder> GoldOrdersDueForExpiry(long now, int limit);

	bool TryCloseGoldOrder(long orderId, Cn115AuctionStatus status);

	/// <summary>补偿用：把已关的寄售单打回在售。</summary>
	bool ReopenGoldOrder(long orderId, Cn115AuctionStatus from);
}

/// <summary>
/// 拍卖行 / 金币寄售的独立 SQLite 库。默认文件 data/auction.db，与主角色的 data/dnf115cn.db 分开：
/// 拍卖行自己的建表、索引、迁移都只落在这个文件里，主角色库结构一列都不动。
/// </summary>
public sealed partial class Cn115AuctionStore : ICn115AuctionStore, IDisposable
{
	
	private const string ListingTable = """
		CREATE TABLE IF NOT EXISTS auction_listing(
		    listing_id INTEGER PRIMARY KEY AUTOINCREMENT,
		    seller_account INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    instance_id INTEGER NOT NULL,
		    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
		    quantity INTEGER NOT NULL CHECK(quantity BETWEEN 1 AND 4294967295),
		    unit_price INTEGER NOT NULL CHECK(unit_price BETWEEN 1 AND 4294967295),
		    state BLOB NOT NULL CHECK(length(state)=212),
		    sockets BLOB NOT NULL CHECK(length(sockets)<=65536),
		    auxiliary BLOB NOT NULL CHECK(length(auxiliary)<=65536),
		    fusion BLOB NOT NULL DEFAULT X'' CHECK(length(fusion)<=262144),
		    avatar_suffix INTEGER NOT NULL DEFAULT 0 CHECK(avatar_suffix BETWEEN 0 AND 4294967295),
		    created_at INTEGER NOT NULL,
		    expires_at INTEGER NOT NULL,
		    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2,3)));
		""";

	private const string ListingIndexes = """
		CREATE INDEX IF NOT EXISTS auction_listing_on_sale ON auction_listing(status,item_id,unit_price);
		CREATE INDEX IF NOT EXISTS auction_listing_by_seller ON auction_listing(seller_character,status);
		""";

	private const string TradeTable = """
		CREATE TABLE IF NOT EXISTS auction_trade(
		    trade_id INTEGER PRIMARY KEY AUTOINCREMENT,
		    listing_id INTEGER NOT NULL,
		    item_id INTEGER NOT NULL,
		    quantity INTEGER NOT NULL CHECK(quantity>=1),
		    unit_price INTEGER NOT NULL CHECK(unit_price>=1),
		    fee INTEGER NOT NULL CHECK(fee>=0),
		    buyer_character INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    at INTEGER NOT NULL);
		CREATE INDEX IF NOT EXISTS auction_trade_by_item ON auction_trade(item_id,at);
		""";

	// 本服自有表（官方两版都没有）：幂等回执 + 金币寄售。
	private const string OwnTables = """
		CREATE TABLE IF NOT EXISTS auction_receipt(
		    operation_key TEXT PRIMARY KEY,
		    kind TEXT NOT NULL,
		    fingerprint TEXT NOT NULL,
		    response BLOB NOT NULL,
		    created_at INTEGER NOT NULL);
		CREATE TABLE IF NOT EXISTS gold_consignment(
		    order_id INTEGER PRIMARY KEY AUTOINCREMENT,
		    seller_account INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    gold INTEGER NOT NULL CHECK(gold BETWEEN 1 AND 4294967295),
		    price INTEGER NOT NULL CHECK(price BETWEEN 1 AND 2147483647),
		    created_at INTEGER NOT NULL,
		    expires_at INTEGER NOT NULL,
		    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2,3)));
		CREATE INDEX IF NOT EXISTS gold_consignment_on_sale ON gold_consignment(status,price);
		CREATE INDEX IF NOT EXISTS gold_consignment_by_seller ON gold_consignment(seller_character,status);
		CREATE TABLE IF NOT EXISTS gold_trade(
		    trade_id INTEGER PRIMARY KEY AUTOINCREMENT,
		    order_id INTEGER NOT NULL,
		    gold INTEGER NOT NULL CHECK(gold>=1),
		    price INTEGER NOT NULL CHECK(price>=1),
		    buyer_account INTEGER NOT NULL,
		    buyer_character INTEGER NOT NULL,
		    seller_account INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    at INTEGER NOT NULL);
		CREATE TABLE IF NOT EXISTS auction_expiry_returned(
		    listing_id INTEGER PRIMARY KEY,
		    returned_at INTEGER NOT NULL);
		CREATE TABLE IF NOT EXISTS auction_cancel_return(
		    listing_id INTEGER PRIMARY KEY,
		    queued_at INTEGER NOT NULL,
		    returned_at INTEGER NULL);
		CREATE TABLE IF NOT EXISTS auction_purchase(
		    listing_id INTEGER PRIMARY KEY,
		    operation_key TEXT NOT NULL UNIQUE,
		    fingerprint TEXT NOT NULL,
		    buyer_account INTEGER NOT NULL,
		    buyer_character INTEGER NOT NULL,
		    seller_account INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    gold_cost INTEGER NOT NULL CHECK(gold_cost>0),
		    seller_gold INTEGER NOT NULL CHECK(seller_gold>=0),
		    fee INTEGER NOT NULL CHECK(fee>=0),
		    created_at INTEGER NOT NULL,
		    status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1,2)),
		    reject INTEGER NOT NULL DEFAULT 0,
		    lease_until INTEGER NOT NULL DEFAULT 0,
		    lease_token TEXT NULL);
		CREATE INDEX IF NOT EXISTS auction_purchase_pending ON auction_purchase(status,lease_until,listing_id);
		-- Failed attempts remain durable replay receipts while reopened listings accept a new buyer.
		CREATE TABLE IF NOT EXISTS auction_purchase_failed(
		    operation_key TEXT PRIMARY KEY,
		    listing_id INTEGER NOT NULL,
		    fingerprint TEXT NOT NULL,
		    buyer_account INTEGER NOT NULL,
		    buyer_character INTEGER NOT NULL,
		    seller_account INTEGER NOT NULL,
		    seller_character INTEGER NOT NULL,
		    gold_cost INTEGER NOT NULL CHECK(gold_cost>0),
		    seller_gold INTEGER NOT NULL CHECK(seller_gold>=0),
		    fee INTEGER NOT NULL CHECK(fee>=0),
		    created_at INTEGER NOT NULL,
		    status INTEGER NOT NULL CHECK(status=2),
		    reject INTEGER NOT NULL,
		    lease_until INTEGER NOT NULL,
		    lease_token TEXT NULL);
		CREATE INDEX IF NOT EXISTS auction_purchase_failed_listing ON auction_purchase_failed(listing_id);
		""";

	private const string PublishOperationTable = """
		CREATE TABLE IF NOT EXISTS auction_publish_operation(
		operation_key TEXT PRIMARY KEY,
		fingerprint TEXT NOT NULL,
		listing_id INTEGER NOT NULL UNIQUE,
		created_at INTEGER NOT NULL);
		""";

	private const string FavoriteTable = """
	CREATE TABLE IF NOT EXISTS auction_favorite(
	    account_id INTEGER NOT NULL CHECK(account_id > 0),
	    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),
	    created_at INTEGER NOT NULL CHECK(created_at >= 0),
	    PRIMARY KEY(account_id, item_id)) WITHOUT ROWID;
	""";

	private const string SearchPresetTable = """
	CREATE TABLE IF NOT EXISTS auction_search_preset(
	    account_id INTEGER NOT NULL CHECK(account_id > 0),
	    category INTEGER NOT NULL CHECK(category BETWEEN 0 AND 6),
	    preset_slot INTEGER NOT NULL CHECK(preset_slot BETWEEN 0 AND 255),
	    payload BLOB NOT NULL CHECK(length(payload)=741),
	    updated_at INTEGER NOT NULL CHECK(updated_at >= 0),
	    PRIMARY KEY(account_id,category,preset_slot)) WITHOUT ROWID;

	""";

	private readonly SqliteConnectionFactory factory;

	public Cn115AuctionStore(string databasePath)
	{
		factory = new SqliteConnectionFactory(databasePath);
		Migrate();
	}

	public string DatabasePath => factory.DatabasePath;

	public SqliteConnection Open() => factory.Open();

	private void Migrate()
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;";
		command.ExecuteNonQuery();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		foreach (string script in new[] { ListingTable, ListingIndexes, TradeTable, OwnTables, PublishOperationTable, FavoriteTable, SearchPresetTable, GoldPurchaseTable, GoldReturnTable, GoldSellTable })
		{
			using SqliteCommand step = connection.CreateCommand();
			step.Transaction = transaction;
			step.CommandText = script;
			step.ExecuteNonQuery();
		}
		ValidatePurchaseArchive(connection, transaction);
		using SqliteCommand version = connection.CreateCommand();
		version.Transaction = transaction;
		version.CommandText = "CREATE TABLE IF NOT EXISTS auction_purchase_archive_version(singleton INTEGER PRIMARY KEY CHECK(singleton=1),version INTEGER NOT NULL CHECK(version=1)); INSERT OR IGNORE INTO auction_purchase_archive_version(singleton,version) VALUES(1,1); SELECT version FROM auction_purchase_archive_version WHERE singleton=1";
		if (Convert.ToInt32(version.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
			throw new InvalidDataException("Unsupported auction purchase archive version");
		transaction.Commit();
	}

	/// <summary>
	/// Persists C2S 1839 AuctionFavoritesAddWindow. The current client sender carries
	/// only one u32 item id, so the local server policy scopes favorites to account.
	/// Repeated add requests are idempotent and do not create duplicate rows.
	/// </summary>
	public bool AddFavorite(long accountId, uint itemId, long createdAt)
	{
		if (accountId <= 0 || itemId is 0 or uint.MaxValue || createdAt < 0)
			throw new ArgumentOutOfRangeException(nameof(itemId), "Invalid auction favorite key");
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "INSERT OR IGNORE INTO auction_favorite(account_id,item_id,created_at) VALUES($account,$item,$created)";
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$item", (long)itemId);
		command.Parameters.AddWithValue("$created", createdAt);
		return command.ExecuteNonQuery() == 1;
	}

	public IReadOnlyList<uint> Favorites(long accountId, int limit = 500)
	{
		if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
		if (limit is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(limit));
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id FROM auction_favorite WHERE account_id=$account ORDER BY created_at,item_id LIMIT $limit";
		command.Parameters.AddWithValue("$account", accountId);
		command.Parameters.AddWithValue("$limit", limit);
		using SqliteDataReader reader = command.ExecuteReader();
		List<uint> items = new();
		while (reader.Read()) items.Add(checked((uint)reader.GetInt64(0)));
		return items;
	}

	/// <summary>Current C2012 header is category/slot followed by one exact 741-byte client search preset.</summary>
	public bool SaveSearchPreset(long account, byte category, byte slot, ReadOnlySpan<byte> payload, long now)
		=> SaveSearchPreset(account, category, slot, payload, now, null);

	public bool SaveSearchPreset(long account, byte category, byte slot, ReadOnlySpan<byte> payload, long now, Action? ensureCurrentSelection)
	{
		// [SERVER_POLICY] Key by the two client-supplied byte selectors; do not
		// impose a smaller slot range than the current sender's u8 field.
		if (account <= 0 || category > 6 || payload.Length != 741 || now < 0)
			throw new ArgumentException("Invalid auction search preset");
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		ensureCurrentSelection?.Invoke();
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "INSERT INTO auction_search_preset(account_id,category,preset_slot,payload,updated_at) VALUES($account,$category,$slot,$payload,$now) ON CONFLICT(account_id,category,preset_slot) DO UPDATE SET payload=excluded.payload,updated_at=excluded.updated_at WHERE auction_search_preset.payload<>excluded.payload";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$category", (int)category);
		command.Parameters.AddWithValue("$slot", (int)slot);
		command.Parameters.AddWithValue("$payload", payload.ToArray());
		command.Parameters.AddWithValue("$now", now);
		bool changed = command.ExecuteNonQuery() == 1;
		ensureCurrentSelection?.Invoke();
		transaction.Commit();
		return changed;
	}

	public byte[]? SearchPreset(long account, byte category, byte slot)
	{
		if (account <= 0 || category > 6) throw new ArgumentException("Invalid auction search preset owner");
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT payload FROM auction_search_preset WHERE account_id=$account AND category=$category AND preset_slot=$slot";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$category", (int)category);
		command.Parameters.AddWithValue("$slot", (int)slot);
		return command.ExecuteScalar() is byte[] data ? data : null;
	}

	private static void ValidatePurchaseArchive(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT name,type,[notnull],pk,hidden FROM pragma_table_xinfo('auction_purchase_failed')";
		Dictionary<string, (string Type, long Required, long Primary, long Hidden)> columns = new(StringComparer.Ordinal);
		using (SqliteDataReader reader = command.ExecuteReader())
			while (reader.Read()) columns.Add(reader.GetString(0), (reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
		foreach (string name in ItemPurchaseColumns.Split(','))
		{
			bool text = name is "operation_key" or "fingerprint" or "lease_token";
			long required = name == "lease_token" ? 0 : name == "operation_key" ? 0 : 1;
			if (!columns.TryGetValue(name, out var column) || column.Type != (text ? "TEXT" : "INTEGER")
				|| column.Required != required || column.Primary != (name == "operation_key" ? 1 : 0) || column.Hidden != 0)
				throw new InvalidDataException("Incompatible auction purchase archive column: " + name);
		}
		if (columns.Count != ItemPurchaseColumns.Split(',').Length)
			throw new InvalidDataException("Unrecognized auction purchase archive columns");
		command.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='auction_purchase_failed'";
		string schema = string.Concat(((string)command.ExecuteScalar()!).Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
		foreach (string constraint in new[] { "check(gold_cost>0)", "check(seller_gold>=0)", "check(fee>=0)", "check(status=2)" })
			if (!schema.Contains(constraint, StringComparison.Ordinal))
				throw new InvalidDataException("Incompatible auction purchase archive constraints");
		// Multiple failed attempts for the same listing must remain replayable.
		// A preexisting UNIQUE listing index silently defeats that history model.
		command.CommandText = "SELECT [unique],partial FROM pragma_index_list('auction_purchase_failed') WHERE name='auction_purchase_failed_listing'";
		using (SqliteDataReader reader = command.ExecuteReader())
			if (!reader.Read() || reader.GetInt64(0) != 0 || reader.GetInt64(1) != 0 || reader.Read())
				throw new InvalidDataException("Incompatible auction purchase archive index");
		command.CommandText = "SELECT name FROM pragma_index_info('auction_purchase_failed_listing') ORDER BY seqno";
		using (SqliteDataReader reader = command.ExecuteReader())
			if (!reader.Read() || reader.GetString(0) != "listing_id" || reader.Read())
				throw new InvalidDataException("Incompatible auction purchase archive index");
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_purchase p JOIN auction_purchase_failed f ON f.operation_key=p.operation_key)";
		if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
			throw new InvalidDataException("Duplicate auction purchase operation identity across live/archive; receipts retained");
	}

	public void Dispose()
	{
		// SqliteConnectionFactory 是无状态连接工厂（Pooling=false），无需释放。
	}

	// ---------------- 挂单 ----------------

	public long InsertListing(Cn115AuctionListing draft)
	{
		ArgumentNullException.ThrowIfNull(draft);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		
		// INSERT INTO auction_listing(seller_account,seller_character,instance_id,item_id,quantity,
		//   unit_price,state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status)
		command.CommandText = """
			INSERT INTO auction_listing(seller_account,seller_character,instance_id,item_id,quantity,unit_price,state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status)
			VALUES($account,$character,$instance,$item,$quantity,$price,$state,$sockets,$auxiliary,$fusion,$suffix,$created,$expires,$status);
			SELECT last_insert_rowid();
			""";
		command.Parameters.AddWithValue("$account", draft.SellerAccount);
		command.Parameters.AddWithValue("$character", draft.SellerCharacter);
		command.Parameters.AddWithValue("$instance", draft.InstanceId);
		command.Parameters.AddWithValue("$item", (long)draft.ItemId);
		command.Parameters.AddWithValue("$quantity", (long)draft.Quantity);
		command.Parameters.AddWithValue("$price", draft.UnitPrice);
		command.Parameters.AddWithValue("$state", draft.State);
		command.Parameters.AddWithValue("$sockets", draft.Sockets);
		command.Parameters.AddWithValue("$auxiliary", draft.Auxiliary);
		command.Parameters.AddWithValue("$fusion", draft.Fusion);
		command.Parameters.AddWithValue("$suffix", (long)draft.AvatarSuffix);
		command.Parameters.AddWithValue("$created", draft.CreatedAt);
		command.Parameters.AddWithValue("$expires", draft.ExpiresAt);
		command.Parameters.AddWithValue("$status", (long)(int)Cn115AuctionStatus.OnSale);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// Creates exactly one listing for a main-database escrow operation. The mapping and listing are
	/// committed together; recovery after the insert but before outbox acknowledgement reads the
	/// existing operation and returns the same listing id.
	/// </summary>
	public Cn115AuctionListing InsertListingOnce(Cn115AuctionListing draft, string operationKey, string fingerprint)
	{
		ArgumentNullException.ThrowIfNull(draft);
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128
			|| string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length != 64
			|| draft.SellerAccount <= 0 || draft.SellerCharacter <= 0 || draft.InstanceId <= 0
			|| draft.ItemId == 0 || draft.Quantity == 0 || draft.UnitPrice <= 0 || draft.State is not { Length: 212 }
			|| draft.Sockets is null || draft.Sockets.Length > 65536 || draft.Auxiliary is null || draft.Auxiliary.Length > 65536
			|| draft.Fusion is null || draft.Fusion.Length > 262144 || draft.CreatedAt < 0 || draft.ExpiresAt <= draft.CreatedAt)
			throw new ArgumentException("Invalid idempotent auction listing");

		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		long? existingId = null;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT listing_id,fingerprint FROM auction_publish_operation WHERE operation_key=$key";
			read.Parameters.AddWithValue("$key", operationKey);
			using SqliteDataReader reader = read.ExecuteReader();
			if (reader.Read())
			{
				existingId = reader.GetInt64(0);
				if (!string.Equals(reader.GetString(1), fingerprint, StringComparison.Ordinal))
					throw new InvalidDataException("Auction publish operation key reused with a different listing fingerprint");
			}
		}
		if (existingId.HasValue)
		{
			using SqliteCommand readListing = connection.CreateCommand();
			readListing.Transaction = transaction;
			readListing.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE listing_id=$id";
			readListing.Parameters.AddWithValue("$id", existingId.Value);
			using SqliteDataReader reader = readListing.ExecuteReader();
			if (!reader.Read())
				throw new InvalidDataException("Auction publish operation points to a missing listing");
			Cn115AuctionListing prior = ReadListing(reader);
			reader.Close();
			transaction.Commit();
			return prior;
		}

		long listingId;
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO auction_listing(seller_account,seller_character,instance_id,item_id,quantity,unit_price,state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status)
				VALUES($account,$character,$instance,$item,$quantity,$price,$state,$sockets,$auxiliary,$fusion,$suffix,$created,$expires,$status);
				SELECT last_insert_rowid();
				""";
			BindListing(insert, draft);
			insert.Parameters.AddWithValue("$status", (long)(int)Cn115AuctionStatus.OnSale);
			listingId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
		}
		using (SqliteCommand insertOperation = connection.CreateCommand())
		{
			insertOperation.Transaction = transaction;
			insertOperation.CommandText = "INSERT INTO auction_publish_operation(operation_key,fingerprint,listing_id,created_at) VALUES($key,$fingerprint,$listing,$created)";
			insertOperation.Parameters.AddWithValue("$key", operationKey);
			insertOperation.Parameters.AddWithValue("$fingerprint", fingerprint);
			insertOperation.Parameters.AddWithValue("$listing", listingId);
			insertOperation.Parameters.AddWithValue("$created", draft.CreatedAt);
			insertOperation.ExecuteNonQuery();
		}
		transaction.Commit();
		return draft with { ListingId = listingId, Status = (int)Cn115AuctionStatus.OnSale };
	}

	private static void BindListing(SqliteCommand command, Cn115AuctionListing draft)
	{
		command.Parameters.AddWithValue("$account", draft.SellerAccount);
		command.Parameters.AddWithValue("$character", draft.SellerCharacter);
		command.Parameters.AddWithValue("$instance", draft.InstanceId);
		command.Parameters.AddWithValue("$item", (long)draft.ItemId);
		command.Parameters.AddWithValue("$quantity", (long)draft.Quantity);
		command.Parameters.AddWithValue("$price", draft.UnitPrice);
		command.Parameters.AddWithValue("$state", draft.State);
		command.Parameters.AddWithValue("$sockets", draft.Sockets);
		command.Parameters.AddWithValue("$auxiliary", draft.Auxiliary);
		command.Parameters.AddWithValue("$fusion", draft.Fusion);
		command.Parameters.AddWithValue("$suffix", (long)draft.AvatarSuffix);
		command.Parameters.AddWithValue("$created", draft.CreatedAt);
		command.Parameters.AddWithValue("$expires", draft.ExpiresAt);
	}

	private const string ListingColumns =
		"listing_id,seller_account,seller_character,instance_id,item_id,quantity,unit_price,state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status";

	public Cn115AuctionListing? FindListing(long listingId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE listing_id=$id";
		command.Parameters.AddWithValue("$id", listingId);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read() ? ReadListing(reader) : null;
	}

	/// <summary>我的挂单：官方 "SELECT ... WHERE seller_account=$a AND seller_character=$c"。</summary>
	public IReadOnlyList<Cn115AuctionListing> ListingsBySeller(long sellerAccount, long sellerCharacter)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE seller_account=$a AND seller_character=$c ORDER BY listing_id DESC";
		command.Parameters.AddWithValue("$a", sellerAccount);
		command.Parameters.AddWithValue("$c", sellerCharacter);
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionListing> rows = new List<Cn115AuctionListing>();
		while (reader.Read())
		{
			rows.Add(ReadListing(reader));
		}
		return rows;
	}

	/// <summary>
	/// 检索在售挂单。官方两段拼接：
	///   " FROM auction_listing WHERE status=0 AND expires_at&gt;$now"
	///   " ORDER BY unit_price,listing_id LIMIT $limit"
	/// 也就是「单价升序 + 挂单号升序」的分页顺序，这里原样保留。
	/// </summary>
	public IReadOnlyList<Cn115AuctionListing> SearchOnSale(uint? itemId, long minPrice, long maxPrice, int limit, long now)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE status=0 AND expires_at>$now"
			+ (itemId.HasValue ? " AND item_id=$item" : string.Empty)
			+ " AND unit_price BETWEEN $min AND $max ORDER BY unit_price,listing_id LIMIT $limit";
		command.Parameters.AddWithValue("$now", now);
		if (itemId.HasValue)
		{
			command.Parameters.AddWithValue("$item", (long)itemId.Value);
		}
		command.Parameters.AddWithValue("$min", minPrice);
		command.Parameters.AddWithValue("$max", maxPrice);
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionListing> rows = new List<Cn115AuctionListing>();
		while (reader.Read())
		{
			rows.Add(ReadListing(reader));
		}
		return rows;
	}

	/// <summary>官方 "SELECT count(*) FROM auction_listing WHERE seller_character=$c AND status=0"（上架位上限判定）。</summary>
	public long CountOnSale(long sellerCharacter)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM auction_listing WHERE seller_character=$c AND status=0";
		command.Parameters.AddWithValue("$c", sellerCharacter);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	/// <summary>官方到期扫描 "SELECT ... WHERE status=0 AND expires_at&lt;=$now ORDER BY ex[pires_at] "。</summary>
	public IReadOnlyList<Cn115AuctionListing> DueForExpiry(long now, int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE status=0 AND expires_at<=$now ORDER BY expires_at,listing_id LIMIT $limit";
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionListing> rows = new List<Cn115AuctionListing>();
		while (reader.Read())
		{
			rows.Add(ReadListing(reader));
		}
		return rows;
	}

	public IReadOnlyList<Cn115AuctionListing> PendingExpiryReturns(int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ListingColumns} FROM auction_listing l WHERE l.status=3 AND NOT EXISTS(SELECT 1 FROM auction_expiry_returned r WHERE r.listing_id=l.listing_id) ORDER BY l.expires_at,l.listing_id LIMIT $limit";
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionListing> rows = new List<Cn115AuctionListing>();
		while (reader.Read())
		{
			rows.Add(ReadListing(reader));
		}
		return rows;
	}

	public bool MarkExpiryReturned(long listingId, long returnedAt)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "INSERT OR IGNORE INTO auction_expiry_returned(listing_id,returned_at) SELECT $id,$at WHERE EXISTS(SELECT 1 FROM auction_listing WHERE listing_id=$id AND status=3)";
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$at", returnedAt);
		command.ExecuteNonQuery();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_expiry_returned WHERE listing_id=$id)";
		bool acknowledged = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
		if (acknowledged)
		{
			transaction.Commit();
		}
		return acknowledged;
	}

	/// <summary>
	/// Cancellation is an asset-return operation: the status transition and outbox insert must
	/// share one auction-database transaction. Replays by the owner are accepted while the
	/// cancellation outbox row exists (including after acknowledgement); other terminal states
	/// cannot create a return.
	/// </summary>
	public bool TryQueueCancellationReturn(long listingId, long sellerAccount, long sellerCharacter, long queuedAt)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		int status;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT seller_account,seller_character,status FROM auction_listing WHERE listing_id=$id";
			read.Parameters.AddWithValue("$id", listingId);
			using SqliteDataReader reader = read.ExecuteReader();
			if (!reader.Read() || reader.GetInt64(0) != sellerAccount || reader.GetInt64(1) != sellerCharacter)
			{
				transaction.Rollback();
				return false;
			}
			status = reader.GetInt32(2);
		}

		if (status == (int)Cn115AuctionStatus.OnSale)
		{
			using SqliteCommand close = connection.CreateCommand();
			close.Transaction = transaction;
			close.CommandText = "UPDATE auction_listing SET status=2 WHERE listing_id=$id AND status=0";
			close.Parameters.AddWithValue("$id", listingId);
			if (close.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return false;
			}
			using SqliteCommand enqueue = connection.CreateCommand();
			enqueue.Transaction = transaction;
			enqueue.CommandText = "INSERT INTO auction_cancel_return(listing_id,queued_at,returned_at) VALUES($id,$queued,NULL)";
			enqueue.Parameters.AddWithValue("$id", listingId);
			enqueue.Parameters.AddWithValue("$queued", queuedAt);
			enqueue.ExecuteNonQuery();
			transaction.Commit();
			return true;
		}

		if (status == (int)Cn115AuctionStatus.Cancelled)
		{
			using SqliteCommand exists = connection.CreateCommand();
			exists.Transaction = transaction;
			exists.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_cancel_return WHERE listing_id=$id)";
			exists.Parameters.AddWithValue("$id", listingId);
			bool queued = Convert.ToInt32(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
			if (queued)
			{
				transaction.Commit();
				return true;
			}
		}

		transaction.Rollback();
		return false;
	}

	public IReadOnlyList<Cn115AuctionListing> PendingCancellationReturns(int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT l.{ListingColumns.Replace(",", ",l.", StringComparison.Ordinal)} FROM auction_listing l JOIN auction_cancel_return r ON r.listing_id=l.listing_id WHERE l.status=2 AND r.returned_at IS NULL ORDER BY r.queued_at,r.listing_id LIMIT $limit";
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionListing> rows = new List<Cn115AuctionListing>();
		while (reader.Read())
		{
			rows.Add(ReadListing(reader));
		}
		return rows;
	}

	public bool MarkCancellationReturned(long listingId, long returnedAt)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "UPDATE auction_cancel_return SET returned_at=$at WHERE listing_id=$id AND returned_at IS NULL AND EXISTS(SELECT 1 FROM auction_listing WHERE listing_id=$id AND status=2)";
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$at", returnedAt);
		command.ExecuteNonQuery();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_cancel_return WHERE listing_id=$id AND returned_at IS NOT NULL AND EXISTS(SELECT 1 FROM auction_listing WHERE listing_id=$id AND status=2))";
		bool acknowledged = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
		if (acknowledged)
		{
			transaction.Commit();
		}
		return acknowledged;
	}

	/// <summary>
	/// 官方 "UPDATE auction_listing SET status=$status WHERE listing_id=$id AND status=0"。
	/// 返回 false = 这一行已经不是「在售」，调用方不得再投递物品/金币。
	/// </summary>
	public bool TryClose(long listingId, Cn115AuctionStatus status)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE auction_listing SET status=$status WHERE listing_id=$id AND status=0";
		command.Parameters.AddWithValue("$status", (long)(int)status);
		command.Parameters.AddWithValue("$id", listingId);
		return command.ExecuteNonQuery() == 1;
	}

	/// <summary>补偿：把刚刚关掉、但后续投递失败的挂单打回在售。带上 from 约束，避免误改别人的状态。</summary>
	public bool ReopenListing(long listingId, Cn115AuctionStatus from)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE auction_listing SET status=0 WHERE listing_id=$id AND status=$from";
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$from", (long)(int)from);
		return command.ExecuteNonQuery() == 1;
	}

	/// <summary>
	/// 官方 "UPDATE auction_listing SET quantity=$left,state=$state WHERE listing_id=$id AND status=0 AND quantity=$before"。
	/// </summary>
	public bool TryReduceQuantity(long listingId, uint before, uint left, byte[] state)
	{
		ArgumentNullException.ThrowIfNull(state);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE auction_listing SET quantity=$left,state=$state WHERE listing_id=$id AND status=0 AND quantity=$before";
		command.Parameters.AddWithValue("$left", (long)left);
		command.Parameters.AddWithValue("$state", state);
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$before", (long)before);
		return command.ExecuteNonQuery() == 1;
	}

	public long InsertTrade(Cn115AuctionTrade trade)
	{
		ArgumentNullException.ThrowIfNull(trade);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		// 官方：INSERT INTO auction_trade(listing_id,item_id,quantity,unit_price,fee,buyer_character,seller_character,at)
		//        VALUES($id,$item,$count,$price,$fee,$c,$seller,$now)
		command.CommandText = """
			INSERT INTO auction_trade(listing_id,item_id,quantity,unit_price,fee,buyer_character,seller_character,at)
			VALUES($id,$item,$count,$price,$fee,$c,$seller,$now);
			SELECT last_insert_rowid();
			""";
		command.Parameters.AddWithValue("$id", trade.ListingId);
		command.Parameters.AddWithValue("$item", (long)trade.ItemId);
		command.Parameters.AddWithValue("$count", (long)trade.Quantity);
		command.Parameters.AddWithValue("$price", trade.UnitPrice);
		command.Parameters.AddWithValue("$fee", trade.Fee);
		command.Parameters.AddWithValue("$c", trade.BuyerCharacter);
		command.Parameters.AddWithValue("$seller", trade.SellerCharacter);
		command.Parameters.AddWithValue("$now", trade.At);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// 成交落库的唯一入口：单事务内「条件关单（或条件扣数量）+ 写流水」。
	/// 抢不到行就返回 null，调用方一个物品、一个金币都不许动。
	/// </summary>
	public Cn115AuctionListing? ClaimListing(long listingId, long buyerCharacter, long unitPrice, long fee, long now, out Cn115AuctionTrade trade)
	{
		trade = null!;
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		Cn115AuctionListing? current;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE listing_id=$id AND status=0";
			read.Parameters.AddWithValue("$id", listingId);
			using SqliteDataReader reader = read.ExecuteReader();
			current = reader.Read() ? ReadListing(reader) : null;
		}
		if (current == null || current.UnitPrice != unitPrice || current.ExpiresAt <= now)
		{
			transaction.Rollback();
			return null;
		}
		using (SqliteCommand close = connection.CreateCommand())
		{
			close.Transaction = transaction;
			close.CommandText = "UPDATE auction_listing SET status=$status WHERE listing_id=$id AND status=0";
			close.Parameters.AddWithValue("$status", (long)(int)Cn115AuctionStatus.Sold);
			close.Parameters.AddWithValue("$id", listingId);
			if (close.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return null;
			}
		}
		trade = new Cn115AuctionTrade(0L, current.ListingId, current.ItemId, current.Quantity, current.UnitPrice, fee, buyerCharacter, current.SellerCharacter, now);
		long tradeId;
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO auction_trade(listing_id,item_id,quantity,unit_price,fee,buyer_character,seller_character,at)
				VALUES($id,$item,$count,$price,$fee,$c,$seller,$now);
				SELECT last_insert_rowid();
				""";
			insert.Parameters.AddWithValue("$id", trade.ListingId);
			insert.Parameters.AddWithValue("$item", (long)trade.ItemId);
			insert.Parameters.AddWithValue("$count", (long)trade.Quantity);
			insert.Parameters.AddWithValue("$price", trade.UnitPrice);
			insert.Parameters.AddWithValue("$fee", trade.Fee);
			insert.Parameters.AddWithValue("$c", trade.BuyerCharacter);
			insert.Parameters.AddWithValue("$seller", trade.SellerCharacter);
			insert.Parameters.AddWithValue("$now", trade.At);
			tradeId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
		}
		transaction.Commit();
		trade = trade with { TradeId = tradeId };
		return current;
	}

	private const string ItemPurchaseColumns = "listing_id,operation_key,fingerprint,buyer_account,buyer_character,seller_account,seller_character,gold_cost,seller_gold,fee,created_at,status,reject,lease_until,lease_token";

	/// <summary>
	/// Atomically closes a listing, inserts its trade, and writes a durable purchase journal row.
	/// The caller must settle the main-database debit/mail transaction before acknowledging this row.
	/// </summary>
	public Cn115AuctionPurchaseStartResult BeginPurchase(long listingId, long buyerAccount, long buyerCharacter, string operationKey, string fingerprint, long fee, long now)
	{
		if (listingId <= 0 || buyerAccount <= 0 || buyerCharacter <= 0 || string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128 || string.IsNullOrWhiteSpace(fingerprint) || fee < 0 || now < 0)
		{
			throw new ArgumentException("Invalid auction purchase journal request");
		}
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		Cn115AuctionPurchase? prior = null;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE operation_key=$key UNION ALL SELECT {ItemPurchaseColumns} FROM auction_purchase_failed WHERE operation_key=$key";
			read.Parameters.AddWithValue("$key", operationKey);
			using SqliteDataReader reader = read.ExecuteReader();
			if (reader.Read()) prior = ReadItemPurchase(reader);
			if (reader.Read()) throw new InvalidDataException("Duplicate auction purchase operation identity across live/archive; receipts retained");
		}
		if (prior is not null)
		{
			if (!string.Equals(prior.Fingerprint, fingerprint, StringComparison.Ordinal))
			{
				transaction.Rollback();
				return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.RequestConflict, prior, FindListing(listingId));
			}
			transaction.Commit();
			Cn115AuctionListing? priorListing = FindListing(prior.ListingId);
			return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.Existing, prior, priorListing);
		}

		Cn115AuctionListing? listing;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = $"SELECT {ListingColumns} FROM auction_listing WHERE listing_id=$id";
			read.Parameters.AddWithValue("$id", listingId);
			using SqliteDataReader reader = read.ExecuteReader();
			listing = reader.Read() ? ReadListing(reader) : null;
		}
		if (listing is null)
		{
			transaction.Rollback();
			return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.ListingMissing, null, null);
		}
		if (listing.SellerAccount == buyerAccount && listing.SellerCharacter == buyerCharacter)
		{
			transaction.Rollback();
			return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.NotOwner, null, listing);
		}
		if (!listing.OnSale || listing.ExpiresAt <= now)
		{
			transaction.Rollback();
			return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.ListingClosed, null, listing);
		}
		long total = listing.TotalPrice;
		if (fee < 0 || fee >= total)
		{
			transaction.Rollback();
			throw new ArgumentOutOfRangeException(nameof(fee));
		}
		// FailPurchase reopens the listing but its failed receipt must remain replayable.
		// Archive only that terminal attempt and free the per-listing active slot in this
		// same transaction; any later insert/commit failure rolls the whole admission back.
		using (SqliteCommand archive = connection.CreateCommand())
		{
			archive.Transaction = transaction;
			archive.Parameters.AddWithValue("$id", listingId);
			archive.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_purchase WHERE listing_id=$id AND status=2)";
			if (Convert.ToInt32(archive.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
			{
				ValidatePurchaseArchive(connection, transaction);
				// Do not silently discard deployment-specific receipt metadata when upgrading.
				archive.CommandText = "SELECT name FROM pragma_table_xinfo('auction_purchase')";
				List<string> columns = new();
				using (SqliteDataReader schema = archive.ExecuteReader())
					while (schema.Read()) columns.Add(schema.GetString(0));
				if (!columns.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(
					ItemPurchaseColumns.Split(',').OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal))
					throw new InvalidDataException("Auction purchase schema has unrecognized receipt columns; failed attempt retained");
			}
			archive.CommandText = $"INSERT INTO auction_purchase_failed({ItemPurchaseColumns}) SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE listing_id=$id AND status=2";
			archive.ExecuteNonQuery();
			archive.CommandText = "DELETE FROM auction_purchase WHERE listing_id=$id AND status=2";
			archive.ExecuteNonQuery();
		}
		using (SqliteCommand close = connection.CreateCommand())
		{
			close.Transaction = transaction;
			close.CommandText = "UPDATE auction_listing SET status=1 WHERE listing_id=$id AND status=0 AND expires_at>$now";
			close.Parameters.AddWithValue("$id", listingId);
			close.Parameters.AddWithValue("$now", now);
			if (close.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.ListingClosed, null, listing);
			}
		}
		long sellerGold = total - fee;
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO auction_trade(listing_id,item_id,quantity,unit_price,fee,buyer_character,seller_character,at) VALUES($id,$item,$quantity,$price,$fee,$buyer,$seller,$at)";
			insert.Parameters.AddWithValue("$id", listingId);
			insert.Parameters.AddWithValue("$item", (long)listing.ItemId);
			insert.Parameters.AddWithValue("$quantity", (long)listing.Quantity);
			insert.Parameters.AddWithValue("$price", listing.UnitPrice);
			insert.Parameters.AddWithValue("$fee", fee);
			insert.Parameters.AddWithValue("$buyer", buyerCharacter);
			insert.Parameters.AddWithValue("$seller", listing.SellerCharacter);
			insert.Parameters.AddWithValue("$at", now);
			insert.ExecuteNonQuery();
		}
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO auction_purchase(listing_id,operation_key,fingerprint,buyer_account,buyer_character,seller_account,seller_character,gold_cost,seller_gold,fee,created_at,status,reject,lease_until,lease_token) VALUES($id,$key,$fingerprint,$buyerAccount,$buyerCharacter,$sellerAccount,$sellerCharacter,$cost,$sellerGold,$fee,$created,0,0,0,NULL)";
			insert.Parameters.AddWithValue("$id", listingId);
			insert.Parameters.AddWithValue("$key", operationKey);
			insert.Parameters.AddWithValue("$fingerprint", fingerprint);
			insert.Parameters.AddWithValue("$buyerAccount", buyerAccount);
			insert.Parameters.AddWithValue("$buyerCharacter", buyerCharacter);
			insert.Parameters.AddWithValue("$sellerAccount", listing.SellerAccount);
			insert.Parameters.AddWithValue("$sellerCharacter", listing.SellerCharacter);
			insert.Parameters.AddWithValue("$cost", total);
			insert.Parameters.AddWithValue("$sellerGold", sellerGold);
			insert.Parameters.AddWithValue("$fee", fee);
			insert.Parameters.AddWithValue("$created", now);
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
		var purchase = new Cn115AuctionPurchase(listingId, operationKey, fingerprint, buyerAccount, buyerCharacter, listing.SellerAccount, listing.SellerCharacter, total, sellerGold, fee, now, 0, 0, 0, null);
		return new Cn115AuctionPurchaseStartResult(Cn115AuctionPurchaseStart.Started, purchase, listing with { Status = (int)Cn115AuctionStatus.Sold });
	}

	public Cn115AuctionPurchase? PurchaseByOperation(string operationKey)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE operation_key=$key UNION ALL SELECT {ItemPurchaseColumns} FROM auction_purchase_failed WHERE operation_key=$key";
		command.Parameters.AddWithValue("$key", operationKey);
		using SqliteDataReader reader = command.ExecuteReader();
		Cn115AuctionPurchase? purchase = reader.Read() ? ReadItemPurchase(reader) : null;
		if (reader.Read()) throw new InvalidDataException("Duplicate auction purchase operation identity across live/archive; receipts retained");
		return purchase;
	}

	public Cn115AuctionPurchase? PurchaseByListing(long listingId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE listing_id=$id";
		command.Parameters.AddWithValue("$id", listingId);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read() ? ReadItemPurchase(reader) : null;
	}

	public IReadOnlyList<Cn115AuctionPurchase> PendingPurchases(long now, int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = $"SELECT {ItemPurchaseColumns} FROM auction_purchase WHERE status=0 AND lease_until<=$now ORDER BY created_at,listing_id LIMIT $limit";
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115AuctionPurchase> rows = new();
		while (reader.Read()) rows.Add(ReadItemPurchase(reader));
		return rows;
	}

	public bool TryAcquirePurchase(long listingId, string leaseToken, long now, int leaseSeconds)
	{
		Cn115AuctionPurchase? current = PurchaseByListing(listingId);
		return current is not null && TryAcquirePurchase(listingId, current.OperationKey, leaseToken, now, leaseSeconds);
	}

	public bool TryAcquirePurchase(long listingId, string operationKey, string leaseToken, long now, int leaseSeconds)
	{
		if (listingId <= 0 || string.IsNullOrWhiteSpace(leaseToken) || leaseToken.Length > 64 || now < 0 || leaseSeconds < 1 || leaseSeconds > 3600) throw new ArgumentException("Invalid auction purchase lease");
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "UPDATE auction_purchase SET lease_token=$token,lease_until=$until WHERE listing_id=$id AND operation_key=$operation AND status=0 AND lease_until<=$now";
		command.Parameters.AddWithValue("$token", leaseToken);
		command.Parameters.AddWithValue("$until", checked(now + leaseSeconds));
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$operation", operationKey);
		command.Parameters.AddWithValue("$now", now);
		bool acquired = command.ExecuteNonQuery() == 1;
		transaction.Commit();
		return acquired;
	}

	public bool CompletePurchase(long listingId, string leaseToken)
	{
		Cn115AuctionPurchase? current = PurchaseByListing(listingId);
		return current is not null && CompletePurchase(listingId, current.OperationKey, leaseToken);
	}

	public bool CompletePurchase(long listingId, string operationKey, string leaseToken)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE auction_purchase SET status=1,reject=0,lease_until=0,lease_token=NULL WHERE listing_id=$id AND operation_key=$operation AND status=0 AND lease_token=$token";
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$operation", operationKey);
		command.Parameters.AddWithValue("$token", leaseToken);
		return command.ExecuteNonQuery() == 1;
	}

	public bool FailPurchase(long listingId, string leaseToken, int reject)
	{
		Cn115AuctionPurchase? current = PurchaseByListing(listingId);
		return current is not null && FailPurchase(listingId, current.OperationKey, leaseToken, reject);
	}

	public bool FailPurchase(long listingId, string operationKey, string leaseToken, int reject)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT buyer_character,created_at FROM auction_purchase WHERE listing_id=$id AND operation_key=$operation AND status=0 AND lease_token=$token";
		command.Parameters.AddWithValue("$id", listingId);
		command.Parameters.AddWithValue("$operation", operationKey);
		command.Parameters.AddWithValue("$token", leaseToken);
		long buyer;
		long at;
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return false;
			buyer = reader.GetInt64(0);
			at = reader.GetInt64(1);
		}
		command.CommandText = "DELETE FROM auction_trade WHERE listing_id=$id AND buyer_character=$buyer AND at=$at";
		command.Parameters.AddWithValue("$buyer", buyer);
		command.Parameters.AddWithValue("$at", at);
		if (command.ExecuteNonQuery() != 1) return false;
		command.CommandText = "UPDATE auction_listing SET status=0 WHERE listing_id=$id AND status=1";
		if (command.ExecuteNonQuery() != 1) return false;
		command.CommandText = "UPDATE auction_purchase SET status=2,reject=$reject,lease_until=0,lease_token=NULL WHERE listing_id=$id AND operation_key=$operation AND status=0 AND lease_token=$token";
		command.Parameters.AddWithValue("$reject", reject);
		if (command.ExecuteNonQuery() != 1) return false;
		transaction.Commit();
		return true;
	}

	private static Cn115AuctionPurchase ReadItemPurchase(SqliteDataReader reader) => new(
		reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5),
		reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8), reader.GetInt64(9), reader.GetInt64(10), reader.GetInt32(11),
		reader.GetInt32(12), reader.GetInt64(13), reader.IsDBNull(14) ? null : reader.GetString(14));

	// ---------------- 幂等回执 ----------------

	public bool TryReadReceipt(string key, out byte[] response)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT response FROM auction_receipt WHERE operation_key=$key";
		command.Parameters.AddWithValue("$key", key);
		object? value = command.ExecuteScalar();
		response = value as byte[] ?? Array.Empty<byte>();
		return value is byte[];
	}

	public bool WriteReceipt(string key, string kind, string fingerprint, byte[] response)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO auction_receipt(operation_key,kind,fingerprint,response,created_at)
			VALUES($key,$kind,$fingerprint,$response,$now)
			ON CONFLICT(operation_key) DO NOTHING
			""";
		command.Parameters.AddWithValue("$key", key);
		command.Parameters.AddWithValue("$kind", kind);
		command.Parameters.AddWithValue("$fingerprint", fingerprint);
		command.Parameters.AddWithValue("$response", response);
		command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		return command.ExecuteNonQuery() == 1;
	}

	// ---------------- 金币寄售（本服扩展） ----------------

	public long InsertGoldOrder(Cn115GoldOrder draft)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO gold_consignment(seller_account,seller_character,gold,price,created_at,expires_at,status)
			VALUES($account,$character,$gold,$price,$created,$expires,0);
			SELECT last_insert_rowid();
			""";
		command.Parameters.AddWithValue("$account", draft.SellerAccount);
		command.Parameters.AddWithValue("$character", draft.SellerCharacter);
		command.Parameters.AddWithValue("$gold", draft.Gold);
		command.Parameters.AddWithValue("$price", draft.Price);
		command.Parameters.AddWithValue("$created", draft.CreatedAt);
		command.Parameters.AddWithValue("$expires", draft.ExpiresAt);
		return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	public Cn115GoldOrder? FindGoldOrder(long orderId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment WHERE order_id=$id";
		command.Parameters.AddWithValue("$id", orderId);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read() ? ReadGoldOrder(reader) : null;
	}

	public IReadOnlyList<Cn115GoldOrder> GoldOrdersOnSale(uint goldHint, long now, int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment "
			+ "WHERE status=0 AND expires_at>$now AND ($gold=0 OR gold=$gold) ORDER BY price,gold DESC,order_id LIMIT $limit";
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$gold", (long)goldHint);
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 200));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115GoldOrder> rows = new List<Cn115GoldOrder>();
		while (reader.Read())
		{
			rows.Add(ReadGoldOrder(reader));
		}
		return rows;
	}

	public IReadOnlyList<Cn115GoldOrder> GoldOrdersBySeller(long sellerAccount, long sellerCharacter)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment "
			+ "WHERE seller_account=$a AND seller_character=$c ORDER BY order_id DESC";
		command.Parameters.AddWithValue("$a", sellerAccount);
		command.Parameters.AddWithValue("$c", sellerCharacter);
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115GoldOrder> rows = new List<Cn115GoldOrder>();
		while (reader.Read())
		{
			rows.Add(ReadGoldOrder(reader));
		}
		return rows;
	}

	public IReadOnlyList<Cn115GoldOrder> GoldOrdersDueForExpiry(long now, int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT order_id,seller_account,seller_character,gold,price,created_at,expires_at,status FROM gold_consignment "
			+ "WHERE status=0 AND expires_at<=$now ORDER BY expires_at,order_id LIMIT $limit";
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115GoldOrder> rows = new List<Cn115GoldOrder>();
		while (reader.Read())
		{
			rows.Add(ReadGoldOrder(reader));
		}
		return rows;
	}

	public bool TryCloseGoldOrder(long orderId, Cn115AuctionStatus status)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE gold_consignment SET status=$status WHERE order_id=$id AND status=0";
		command.Parameters.AddWithValue("$status", (long)(int)status);
		command.Parameters.AddWithValue("$id", orderId);
		return command.ExecuteNonQuery() == 1;
	}

	public bool ReopenGoldOrder(long orderId, Cn115AuctionStatus from)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE gold_consignment SET status=0 WHERE order_id=$id AND status=$from AND NOT EXISTS(SELECT 1 FROM gold_return_journal WHERE order_id=$id)";
		command.Parameters.AddWithValue("$id", orderId);
		command.Parameters.AddWithValue("$from", (long)(int)from);
		return command.ExecuteNonQuery() == 1;
	}

	private static Cn115AuctionListing ReadListing(SqliteDataReader reader) =>
		new Cn115AuctionListing(
			reader.GetInt64(0),
			reader.GetInt64(1),
			reader.GetInt64(2),
			reader.GetInt64(3),
			(uint)reader.GetInt64(4),
			(uint)reader.GetInt64(5),
			reader.GetInt64(6),
			(byte[])reader.GetValue(7),
			(byte[])reader.GetValue(8),
			(byte[])reader.GetValue(9),
			(byte[])reader.GetValue(10),
			(uint)reader.GetInt64(11),
			reader.GetInt64(12),
			reader.GetInt64(13),
			reader.GetInt32(14));

	private static Cn115GoldOrder ReadGoldOrder(SqliteDataReader reader) =>
		new Cn115GoldOrder(
			reader.GetInt64(0),
			reader.GetInt64(1),
			reader.GetInt64(2),
			reader.GetInt64(3),
			reader.GetInt64(4),
			reader.GetInt64(5),
			reader.GetInt64(6),
			reader.GetInt32(7));
}
