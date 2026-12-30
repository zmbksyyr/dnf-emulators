using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;



















public sealed class Cn115RobotTrade(Cn115RobotTradeStore store, TimeProvider? clock = null)
{
	
	public const int MaxListingsPerStall = 40;

	public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

	public Cn115RobotTradeResult Open(long account, long character, string title, string operationKey)
	{
		if (!ValidKey(operationKey))
		{
			return Cn115RobotTradeResult.Refused("缺少请求 ID。");
		}
		if (string.IsNullOrWhiteSpace(title) || title.Length > 64)
		{
			return Cn115RobotTradeResult.Refused("摆摊名称无效。");
		}
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		string stall = $"{character}:{operationKey}";
		if (!store.OpenStall(stall, account, character, title, now))
		{
			return Cn115RobotTradeResult.Refused("摆摊失败，请重试。");
		}
		return Cn115RobotTradeResult.Opened(stall);
	}

	/// <summary>上架：把一件已确认归属的实例挂到摊位上。实例快照必须完整（state 212B）。</summary>
	public Cn115RobotTradeResult List(long character, string stall, Cn115RobotTradeItem item, long priceGold, string operationKey)
	{
		if (!ValidKey(operationKey))
		{
			return Cn115RobotTradeResult.Refused("缺少请求 ID。");
		}
		if (item == null || item.Item == 0 || item.Item == uint.MaxValue || item.State.Length != 212)
		{
			return Cn115RobotTradeResult.Refused("物品已变化或不属于角色。");
		}
		if (priceGold <= 0 || priceGold > uint.MaxValue)
		{
			return Cn115RobotTradeResult.Refused("价格无效。");
		}
		Cn115RobotTradeStall? owner = store.FindStall(stall);
		if (owner == null || owner.Character != character || owner.ClosedAt != 0)
		{
			return Cn115RobotTradeResult.Refused("摊位不存在或已关闭。");
		}
		if (store.CountListings(stall) >= MaxListingsPerStall)
		{
			return Cn115RobotTradeResult.Refused("摊位已满。");
		}
		long seq = store.List(stall, item, priceGold);
		return seq <= 0 ? Cn115RobotTradeResult.Refused("上架失败。") : Cn115RobotTradeResult.Listed(seq);
	}

	public Cn115RobotTradeResult Unlist(long character, string stall, long seq)
	{
		Cn115RobotTradeStall? owner = store.FindStall(stall);
		if (owner == null || owner.Character != character)
		{
			return Cn115RobotTradeResult.Refused("摊位不存在或已关闭。");
		}
		return store.Unlist(stall, seq)
			? Cn115RobotTradeResult.Unlisted(seq)
			: Cn115RobotTradeResult.Refused("该商品已变化，请刷新。");
	}

	public Cn115RobotTradeResult Close(long character, string stall)
	{
		Cn115RobotTradeStall? owner = store.FindStall(stall);
		if (owner == null || owner.Character != character)
		{
			return Cn115RobotTradeResult.Refused("摊位不存在或已关闭。");
		}
		IReadOnlyList<Cn115RobotTradeListing> remaining = store.Listings(stall);
		store.Close(stall, Clock.GetUtcNow().ToUnixTimeSeconds());
		return Cn115RobotTradeResult.Closed(remaining);
	}

	public IReadOnlyList<Cn115RobotTradeListing> Browse(uint item)
	{
		return store.Browse(item);
	}

	/// <summary>
	/// 购买：买家的金币 → 卖家的金币，卖家的实例 → 买家（落到调用方给的 address），一个事务里完成。
	/// 幂等键 (account, operationKey)；重放返回 1，键冲突返回 2，绝不二次扣款/二次搬物品。
	/// </summary>
	public Cn115RobotTradeResult Buy(
		long buyerAccount,
		long buyerCharacter,
		string stall,
		long seq,
		byte toSpace,
		short toSlot,
		Cn115RobotTradeFee fee,
		string operationKey)
	{
		if (!ValidKey(operationKey))
		{
			return Cn115RobotTradeResult.Refused("缺少请求 ID。");
		}
		if (toSlot < 0)
		{
			return Cn115RobotTradeResult.Refused("目标格子无效。");
		}
		fee ??= Cn115RobotTradeFee.None;
		// 幂等判定必须在「查在售行」之前：成交后行会被删掉，先查行会把重放误判成「商品已变化」。
		string fingerprint = Fingerprint(buyerAccount, buyerCharacter, stall, seq, toSpace, toSlot);
		string? previous = store.Receipt(buyerAccount, operationKey);
		if (previous != null)
		{
			return string.Equals(previous, fingerprint, StringComparison.Ordinal)
				? new Cn115RobotTradeResult(Cn115RobotTradeStatus.Replayed, null, stall, seq, null, 0)
				: new Cn115RobotTradeResult(Cn115RobotTradeStatus.KeyConflict, "缺少请求凭证，请刷新。", stall, seq, null, 0);
		}
		Cn115RobotTradeListing? listing = store.FindListing(stall, seq);
		if (listing == null)
		{
			return Cn115RobotTradeResult.Refused("该商品已变化，请刷新。");
		}
		Cn115RobotTradeStall? owner = store.FindStall(stall);
		if (owner == null || owner.ClosedAt != 0)
		{
			return Cn115RobotTradeResult.Refused("摊位不存在或已关闭。");
		}
		if (owner.Character == buyerCharacter)
		{
			return Cn115RobotTradeResult.Refused("不能购买自己摊位上的物品。");
		}
		Cn115RobotTradeResult result = store.Settle(
			new Cn115RobotTradeSettlement(
				buyerAccount, buyerCharacter, owner.Account, owner.Character, stall, listing, toSpace, toSlot, fee, fingerprint, operationKey),
			Clock.GetUtcNow().ToUnixTimeSeconds());
		return result;
	}

	/// <summary>
	/// 只覆盖「请求本身」的字段：成交后挂单行会消失，若把价格/实例算进指纹就无法在重放时复算出同一个值，
	/// 重放会被误判成键冲突。价格与实例仍原样记进收据行，供事后审计。
	/// </summary>
	private static string Fingerprint(long buyerAccount, long buyerCharacter, string stall, long seq, byte toSpace, short toSlot)
	{
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
		{
			Kind = "robot-trade-buy",
			buyerAccount,
			buyerCharacter,
			stall,
			Seq = seq,
			toSpace,
			toSlot
		});
		return Convert.ToHexString(SHA256.HashData(payload));
	}

	private static bool ValidKey(string key)
	{
		return !string.IsNullOrWhiteSpace(key) && key.Length <= 128;
	}
}

/// <summary>摆摊抽成：<paramref name="Permille"/> 为千分比（0..1000），<paramref name="MinimumGold"/> 为保底抽成。</summary>
public sealed record Cn115RobotTradeFee(int Permille, long MinimumGold)
{
	public static readonly Cn115RobotTradeFee None = new(0, 0);

	public long Apply(long price)
	{
		if (Permille <= 0 || price <= 0)
		{
			return 0;
		}
		long taken = price * Permille / 1000;
		return Math.Min(price, Math.Max(taken, MinimumGold));
	}
}

public sealed record Cn115RobotTradeItem(long Instance, uint Item, byte Space, short Slot, byte[] State, byte[] Sockets, byte[] Auxiliary, byte[]? Fusion)
{
	public static Cn115RobotTradeItem FromRow(SqliteDataReader reader)
	{
		return new Cn115RobotTradeItem(
			reader.GetInt64(0),
			(uint)reader.GetInt64(1),
			(byte)reader.GetInt64(2),
			(short)reader.GetInt64(3),
			(byte[])reader[4],
			reader[5] as byte[] ?? [],
			reader[6] as byte[] ?? [],
			reader[7] as byte[]);
	}
}

public sealed record Cn115RobotTradeStall(string StallId, long Account, long Character, string Title, long OpenedAt, long ClosedAt);

public sealed record Cn115RobotTradeListing(string StallId, long Seq, Cn115RobotTradeItem Item, long PriceGold, long ListedAt);

public enum Cn115RobotTradeStatus
{
	Opened = 0,
	Listed = 1,
	Unlisted = 2,
	Closed = 3,
	Sold = 4,
	Replayed = 5,
	KeyConflict = 6,
	Refused = 7
}

public sealed record Cn115RobotTradeResult(
	Cn115RobotTradeStatus Status,
	string? Reason,
	string? StallId,
	long Seq,
	IReadOnlyList<Cn115RobotTradeListing>? Items,
	long Gold)
{
	public static Cn115RobotTradeResult Refused(string reason)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, reason, null, 0, null, 0);
	}

	public static Cn115RobotTradeResult Opened(string stall)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Opened, null, stall, 0, null, 0);
	}

	public static Cn115RobotTradeResult Listed(long seq)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Listed, null, null, seq, null, 0);
	}

	public static Cn115RobotTradeResult Unlisted(long seq)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Unlisted, null, null, seq, null, 0);
	}

	public static Cn115RobotTradeResult Closed(IReadOnlyList<Cn115RobotTradeListing> remaining)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Closed, null, null, 0, remaining, 0);
	}

	public static Cn115RobotTradeResult Sold(long gold, long seq)
	{
		return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Sold, null, null, seq, null, gold);
	}
}

public sealed record Cn115RobotTradeSettlement(
	long BuyerAccount,
	long BuyerCharacter,
	long SellerAccount,
	long SellerCharacter,
	string StallId,
	Cn115RobotTradeListing Listing,
	byte ToSpace,
	short ToSlot,
	Cn115RobotTradeFee Fee,
	string Fingerprint,
	string OperationKey);

/// <summary>
/// 摆摊台账。只新增 cn115_robot_* 三张表，不动主库既有结构；
/// 金币走既有 <c>character_wallet.gold</c>，物品走既有 <c>character_item</c>（列名与 SqliteCashShopStore 一致）。
/// </summary>
public sealed class Cn115RobotTradeStore(SqliteConnectionFactory factory)
{
	private const string Schema = """
		CREATE TABLE IF NOT EXISTS cn115_robot_stall(
			stall_id   TEXT PRIMARY KEY,
			account_id INTEGER NOT NULL,
			character_id INTEGER NOT NULL,
			title      TEXT NOT NULL,
			opened_at  INTEGER NOT NULL,
			closed_at  INTEGER NOT NULL DEFAULT 0
		);
		CREATE TABLE IF NOT EXISTS cn115_robot_stall_listing(
			stall_id   TEXT NOT NULL,
			seq        INTEGER NOT NULL,
			instance_id INTEGER NOT NULL,
			item_id    INTEGER NOT NULL,
			space      INTEGER NOT NULL,
			slot       INTEGER NOT NULL,
			state      BLOB NOT NULL,
			sockets    BLOB NOT NULL,
			auxiliary  BLOB NOT NULL,
			fusion     BLOB NULL,
			price_gold INTEGER NOT NULL,
			listed_at  INTEGER NOT NULL,
			PRIMARY KEY(stall_id, seq)
		);
		CREATE TABLE IF NOT EXISTS cn115_robot_trade_receipt(
			account_id  INTEGER NOT NULL,
			operation_key TEXT NOT NULL,
			fingerprint TEXT NOT NULL,
			stall_id    TEXT NOT NULL,
			seq         INTEGER NOT NULL,
			buyer_character  INTEGER NOT NULL,
			seller_character INTEGER NOT NULL,
			gold        INTEGER NOT NULL,
			fee         INTEGER NOT NULL,
			created_at  INTEGER NOT NULL,
			PRIMARY KEY(account_id, operation_key)
		);
		""";

	private bool created;

	public void EnsureSchema()
	{
		if (created)
		{
			return;
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = Schema;
		command.ExecuteNonQuery();
		created = true;
	}

	public bool OpenStall(string stall, long account, long character, string title, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_robot_stall(stall_id,account_id,character_id,title,opened_at,closed_at)
			VALUES($stall,$account,$character,$title,$now,0)
			ON CONFLICT(stall_id) DO NOTHING
			""";
		command.Parameters.AddWithValue("$stall", stall);
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$title", title);
		command.Parameters.AddWithValue("$now", now);
		return command.ExecuteNonQuery() == 1;
	}

	public Cn115RobotTradeStall? FindStall(string stall)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT account_id,character_id,title,opened_at,closed_at FROM cn115_robot_stall WHERE stall_id=$stall";
		command.Parameters.AddWithValue("$stall", stall);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read()
			? new Cn115RobotTradeStall(stall, reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4))
			: null;
	}

	public int CountListings(string stall)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM cn115_robot_stall_listing WHERE stall_id=$stall";
		command.Parameters.AddWithValue("$stall", stall);
		return Convert.ToInt32(command.ExecuteScalar());
	}

	/// <summary>上架：先校验实例确实属于该摊主，再写行。返回 seq（&lt;=0 表示失败）。</summary>
	public long List(string stall, Cn115RobotTradeItem item, long priceGold)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using (SqliteCommand verify = connection.CreateCommand())
		{
			verify.Transaction = transaction;
			verify.CommandText = """
				SELECT COUNT(*) FROM character_item
				WHERE instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot
				  AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary
				  AND COALESCE(fusion,X'')=$fusion
				""";
			verify.Parameters.AddWithValue("$instance", item.Instance);
			verify.Parameters.AddWithValue("$item", item.Item);
			verify.Parameters.AddWithValue("$space", item.Space);
			verify.Parameters.AddWithValue("$slot", item.Slot);
			verify.Parameters.AddWithValue("$state", item.State);
			verify.Parameters.AddWithValue("$sockets", item.Sockets);
			verify.Parameters.AddWithValue("$auxiliary", item.Auxiliary);
			verify.Parameters.AddWithValue("$fusion", item.Fusion ?? []);
			if (Convert.ToInt64(verify.ExecuteScalar()) != 1)
			{
				return 0;
			}
		}
		long seq;
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.Transaction = transaction;
			command.CommandText = "SELECT COALESCE(MAX(seq),0)+1 FROM cn115_robot_stall_listing WHERE stall_id=$stall";
			command.Parameters.AddWithValue("$stall", stall);
			seq = Convert.ToInt64(command.ExecuteScalar());
		}
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO cn115_robot_stall_listing(
					stall_id,seq,instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,price_gold,listed_at)
				VALUES($stall,$seq,$instance,$item,$space,$slot,$state,$sockets,$auxiliary,$fusion,$price,$now)
				""";
			insert.Parameters.AddWithValue("$stall", stall);
			insert.Parameters.AddWithValue("$seq", seq);
			insert.Parameters.AddWithValue("$instance", item.Instance);
			insert.Parameters.AddWithValue("$item", item.Item);
			insert.Parameters.AddWithValue("$space", item.Space);
			insert.Parameters.AddWithValue("$slot", item.Slot);
			insert.Parameters.AddWithValue("$state", item.State);
			insert.Parameters.AddWithValue("$sockets", item.Sockets);
			insert.Parameters.AddWithValue("$auxiliary", item.Auxiliary);
			insert.Parameters.AddWithValue("$fusion", item.Fusion ?? []);
			insert.Parameters.AddWithValue("$price", priceGold);
			insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
		return seq;
	}

	public bool Unlist(string stall, long seq)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_robot_stall_listing WHERE stall_id=$stall AND seq=$seq";
		command.Parameters.AddWithValue("$stall", stall);
		command.Parameters.AddWithValue("$seq", seq);
		return command.ExecuteNonQuery() == 1;
	}

	public void Close(string stall, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE cn115_robot_stall SET closed_at=$now WHERE stall_id=$stall AND closed_at=0";
		command.Parameters.AddWithValue("$stall", stall);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public Cn115RobotTradeListing? FindListing(string stall, long seq)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,price_gold,listed_at
			FROM cn115_robot_stall_listing WHERE stall_id=$stall AND seq=$seq
			""";
		command.Parameters.AddWithValue("$stall", stall);
		command.Parameters.AddWithValue("$seq", seq);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read()
			? new Cn115RobotTradeListing(stall, seq, Cn115RobotTradeItem.FromRow(reader), reader.GetInt64(8), reader.GetInt64(9))
			: null;
	}

	public IReadOnlyList<Cn115RobotTradeListing> Listings(string stall)
	{
		EnsureSchema();
		return Read("SELECT stall_id,seq,instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,price_gold,listed_at FROM cn115_robot_stall_listing WHERE stall_id=$stall ORDER BY seq",
			command => command.Parameters.AddWithValue("$stall", stall));
	}

	/// <summary>按物品检索在售行（价格升序，供买家界面）。</summary>
	public IReadOnlyList<Cn115RobotTradeListing> Browse(uint item)
	{
		EnsureSchema();
		return Read("SELECT stall_id,seq,instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,price_gold,listed_at FROM cn115_robot_stall_listing WHERE item_id=$item ORDER BY price_gold,listed_at",
			command => command.Parameters.AddWithValue("$item", item));
	}

	private IReadOnlyList<Cn115RobotTradeListing> Read(string sql, Action<SqliteCommand> bind)
	{
		List<Cn115RobotTradeListing> result = [];
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = sql;
		bind(command);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			string stall = reader.GetString(0);
			long seq = reader.GetInt64(1);
			Cn115RobotTradeItem item = new Cn115RobotTradeItem(
				reader.GetInt64(2), (uint)reader.GetInt64(3), (byte)reader.GetInt64(4), (short)reader.GetInt64(5),
				(byte[])reader[6], reader[7] as byte[] ?? [], reader[8] as byte[] ?? [], reader[9] as byte[]);
			result.Add(new Cn115RobotTradeListing(stall, seq, item, reader.GetInt64(10), reader.GetInt64(11)));
		}
		return result;
	}

	/// <summary>结账：金币双向 + 实例搬动 + 收据，全部在一个事务里；任何一步不满足就整笔回滚。</summary>
	public Cn115RobotTradeResult Settle(Cn115RobotTradeSettlement settlement, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using (SqliteCommand replay = connection.CreateCommand())
		{
			replay.Transaction = transaction;
			replay.CommandText = "SELECT fingerprint FROM cn115_robot_trade_receipt WHERE account_id=$account AND operation_key=$key";
			replay.Parameters.AddWithValue("$account", settlement.BuyerAccount);
			replay.Parameters.AddWithValue("$key", settlement.OperationKey);
			if (replay.ExecuteScalar() is string previous)
			{
				return string.Equals(previous, settlement.Fingerprint, StringComparison.Ordinal)
					? new Cn115RobotTradeResult(Cn115RobotTradeStatus.Replayed, null, settlement.StallId, settlement.Listing.Seq, null, 0)
					: new Cn115RobotTradeResult(Cn115RobotTradeStatus.KeyConflict, "缺少请求凭证，请刷新。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
		}
		long price = settlement.Listing.PriceGold;
		long fee = settlement.Fee.Apply(price);
		long sellerGold = price - fee;
		using (SqliteCommand pay = connection.CreateCommand())
		{
			pay.Transaction = transaction;
			pay.CommandText = "UPDATE character_wallet SET gold=gold-$price WHERE character_id=$buyer AND gold>=$price";
			pay.Parameters.AddWithValue("$price", price);
			pay.Parameters.AddWithValue("$buyer", settlement.BuyerCharacter);
			if (pay.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, "金币越界。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
			pay.CommandText = "UPDATE character_wallet SET gold=gold+$gold WHERE character_id=$seller";
			pay.Parameters.AddWithValue("$gold", sellerGold);
			pay.Parameters.AddWithValue("$seller", settlement.SellerCharacter);
			if (pay.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, "卖家钱包不存在。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
		}
		Cn115RobotTradeItem item = settlement.Listing.Item;
		using (SqliteCommand move = connection.CreateCommand())
		{
			move.Transaction = transaction;
			move.CommandText = """
				DELETE FROM character_item
				WHERE instance_id=$instance AND character_id=$seller AND item_id=$item
				  AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary
				  AND COALESCE(fusion,X'')=$fusion
				""";
			move.Parameters.AddWithValue("$instance", item.Instance);
			move.Parameters.AddWithValue("$seller", settlement.SellerCharacter);
			move.Parameters.AddWithValue("$item", item.Item);
			move.Parameters.AddWithValue("$space", item.Space);
			move.Parameters.AddWithValue("$slot", item.Slot);
			move.Parameters.AddWithValue("$state", item.State);
			move.Parameters.AddWithValue("$sockets", item.Sockets);
			move.Parameters.AddWithValue("$auxiliary", item.Auxiliary);
			move.Parameters.AddWithValue("$fusion", item.Fusion ?? []);
			if (move.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, "物品已变化或不属于角色。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
		}
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)
				SELECT $buyer,$grant,$item,$toSpace,$toSlot,$state,$sockets,$auxiliary
				WHERE NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$buyer AND space=$toSpace AND slot=$toSlot)
				""";
			insert.Parameters.AddWithValue("$buyer", settlement.BuyerCharacter);
			insert.Parameters.AddWithValue("$grant", "stall:" + settlement.StallId + ":" + settlement.Listing.Seq);
			insert.Parameters.AddWithValue("$item", item.Item);
			insert.Parameters.AddWithValue("$toSpace", settlement.ToSpace);
			insert.Parameters.AddWithValue("$toSlot", settlement.ToSlot);
			insert.Parameters.AddWithValue("$state", item.State);
			insert.Parameters.AddWithValue("$sockets", item.Sockets);
			insert.Parameters.AddWithValue("$auxiliary", item.Auxiliary);
			if (insert.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, "目标格子已被占用。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
		}
		using (SqliteCommand cleanup = connection.CreateCommand())
		{
			cleanup.Transaction = transaction;
			cleanup.CommandText = """
				DELETE FROM cn115_robot_stall_listing WHERE stall_id=$stall AND seq=$seq;
				INSERT INTO cn115_robot_trade_receipt(
					account_id,operation_key,fingerprint,stall_id,seq,buyer_character,seller_character,gold,fee,created_at)
				VALUES($account,$key,$fingerprint,$stall,$seq,$buyer,$seller,$gold,$fee,$now);
				""";
			cleanup.Parameters.AddWithValue("$stall", settlement.StallId);
			cleanup.Parameters.AddWithValue("$seq", settlement.Listing.Seq);
			cleanup.Parameters.AddWithValue("$account", settlement.BuyerAccount);
			cleanup.Parameters.AddWithValue("$key", settlement.OperationKey);
			cleanup.Parameters.AddWithValue("$fingerprint", settlement.Fingerprint);
			cleanup.Parameters.AddWithValue("$buyer", settlement.BuyerCharacter);
			cleanup.Parameters.AddWithValue("$seller", settlement.SellerCharacter);
			cleanup.Parameters.AddWithValue("$gold", price);
			cleanup.Parameters.AddWithValue("$fee", fee);
			cleanup.Parameters.AddWithValue("$now", now);
			if (cleanup.ExecuteNonQuery() < 1)
			{
				transaction.Rollback();
				return new Cn115RobotTradeResult(Cn115RobotTradeStatus.Refused, "该商品已变化，请刷新。", settlement.StallId, settlement.Listing.Seq, null, 0);
			}
		}
		transaction.Commit();
		return Cn115RobotTradeResult.Sold(price, settlement.Listing.Seq);
	}

	/// <summary>取某次结账的请求指纹；没有则 null。</summary>
	public string? Receipt(long account, string key)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT fingerprint FROM cn115_robot_trade_receipt WHERE account_id=$account AND operation_key=$key";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$key", key);
		return command.ExecuteScalar() as string;
	}

	public long ReceiptCount(long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM cn115_robot_trade_receipt WHERE account_id=$account";
		command.Parameters.AddWithValue("$account", account);
		return Convert.ToInt64(command.ExecuteScalar());
	}
}
