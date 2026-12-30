using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
	/// <summary>
	/// Queue seller proceeds without crediting either balance. A matching legacy cash
	/// receipt means that this journal step already paid before an interrupted upgrade.
	/// Never pay that step a second time as token currency.
	/// </summary>
	public bool QueueGoldSaleTokenMail(long account, long character, Guid request, string sender,
		uint amount, long now, long expires, string legacyCreditKey)
	{
		MailAttachment attachment = MailAttachment.Token(amount);
		if (string.IsNullOrWhiteSpace(legacyCreditKey) || legacyCreditKey.Length > 128)
			throw new ArgumentException("Invalid legacy settlement identity", nameof(legacyCreditKey));
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		if (Convert.ToInt64(command.ExecuteScalar()) != 1) return false;
		command.Parameters.AddWithValue("$key", legacyCreditKey);
		command.CommandText = "SELECT fingerprint,delta FROM account_cash_receipt WHERE account_id=$account AND operation_key=$key";
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (reader.Read())
			{
				string expected = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
					new { Kind = "credit", Amount = checked((int)amount) })));
				if (reader.GetString(0) != expected || reader.GetInt64(1) != amount)
					throw new InvalidDataException("Legacy settlement receipt conflicts with token proceeds");
				return true;
			}
		}
		if (!QueueMail(connection, transaction, account, character, request, sender,
			new[] { attachment }, now, expires)) return false;
		transaction.Commit();
		return true;
	}
}
