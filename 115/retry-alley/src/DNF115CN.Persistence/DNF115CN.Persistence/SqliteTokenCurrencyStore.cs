using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum TokenCurrencyStatus
{
	Applied, Replayed, NotOwned, MailMissing, MailConflict, KeyConflict, BalanceOverflow
}

public sealed record TokenCurrencyResult(TokenCurrencyStatus Status, long Balance);

/// <summary>Account token currency, independent of paid account_cash.</summary>
public sealed class SqliteTokenCurrencyStore(SqliteConnectionFactory factory)
{
	public long? Balance(long account)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT COALESCE(t.balance,0) FROM account a LEFT JOIN account_token t USING(account_id) WHERE a.account_id=$account";
		command.Parameters.AddWithValue("$account", account);
		return command.ExecuteScalar() is long value ? value : null;
	}

	/// <summary>
	/// Credit a token-only mail after its claim CAS in the caller's transaction.
	/// The caller commits Applied/Replayed only; every other result must roll back the claim.
	/// This method never commits and never writes paid cash.
	/// </summary>
	public static TokenCurrencyResult CreditMail(SqliteConnection connection, SqliteTransaction transaction,
		long account, long character, long mailId, uint amount)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(transaction);
		if (!ReferenceEquals(transaction.Connection, connection)) throw new ArgumentException("Transaction must own the supplied connection", nameof(transaction));
		if (account <= 0 || character <= 0 || mailId <= 0 || amount == 0 || amount > int.MaxValue)
			throw new ArgumentOutOfRangeException(nameof(amount), "Invalid token mail credit identity or amount");

		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$mail", mailId);
		command.Parameters.AddWithValue("$amount", amount);
		command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		if (Convert.ToInt64(command.ExecuteScalar()) != 1) return new(TokenCurrencyStatus.NotOwned, 0);
		command.CommandText = "SELECT COALESCE((SELECT balance FROM account_token WHERE account_id=$account),0)";
		long balance = Convert.ToInt64(command.ExecuteScalar());

		command.CommandText = "SELECT character_id,token_amount,status,claimed_at,item_id,quantity,state,sockets,auxiliary,fusion,avatar_suffix,deleted_at FROM character_mail WHERE mail_id=$mail";
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (!reader.Read()) return new(TokenCurrencyStatus.MailMissing, balance);
			if (reader.GetInt64(0) != character) return new(TokenCurrencyStatus.NotOwned, balance);
			if (reader.GetInt64(1) != amount || reader.GetInt64(2) != 1 || reader.IsDBNull(3)
				|| reader.GetInt64(4) != 0 || reader.GetInt64(5) != 1
				|| !IsZeroState((byte[])reader[6]) || ((byte[])reader[7]).Length != 0
				|| ((byte[])reader[8]).Length != 0 || ((byte[])reader[9]).Length != 0
				|| reader.GetInt64(10) != 0 || !reader.IsDBNull(11))
				return new(TokenCurrencyStatus.MailConflict, balance);
		}

		string key = "mail:" + mailId.ToString(CultureInfo.InvariantCulture);
		string identity = FormattableString.Invariant($"token-mail-v1|{account}|{character}|{mailId}|{amount}");
		string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
		command.Parameters.AddWithValue("$key", key);
		command.Parameters.AddWithValue("$fingerprint", fingerprint);
		command.CommandText = "SELECT fingerprint,character_id,mail_id,amount FROM account_token_receipt WHERE account_id=$account AND operation_key=$key";
		using (SqliteDataReader reader = command.ExecuteReader())
		{
			if (reader.Read())
				return new(reader.GetString(0) == fingerprint && reader.GetInt64(1) == character
					&& reader.GetInt64(2) == mailId && reader.GetInt64(3) == amount
					? TokenCurrencyStatus.Replayed : TokenCurrencyStatus.KeyConflict, balance);
		}
		command.CommandText = "SELECT COUNT(*) FROM account_token_receipt WHERE mail_id=$mail";
		if (Convert.ToInt64(command.ExecuteScalar()) != 0) return new(TokenCurrencyStatus.KeyConflict, balance);
		if (balance < 0 || balance > int.MaxValue - (long)amount) return new(TokenCurrencyStatus.BalanceOverflow, balance);

		command.Parameters.AddWithValue("$balance", balance + amount);
		command.CommandText = "INSERT INTO account_token(account_id,balance) VALUES($account,$balance) ON CONFLICT(account_id) DO UPDATE SET balance=$balance";
		command.ExecuteNonQuery();
		command.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
		command.CommandText = "INSERT INTO account_token_receipt(account_id,operation_key,fingerprint,character_id,mail_id,amount,created_at) VALUES($account,$key,$fingerprint,$character,$mail,$amount,$created)";
		command.ExecuteNonQuery();
		return new(TokenCurrencyStatus.Applied, balance + amount);
	}

	private static bool IsZeroState(byte[] state)
	{
		if (state.Length != 212) return false;
		foreach (byte value in state) if (value != 0) return false;
		return true;
	}
}
