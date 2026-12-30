using System;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum AuctionPurchaseApplyStatus
{
	Applied = 0,
	Replayed = 1,
	InsufficientGold = 2,
	CharacterMissing = 3,
	MailboxFull = 4,
	RequestConflict = 5,
	DeliveryRequestConflict = 6
}

public sealed record AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus Status)
{
	public bool Succeeded => Status is AuctionPurchaseApplyStatus.Applied or AuctionPurchaseApplyStatus.Replayed;
}

public sealed partial class SqliteInventoryStore
{
	/// <summary>
	/// Atomically debits the buyer and queues both sides of an auction sale. The operation receipt,
	/// wallet update, and both idempotent mail requests share one main-database transaction. A retry
	/// after process restart either observes the committed receipt or repeats no side effect.
	/// </summary>
	public AuctionPurchaseApplyResult ApplyAuctionPurchaseOnce(
		long buyerAccount,
		long buyerCharacter,
		string operationKey,
		byte[] requestIdentity,
		long goldCost,
		long sellerAccount,
		long sellerCharacter,
		long sellerGold,
		Guid sellerMailRequest,
		string sellerMailSender,
		MailAttachment sellerGoldAttachment,
		Guid buyerMailRequest,
		string buyerMailSender,
		MailAttachment buyerItemAttachment,
		long now,
		long expires)
	{
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128
			|| requestIdentity is not { Length: > 0 and <= 65536 }
			|| goldCost <= 0 || goldCost > uint.MaxValue
			|| sellerGold < 0 || sellerGold > uint.MaxValue
			|| now < 0 || expires <= now)
		{
			throw new ArgumentException("Invalid auction purchase transaction");
		}

		byte[] requestHash = SHA256.HashData(requestIdentity);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", buyerAccount);
		command.Parameters.AddWithValue("$character", buyerCharacter);
		command.Parameters.AddWithValue("$key", operationKey);
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		if (Convert.ToInt32(command.ExecuteScalar()) != 1)
		{
			return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.CharacterMissing);
		}

		command.CommandText = "SELECT request_hash FROM character_item_use WHERE character_id=$character AND operation_key=$key";
		object? priorHash = command.ExecuteScalar();
		if (priorHash is byte[] existingHash)
		{
			if (!CryptographicOperations.FixedTimeEquals(existingHash, requestHash))
			{
				return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.RequestConflict);
			}
			return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.Replayed);
		}

		command.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$character),0)";
		long balance = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
		if (balance < goldCost)
		{
			return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.InsufficientGold);
		}

		command.Parameters.AddWithValue("$cost", goldCost);
		command.CommandText = "UPDATE character_wallet SET gold=gold-$cost WHERE character_id=$character AND gold>=$cost";
		if (command.ExecuteNonQuery() != 1)
		{
			return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.InsufficientGold);
		}

		QueueMailResult mailResult = QueueMailCore(connection, transaction, sellerAccount, sellerCharacter, sellerMailRequest, sellerMailSender,
			new[] { sellerGoldAttachment }, now, expires, "");
		if (mailResult == QueueMailResult.Queued)
		{
			mailResult = QueueMailCore(connection, transaction, buyerAccount, buyerCharacter, buyerMailRequest, buyerMailSender,
				new[] { buyerItemAttachment }, now, expires, "");
		}
		if (mailResult != QueueMailResult.Queued)
		{
			// Disposing the uncommitted transaction rolls back the debit and any mail writes.
			return new AuctionPurchaseApplyResult(mailResult switch
			{
				QueueMailResult.CharacterMissing => AuctionPurchaseApplyStatus.CharacterMissing,
				QueueMailResult.MailboxFull => AuctionPurchaseApplyStatus.MailboxFull,
				QueueMailResult.DeliveryRequestConflict => AuctionPurchaseApplyStatus.DeliveryRequestConflict,
				_ => throw new InvalidOperationException("Unexpected mail queue result")
			});
		}

		command.Parameters.AddWithValue("$hash", requestHash);
		command.Parameters.AddWithValue("$response", new byte[] { 1 });
		command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($character,$key,$hash,$response)";
		command.ExecuteNonQuery();
		transaction.Commit();
		return new AuctionPurchaseApplyResult(AuctionPurchaseApplyStatus.Applied);
	}
}
