using System;
using System.Collections.Generic;
using System.Data;
using DNF115CN.Persistence.Model;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteAccountStore(SqliteConnectionFactory factory) : IAccountStore
{
	private readonly int qualificationDays = Cn110ClubQualificationR29.ConfiguredDays();

	private const string SessionSelect = "SELECT s.token, s.account_id, a.account_name, s.issued_at, s.expires_at, s.process_id, s.channel_seen, s.redeemed_at FROM login_session s JOIN account a ON a.account_id = s.account_id";

	public int CountAccounts()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM account;";
		return Convert.ToInt32(sqliteCommand.ExecuteScalar() ?? ((object)0));
	}

	public AccountRecord? FindAccount(string accountName)
	{
		using SqliteConnection connection = factory.Open();
		return FindAccount(connection, accountName);
	}

	private static AccountRecord? FindAccount(SqliteConnection connection, string accountName)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.CommandText = "SELECT account_id, account_name, salt_hex, hash_hex, iterations, created_at, last_login, disabled FROM account WHERE account_name = $name;";
		sqliteCommand.Parameters.AddWithValue("$name", accountName);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? ReadAccount(sqliteDataReader) : null;
	}

	public AccountRecord? CreateAccount(string accountName, string saltHex, string hashHex, int iterations)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		if ((object)FindAccount(sqliteConnection, accountName) != null)
		{
			return null;
		}
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "INSERT INTO account (account_name, salt_hex, hash_hex, iterations, created_at, disabled) VALUES ($name, $salt, $hash, $iter, $created, 0);";
			sqliteCommand.Parameters.AddWithValue("$name", accountName);
			sqliteCommand.Parameters.AddWithValue("$salt", saltHex);
			sqliteCommand.Parameters.AddWithValue("$hash", hashHex);
			sqliteCommand.Parameters.AddWithValue("$iter", iterations);
			sqliteCommand.Parameters.AddWithValue("$created", DateTimeOffset.Now.ToString("O"));
			sqliteCommand.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return FindAccount(sqliteConnection, accountName);
	}

	public bool UpdatePassword(long accountId, string saltHex, string hashHex, int iterations)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		int updated;
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "UPDATE account SET salt_hex = $salt, hash_hex = $hash, iterations = $iter WHERE account_id = $id AND disabled = 0;";
			sqliteCommand.Parameters.AddWithValue("$salt", saltHex);
			sqliteCommand.Parameters.AddWithValue("$hash", hashHex);
			sqliteCommand.Parameters.AddWithValue("$iter", iterations);
			sqliteCommand.Parameters.AddWithValue("$id", accountId);
			updated = sqliteCommand.ExecuteNonQuery();
		}
		if (updated != 1)
		{
			sqliteTransaction.Rollback();
			return false;
		}
		using (SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand())
		{
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "DELETE FROM login_session WHERE account_id = $id;";
			sqliteCommand2.Parameters.AddWithValue("$id", accountId);
			sqliteCommand2.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
		return true;
	}

	public void MarkLogin(long accountId, DateTimeOffset at)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		Cn110ClubQualificationR29.MarkLogin(sqliteConnection, accountId, at, qualificationDays);
	}

	public void ReplaceSession(LoginSessionRecord session)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "DELETE FROM login_session WHERE account_id = $id;";
			sqliteCommand.Parameters.AddWithValue("$id", session.AccountId);
			sqliteCommand.ExecuteNonQuery();
		}
		using (SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand())
		{
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = "INSERT INTO login_session (token, account_id, issued_at, expires_at, process_id, channel_seen, redeemed_at) VALUES ($token, $id, $issued, $expires, NULL, NULL, NULL);";
			sqliteCommand2.Parameters.AddWithValue("$token", session.Token);
			sqliteCommand2.Parameters.AddWithValue("$id", session.AccountId);
			sqliteCommand2.Parameters.AddWithValue("$issued", session.IssuedAt.ToString("O"));
			sqliteCommand2.Parameters.AddWithValue("$expires", session.ExpiresAt.ToString("O"));
			sqliteCommand2.ExecuteNonQuery();
		}
		sqliteTransaction.Commit();
	}

	public LoginSessionRecord? FindSession(string token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			return null;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		LoginSessionRecord loginSessionRecord;
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.CommandText = SessionSelect + " WHERE s.token = $token;";
			sqliteCommand.Parameters.AddWithValue("$token", token.Trim());
			using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
			if (!sqliteDataReader.Read())
			{
				return null;
			}
			loginSessionRecord = ReadSession(sqliteDataReader);
		}
		if (loginSessionRecord.ExpiresAt >= DateTimeOffset.Now)
		{
			return loginSessionRecord;
		}
		using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
		sqliteCommand2.CommandText = "DELETE FROM login_session WHERE token = $token;";
		sqliteCommand2.Parameters.AddWithValue("$token", loginSessionRecord.Token);
		sqliteCommand2.ExecuteNonQuery();
		return null;
	}

	public LoginSessionRecord? RedeemSession(string token, DateTimeOffset at)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			return null;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using (SqliteCommand sqliteCommand = sqliteConnection.CreateCommand())
		{
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.CommandText = "UPDATE login_session SET redeemed_at = $at WHERE token = $token AND redeemed_at IS NULL AND julianday(expires_at) >= julianday($at);";
			sqliteCommand.Parameters.AddWithValue("$at", at.ToString("O"));
			sqliteCommand.Parameters.AddWithValue("$token", token.Trim());
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				sqliteTransaction.Rollback();
				return null;
			}
		}
		LoginSessionRecord result;
		using (SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand())
		{
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.CommandText = SessionSelect + " WHERE s.token = $token;";
			sqliteCommand2.Parameters.AddWithValue("$token", token.Trim());
			using SqliteDataReader sqliteDataReader = sqliteCommand2.ExecuteReader();
			if (!sqliteDataReader.Read())
			{
				throw new DataException("Redeemed login ticket disappeared before commit");
			}
			result = ReadSession(sqliteDataReader);
		}
		sqliteTransaction.Commit();
		return result;
	}

	public IReadOnlyList<LoginSessionRecord> ActiveSessions()
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = SessionSelect + " WHERE julianday(s.expires_at) >= julianday($now) ORDER BY julianday(s.issued_at) DESC;";
		sqliteCommand.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToString("O"));
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<LoginSessionRecord> list = new List<LoginSessionRecord>();
		while (sqliteDataReader.Read())
		{
			list.Add(ReadSession(sqliteDataReader));
		}
		return list;
	}

	public void AttachProcess(string token, uint processId)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE login_session SET process_id = $pid WHERE token = $token;";
		sqliteCommand.Parameters.AddWithValue("$pid", processId);
		sqliteCommand.Parameters.AddWithValue("$token", token);
		sqliteCommand.ExecuteNonQuery();
	}

	public void MarkChannelSeen(string token, DateTimeOffset at)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE login_session SET channel_seen = $at WHERE token = $token;";
		sqliteCommand.Parameters.AddWithValue("$at", at.ToString("O"));
		sqliteCommand.Parameters.AddWithValue("$token", token);
		sqliteCommand.ExecuteNonQuery();
	}

	public void RecordLaunch(long? accountId, string? token, string launchEvent, uint? processId, int? exitCode, string? detail)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "INSERT INTO launch_report (at, account_id, token, event, process_id, exit_code, detail) VALUES ($at, $account, $token, $event, $pid, $exit, $detail);";
		sqliteCommand.Parameters.AddWithValue("$at", DateTimeOffset.Now.ToString("O"));
		sqliteCommand.Parameters.AddWithValue("$account", ((object)accountId) ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$token", ((object)token) ?? ((object)DBNull.Value));
		sqliteCommand.Parameters.AddWithValue("$event", launchEvent);
		sqliteCommand.Parameters.AddWithValue("$pid", ((object)processId) ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$exit", ((object)exitCode) ?? DBNull.Value);
		sqliteCommand.Parameters.AddWithValue("$detail", ((object)detail) ?? ((object)DBNull.Value));
		sqliteCommand.ExecuteNonQuery();
	}

	public int PurgeExpiredSessions(DateTimeOffset now)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "DELETE FROM login_session WHERE julianday(expires_at) < julianday($now);";
		sqliteCommand.Parameters.AddWithValue("$now", now.ToString("O"));
		return sqliteCommand.ExecuteNonQuery();
	}

	private static AccountRecord ReadAccount(IDataRecord reader)
	{
		return new AccountRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), DateTimeOffset.Parse(reader.GetString(5)), reader.IsDBNull(6) ? ((DateTimeOffset?)null) : new DateTimeOffset?(DateTimeOffset.Parse(reader.GetString(6))), reader.GetInt32(7) != 0);
	}

	private static LoginSessionRecord ReadSession(IDataRecord reader)
	{
		return new LoginSessionRecord(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), DateTimeOffset.Parse(reader.GetString(3)), DateTimeOffset.Parse(reader.GetString(4)), reader.IsDBNull(5) ? ((uint?)null) : new uint?((uint)reader.GetInt64(5)), reader.IsDBNull(6) ? ((DateTimeOffset?)null) : new DateTimeOffset?(DateTimeOffset.Parse(reader.GetString(6))), reader.IsDBNull(7) ? ((DateTimeOffset?)null) : new DateTimeOffset?(DateTimeOffset.Parse(reader.GetString(7))));
	}
}
