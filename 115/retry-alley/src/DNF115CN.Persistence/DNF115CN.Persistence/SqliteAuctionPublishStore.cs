using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>The immutable listing payload escrowed atomically with the seller's inventory debit.</summary>
public sealed record AuctionPublishEscrowDraft(
    string OperationKey,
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
    long ExpiresAt);

/// <summary>A durable main-database outbox row for one already-debited item listing.</summary>
public sealed record AuctionPublishEscrow(
    string OperationKey,
    byte[] RequestHash,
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
    int Status,
    long? ListingId);

public sealed partial class SqliteInventoryStore
{
	private const string AuctionPublishEscrowColumns = "operation_key,request_hash,seller_account,seller_character,instance_id,item_id,quantity,unit_price,state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status,listing_id";

	internal static void EnsureAuctionPublishEscrowSchema(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			CREATE TABLE IF NOT EXISTS auction_publish_escrow(
				operation_key TEXT PRIMARY KEY CHECK(length(operation_key) BETWEEN 1 AND 128),
				request_hash BLOB NOT NULL CHECK(length(request_hash)=32),
				seller_account INTEGER NOT NULL,
				seller_character INTEGER NOT NULL,
				instance_id INTEGER NOT NULL,
				item_id INTEGER NOT NULL CHECK(item_id>0),
				quantity INTEGER NOT NULL CHECK(quantity>0),
				unit_price INTEGER NOT NULL CHECK(unit_price>0),
				state BLOB NOT NULL CHECK(length(state)=212),
				sockets BLOB NOT NULL,
				auxiliary BLOB NOT NULL,
				fusion BLOB NOT NULL,
				avatar_suffix INTEGER NOT NULL CHECK(avatar_suffix>=0),
				created_at INTEGER NOT NULL CHECK(created_at>=0),
				expires_at INTEGER NOT NULL CHECK(expires_at>created_at),
				status INTEGER NOT NULL DEFAULT 0 CHECK(status IN (0,1)),
			listing_id INTEGER NULL
			);
			CREATE INDEX IF NOT EXISTS auction_publish_escrow_pending ON auction_publish_escrow(status,created_at,operation_key);
			""";
		command.ExecuteNonQuery();
	}

	internal static void InsertAuctionPublishEscrow(SqliteConnection connection, SqliteTransaction transaction, AuctionPublishEscrowDraft draft, byte[] requestHash)
	{
		ArgumentNullException.ThrowIfNull(draft);
		ArgumentNullException.ThrowIfNull(requestHash);
		ValidateAuctionPublishEscrow(draft);
		if (requestHash.Length != 32)
			throw new ArgumentException("Auction publish request hash must be SHA-256", nameof(requestHash));
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			INSERT INTO auction_publish_escrow(
				operation_key,request_hash,seller_account,seller_character,instance_id,item_id,quantity,unit_price,
				state,sockets,auxiliary,fusion,avatar_suffix,created_at,expires_at,status,listing_id)
			VALUES($key,$hash,$account,$character,$instance,$item,$quantity,$price,$state,$sockets,$auxiliary,$fusion,$suffix,$created,$expires,0,NULL)
			""";
		command.Parameters.AddWithValue("$key", draft.OperationKey);
		command.Parameters.AddWithValue("$hash", requestHash);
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
		command.ExecuteNonQuery();
	}

	public AuctionPublishEscrow? AuctionPublishEscrowByOperation(string operationKey)
	{
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128)
			return null;
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		EnsureAuctionPublishEscrowSchema(connection, transaction);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = $"SELECT {AuctionPublishEscrowColumns} FROM auction_publish_escrow WHERE operation_key=$key";
		command.Parameters.AddWithValue("$key", operationKey);
		using SqliteDataReader reader = command.ExecuteReader();
		AuctionPublishEscrow? escrow = reader.Read() ? ReadAuctionPublishEscrow(reader) : null;
		reader.Close();
		transaction.Commit();
		return escrow;
	}

	public IReadOnlyList<AuctionPublishEscrow> PendingAuctionPublishEscrows(int limit)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		EnsureAuctionPublishEscrowSchema(connection, transaction);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = $"SELECT {AuctionPublishEscrowColumns} FROM auction_publish_escrow WHERE status=0 ORDER BY created_at,operation_key LIMIT $limit";
		command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
		using SqliteDataReader reader = command.ExecuteReader();
		List<AuctionPublishEscrow> rows = new();
		while (reader.Read()) rows.Add(ReadAuctionPublishEscrow(reader));
		reader.Close();
		transaction.Commit();
		return rows;
	}

	/// <summary>Pending debits consume listing capacity even before auction.db acknowledges them.</summary>
	public long CountPendingAuctionPublishEscrows(long account, long character)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		EnsureAuctionPublishEscrowSchema(connection, transaction);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT COUNT(*) FROM auction_publish_escrow WHERE seller_account=$account AND seller_character=$character AND status=0";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		long count = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
		transaction.Commit();
		return count;
	}

	public bool MarkAuctionPublishEscrowListed(string operationKey, byte[] requestHash, long listingId)
	{
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128 || requestHash is not { Length: 32 } || listingId <= 0)
			return false;
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		EnsureAuctionPublishEscrowSchema(connection, transaction);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "UPDATE auction_publish_escrow SET status=1,listing_id=$listing WHERE operation_key=$key AND request_hash=$hash AND status=0";
		command.Parameters.AddWithValue("$listing", listingId);
		command.Parameters.AddWithValue("$key", operationKey);
		command.Parameters.AddWithValue("$hash", requestHash);
		command.ExecuteNonQuery();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM auction_publish_escrow WHERE operation_key=$key AND request_hash=$hash AND status=1 AND listing_id=$listing)";
		bool acknowledged = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
		if (acknowledged) transaction.Commit();
		return acknowledged;
	}

	private static void ValidateAuctionPublishEscrow(AuctionPublishEscrowDraft draft)
	{
		if (string.IsNullOrWhiteSpace(draft.OperationKey) || draft.OperationKey.Length > 128
			|| draft.SellerAccount <= 0 || draft.SellerCharacter <= 0 || draft.InstanceId <= 0
			|| draft.ItemId == 0 || draft.ItemId > int.MaxValue || draft.Quantity == 0 || draft.Quantity > int.MaxValue
			|| draft.UnitPrice <= 0 || draft.UnitPrice > uint.MaxValue
			|| draft.State is not { Length: 212 }
			|| draft.Sockets is null || draft.Sockets.Length > 65536
			|| draft.Auxiliary is null || draft.Auxiliary.Length > 65536
			|| draft.Fusion is null || draft.Fusion.Length > 262144
			|| draft.AvatarSuffix > int.MaxValue
			|| draft.CreatedAt < 0 || draft.ExpiresAt <= draft.CreatedAt)
			throw new ArgumentException("Invalid auction publish escrow draft", nameof(draft));
	}

	private static AuctionPublishEscrow ReadAuctionPublishEscrow(SqliteDataReader reader) => new(
		reader.GetString(0), (byte[])reader[1], reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4),
		checked((uint)reader.GetInt64(5)), checked((uint)reader.GetInt64(6)), reader.GetInt64(7),
		(byte[])reader[8], (byte[])reader[9], (byte[])reader[10], (byte[])reader[11], checked((uint)reader.GetInt64(12)),
		reader.GetInt64(13), reader.GetInt64(14), reader.GetInt32(15), reader.IsDBNull(16) ? null : reader.GetInt64(16));
}
