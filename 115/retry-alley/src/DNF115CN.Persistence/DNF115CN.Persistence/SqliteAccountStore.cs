using System;
using System.Collections.Generic;
using System.Data;
using DNF115CN.Persistence.Model;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteAccountStore(SqliteConnectionFactory factory) : IAccountStore
{
	private const string SessionSelect = "SELECT s.token, s.account_id, a.account_name, s.issued_at, s.expires_at, s.process_id, s.channel_seen FROM login_session s JOIN account a ON a.account_id = s.account_id";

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
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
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

	public void MarkLogin(long accountId, DateTimeOffset at)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "UPDATE account SET last_login = $at WHERE account_id = $id;";
		sqliteCommand.Parameters.AddWithValue("$at", at.ToString("O"));
		sqliteCommand.Parameters.AddWithValue("$id", accountId);
		sqliteCommand.ExecuteNonQuery();
	}

	public void ReplaceSession(LoginSessionRecord session)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction();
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
			sqliteCommand2.CommandText = "INSERT INTO login_session (token, account_id, issued_at, expires_at, process_id, channel_seen) VALUES ($token, $id, $issued, $expires, NULL, NULL);";
			sqliteCommand2.Parameters.AddWithValue("$token", session.Token);
			sqliteCommand2.Parameters.AddWithValue("$id", session.AccountId);
			sqliteCommand2.Parameters.AddWithValue("$issued", session.IssuedAt.ToUniversalTime().ToString("O"));
			sqliteCommand2.Parameters.AddWithValue("$expires", session.ExpiresAt.ToUniversalTime().ToString("O"));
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
			sqliteCommand.CommandText = "SELECT s.token, s.account_id, a.account_name, s.issued_at, s.expires_at, s.process_id, s.channel_seen FROM login_session s JOIN account a ON a.account_id = s.account_id WHERE s.token = $token;";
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

	public IReadOnlyList<LoginSessionRecord> ActiveSessions()
		=> ActiveSessions(DateTimeOffset.UtcNow);

	public IReadOnlyList<LoginSessionRecord> ActiveSessions(DateTimeOffset now)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.token, s.account_id, a.account_name, s.issued_at, s.expires_at, s.process_id, s.channel_seen FROM login_session s JOIN account a ON a.account_id = s.account_id;";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<LoginSessionRecord> list = new List<LoginSessionRecord>();
		while (sqliteDataReader.Read())
		{
			LoginSessionRecord session = ReadSession(sqliteDataReader);
			if (session.ExpiresAt >= now)
			{
				list.Add(session);
			}
		}
		list.Sort(static (left, right) => right.IssuedAt.CompareTo(left.IssuedAt));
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
		using SqliteTransaction transaction = sqliteConnection.BeginTransaction();
		List<(string Token, string ExpiresAt)> expired = new();
		using (SqliteCommand read = sqliteConnection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT token,expires_at FROM login_session;";
			using SqliteDataReader reader = read.ExecuteReader();
			while (reader.Read())
			{
				string expiresAt = reader.GetString(1);
				if (DateTimeOffset.Parse(expiresAt) < now)
				{
					expired.Add((reader.GetString(0), expiresAt));
				}
			}
		}
		using SqliteCommand delete = sqliteConnection.CreateCommand();
		delete.Transaction = transaction;
		delete.CommandText = "DELETE FROM login_session WHERE token=$token AND expires_at=$expires;";
		SqliteParameter token = delete.Parameters.Add("$token", SqliteType.Text);
		SqliteParameter expires = delete.Parameters.Add("$expires", SqliteType.Text);
		int removed = 0;
		foreach ((string sessionToken, string expiresAt) in expired)
		{
			token.Value = sessionToken;
			expires.Value = expiresAt;
			removed += delete.ExecuteNonQuery();
		}
		transaction.Commit();
		return removed;
	}

	private static AccountRecord ReadAccount(IDataRecord reader)
	{
		return new AccountRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4), DateTimeOffset.Parse(reader.GetString(5)), reader.IsDBNull(6) ? ((DateTimeOffset?)null) : new DateTimeOffset?(DateTimeOffset.Parse(reader.GetString(6))), reader.GetInt32(7) != 0);
	}

	private static LoginSessionRecord ReadSession(IDataRecord reader)
	{
		return new LoginSessionRecord(reader.GetString(0), reader.GetInt64(1), reader.GetString(2), DateTimeOffset.Parse(reader.GetString(3)), DateTimeOffset.Parse(reader.GetString(4)), reader.IsDBNull(5) ? ((uint?)null) : new uint?((uint)reader.GetInt64(5)), reader.IsDBNull(6) ? ((DateTimeOffset?)null) : new DateTimeOffset?(DateTimeOffset.Parse(reader.GetString(6))));
	}
}
