using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteActivityEventStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS account_activity_event(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_id INTEGER NOT NULL CHECK(event_id BETWEEN 1 AND 65535),\r\n    edition TEXT NOT NULL CHECK(length(edition) BETWEEN 1 AND 128),\r\n    state TEXT NOT NULL CHECK(json_valid(state)),\r\n    revision INTEGER NOT NULL CHECK(revision >= 1),\r\n    updated_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id, event_id));\r\nCREATE TABLE IF NOT EXISTS account_activity_event_claim(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_id INTEGER NOT NULL CHECK(event_id BETWEEN 1 AND 65535),\r\n    edition TEXT NOT NULL,\r\n    claim_key TEXT NOT NULL CHECK(length(claim_key) BETWEEN 1 AND 256),\r\n    character_id INTEGER NOT NULL,\r\n    fingerprint TEXT NOT NULL,\r\n    created_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id, event_id, edition, claim_key));";
		sqliteCommand.ExecuteNonQuery();
		MigrateProjectionOutboxR119(connection, transaction);
		MigrateEditionLifecycleR151(connection, transaction);
	}

	public ActivityEventRecord? Find(long account, int eventId)
	{
		using SqliteConnection connection = factory.Open();
		return Find(connection, null, account, eventId);
	}

	public bool Save(long account, int eventId, string edition, long expectedRevision, string state, long now)
	{
		Validate(eventId, edition, state);
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		if (!Write(sqliteConnection, sqliteTransaction, account, eventId, edition, expectedRevision, state, now))
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}

	public ActivityClaimStatus Claim(long account, long character, int eventId, string edition, long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail? mail, long now)
	{
		Validate(eventId, edition, state);
		if (string.IsNullOrWhiteSpace(claimKey) || claimKey.Length > 256 || string.IsNullOrEmpty(fingerprint))
		{
			throw new ArgumentException("Invalid activity claim key");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$event", eventId);
		sqliteCommand.Parameters.AddWithValue("$edition", edition);
		sqliteCommand.Parameters.AddWithValue("$key", claimKey);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return ActivityClaimStatus.NotOwned;
		}
		sqliteCommand.CommandText = "SELECT fingerprint FROM account_activity_event_claim WHERE account_id=$account AND event_id=$event AND edition=$edition AND claim_key=$key";
		if (sqliteCommand.ExecuteScalar() is string text)
		{
			return (text == fingerprint) ? ActivityClaimStatus.Replayed : ActivityClaimStatus.Conflict;
		}
		if (!Write(sqliteConnection, sqliteTransaction, account, eventId, edition, expectedRevision, state, now))
		{
			return ActivityClaimStatus.Stale;
		}
		if ((object)mail != null)
		{
			try
			{
				if (!SqliteInventoryStore.QueueMail(sqliteConnection, sqliteTransaction, account, character, mail.Request, mail.Sender, mail.Attachments, now, mail.ExpiresAt))
				{
					return ActivityClaimStatus.NotOwned;
				}
			}
			catch (InvalidDataException)
			{
				return ActivityClaimStatus.MailboxFull;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$fingerprint", fingerprint);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		sqliteCommand.CommandText = "INSERT INTO account_activity_event_claim(account_id,event_id,edition,claim_key,character_id,fingerprint,created_at)\r\nVALUES($account,$event,$edition,$key,$character,$fingerprint,$now)";
		sqliteCommand.ExecuteNonQuery();
		ArchiveMismatchedProjectionR151(sqliteConnection, sqliteTransaction, account, eventId, edition, now);
		PruneExpiredProjectionR120(sqliteConnection, sqliteTransaction, account, eventId, edition, now);
		EnqueueProjectionR119(sqliteConnection, sqliteTransaction, account, character, eventId, edition, claimKey, now);
		sqliteTransaction.Commit();
		return ActivityClaimStatus.Applied;
	}

	internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long account, ActivityStateGrant grant, long now)
	{
		ActivityEventRecord activityEventRecord = Find(connection, transaction, account, grant.Event);
		string text = grant.Update((activityEventRecord?.Edition == grant.Edition) ? activityEventRecord.State : null);
		if (text == null)
		{
			return false;
		}
		Validate(grant.Event, grant.Edition, text);
		return Write(connection, transaction, account, grant.Event, grant.Edition, activityEventRecord?.Revision ?? 0, text, now);
	}

	private static bool Write(SqliteConnection connection, SqliteTransaction transaction, long account, int eventId, string edition, long expectedRevision, string state, long now)
	{
		ActivityEventRecord activityEventRecord = Find(connection, transaction, account, eventId);
		if ((activityEventRecord?.Revision ?? 0) != expectedRevision)
		{
			return false;
		}
		FreezeEditionBeforeWriteR151(connection, transaction, account, eventId, edition, now);
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$event", eventId);
		sqliteCommand.Parameters.AddWithValue("$edition", edition);
		sqliteCommand.Parameters.AddWithValue("$state", state);
		sqliteCommand.Parameters.AddWithValue("$revision", expectedRevision + 1);
		sqliteCommand.Parameters.AddWithValue("$now", now);
		sqliteCommand.CommandText = (((object)activityEventRecord == null) ? "INSERT INTO account_activity_event(account_id,event_id,edition,state,revision,updated_at) VALUES($account,$event,$edition,$state,$revision,$now)" : "UPDATE account_activity_event SET edition=$edition,state=$state,revision=$revision,updated_at=$now WHERE account_id=$account AND event_id=$event");
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	private static ActivityEventRecord? Find(SqliteConnection connection, SqliteTransaction? transaction, long account, int eventId)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT edition,state,revision,updated_at FROM account_activity_event WHERE account_id=$account AND event_id=$event";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$event", eventId);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? new ActivityEventRecord(account, eventId, sqliteDataReader.GetString(0), sqliteDataReader.GetString(1), sqliteDataReader.GetInt64(2), sqliteDataReader.GetInt64(3)) : null;
	}

	private static void Validate(int eventId, string edition, string state)
	{
		bool flag = ((eventId < 1 || eventId > 65535) ? true : false);
		if (flag || string.IsNullOrWhiteSpace(edition) || edition.Length > 128 || string.IsNullOrEmpty(state))
		{
			throw new ArgumentException("Invalid activity state");
		}
	}
}
