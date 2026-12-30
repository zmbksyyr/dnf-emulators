using System;
using System.Buffers.Binary;
using System.IO;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteActivityEventStore(SqliteConnectionFactory factory)
{
	internal static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS account_activity_event(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_id INTEGER NOT NULL CHECK(event_id BETWEEN 1 AND 65535),\r\n    edition TEXT NOT NULL CHECK(length(edition) BETWEEN 1 AND 128),\r\n    state TEXT NOT NULL CHECK(json_valid(state)),\r\n    revision INTEGER NOT NULL CHECK(revision >= 1),\r\n    updated_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id, event_id));\r\nCREATE TABLE IF NOT EXISTS account_activity_event_claim(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_id INTEGER NOT NULL CHECK(event_id BETWEEN 1 AND 65535),\r\n    edition TEXT NOT NULL,\r\n    claim_key TEXT NOT NULL CHECK(length(claim_key) BETWEEN 1 AND 256),\r\n    character_id INTEGER NOT NULL,\r\n    fingerprint TEXT NOT NULL,\r\n    created_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id, event_id, edition, claim_key));";
		sqliteCommand.CommandText += "\r\nCREATE TABLE IF NOT EXISTS account_activity_event_progress(\r\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\r\n    event_id INTEGER NOT NULL CHECK(event_id BETWEEN 1 AND 65535),\r\n    edition TEXT NOT NULL CHECK(length(edition) BETWEEN 1 AND 128),\r\n    record_key TEXT NOT NULL CHECK(length(record_key) BETWEEN 1 AND 256),\r\n    fingerprint TEXT NOT NULL CHECK(length(fingerprint) BETWEEN 1 AND 256),\r\n    created_at INTEGER NOT NULL,\r\n    PRIMARY KEY(account_id,event_id,edition,record_key));";
		sqliteCommand.ExecuteNonQuery();
	}

	public ActivityEventRecord? Find(long account, int eventId)
	{
		using SqliteConnection connection = factory.Open();
		return Find(connection, null, account, eventId);
	}

	/// <summary>Read state and its edition-scoped receipts in one SQLite snapshot.</summary>
	public (ActivityEventRecord? State, IReadOnlyList<string> Claims) Snapshot(long account, int eventId)
	{
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
		ActivityEventRecord? state = Find(connection, transaction, account, eventId);
		List<string> claims = new();
		if (state != null)
		{
			using SqliteCommand command = connection.CreateCommand();
			command.Transaction = transaction;
			command.CommandText = "SELECT claim_key FROM account_activity_event_claim WHERE account_id=$a AND event_id=$e AND edition=$v ORDER BY claim_key";
			command.Parameters.AddWithValue("$a", account);
			command.Parameters.AddWithValue("$e", eventId);
			command.Parameters.AddWithValue("$v", state.Edition);
			using SqliteDataReader row = command.ExecuteReader();
			while (row.Read()) claims.Add(row.GetString(0));
		}
		transaction.Commit();
		return (state, claims);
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

	public ActivityClaimStatus RecordProgress(long account, int eventId, string edition, long expectedRevision, string state, string recordKey, string fingerprint, long now)
	{
		Validate(eventId, edition, state);
		if (string.IsNullOrWhiteSpace(recordKey) || recordKey.Length > 256 || string.IsNullOrWhiteSpace(fingerprint) || fingerprint.Length > 256)
		{
			throw new ArgumentException("Invalid activity progress receipt");
		}
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$event", eventId);
		command.Parameters.AddWithValue("$edition", edition);
		command.Parameters.AddWithValue("$key", recordKey);
		command.CommandText = "SELECT fingerprint FROM account_activity_event_progress WHERE account_id=$account AND event_id=$event AND edition=$edition AND record_key=$key";
		if (command.ExecuteScalar() is string priorFingerprint)
		{
			return priorFingerprint == fingerprint ? ActivityClaimStatus.Replayed : ActivityClaimStatus.Conflict;
		}
		if (!Write(connection, transaction, account, eventId, edition, expectedRevision, state, now))
		{
			return ActivityClaimStatus.Stale;
		}
		command.Parameters.AddWithValue("$fingerprint", fingerprint);
		command.Parameters.AddWithValue("$now", now);
		command.CommandText = "INSERT INTO account_activity_event_progress(account_id,event_id,edition,record_key,fingerprint,created_at) VALUES($account,$event,$edition,$key,$fingerprint,$now)";
		command.ExecuteNonQuery();
		transaction.Commit();
		return ActivityClaimStatus.Applied;
	}

	public ActivityClaimStatus Claim(long account, long character, int eventId, string edition, long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail? mail, long now)
	{
		return ClaimCore(account, character, eventId, edition, expectedRevision, state, claimKey, fingerprint, mail, now, null, null, null);
	}

	/// <summary>Preserves the legacy CLR entry while allowing a caller-bound lifetime check.</summary>
	public ActivityClaimStatus Claim(long account, long character, int eventId, string edition, long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail? mail, long now, Action? ensureCurrent)
	{
		return ClaimCore(account, character, eventId, edition, expectedRevision, state, claimKey, fingerprint, mail, now, null, null, ensureCurrent);
	}

	/// <summary>
	/// Atomically consumes one stackable inventory item and commits the activity state,
	/// idempotency claim, and reward mail. The caller supplies an exact inventory snapshot
	/// and a stable claim key; this store never infers a client request identifier.
	/// </summary>
	public ActivityClaimStatus ClaimWithInventoryConsumption(long account, long character, int eventId, string edition, long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail mail, long now, uint consumedItem, InventoryConsumption consumption, Action? ensureCurrent = null)
	{
		ArgumentNullException.ThrowIfNull(mail);
		ArgumentNullException.ThrowIfNull(consumption);
		if (consumedItem == 0 || !IsSingleItemConsumption(consumedItem, consumption))
		{
			throw new ArgumentException("Inventory debit must consume exactly one item from the supplied snapshot", nameof(consumption));
		}
		return ClaimCore(account, character, eventId, edition, expectedRevision, state, claimKey, fingerprint, mail, now, consumedItem, consumption, ensureCurrent);
	}

	// Account-wide collection. Verify real hatched pet inventory under the same write
	// transaction as the claim and mail; neither unopened boxes nor draw history qualify.
	public ActivityClaimStatus ClaimSnowMageCollection(long account, long character, string edition,
		long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail mail,
		long now, uint[] requiredPets, Action? ensureCurrent = null)
	{
		ArgumentNullException.ThrowIfNull(mail);
		if (requiredPets == null || requiredPets.Length is not (4 or 6 or 12)) return ActivityClaimStatus.Conflict;
		return ClaimCore(account, character, 2567, edition, expectedRevision, state, claimKey, fingerprint,
			mail, now, null, null, ensureCurrent, (uint[])requiredPets.Clone());
	}

	private static bool HasSnowMages(SqliteConnection db, SqliteTransaction tx, long account, uint[] pets)
	{
		var missing = new HashSet<uint>(pets);
		if (missing.Count != pets.Length || missing.Contains(0)) return false;
		using var query = db.CreateCommand();
		query.Transaction = tx;
		query.CommandText = """
			SELECT i.item_id,i.state FROM character_item i JOIN character c USING(character_id)
			WHERE c.account_id=$account AND ((i.space=7 AND i.slot BETWEEN 0 AND 319) OR (i.space=3 AND i.slot=26))
			""";
		query.Parameters.AddWithValue("$account", account);
		using var row = query.ExecuteReader();
		while (row.Read())
		{
			long value = row.GetInt64(0);
			if (value <= 0 || value > uint.MaxValue || !missing.Contains((uint)value)) continue;
			if (row.GetValue(1) is not byte[] bytes || bytes.Length != 212 ||
				BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(2)) != (uint)value) continue;
			missing.Remove((uint)value);
			if (missing.Count == 0) return true;
		}
		return false;
	}

	    /// <summary>One transaction for the ACT885 reward and its pinned ACT389 progress sources.</summary>
    public ActivityClaimStatus ClaimWithLinkedProgress(long account, long character, int eventId, string edition,
        long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail mail, long now,
        System.Collections.Generic.IReadOnlyList<ActivityStateGrant> additions, Action? ensureCurrent = null)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(additions);
        var snapshot = System.Linq.Enumerable.ToArray(additions);
        if (eventId != 885 || snapshot.Length == 0 || snapshot.Length > 128)
            throw new ArgumentException("Unexpected linked activity source", nameof(additions));
        foreach (ActivityStateGrant grant in snapshot)
            if (grant is null || grant.Event != 389 || !grant.RequireMatchingEdition ||
                string.IsNullOrWhiteSpace(grant.Edition) || string.IsNullOrWhiteSpace(grant.RecordKey) ||
                string.IsNullOrWhiteSpace(grant.Fingerprint) || grant.Update is null)
                throw new ArgumentException("Unexpected linked activity grant", nameof(additions));
        return ClaimCore(account, character, eventId, edition, expectedRevision, state, claimKey, fingerprint,
            mail, now, null, null, ensureCurrent, linkedProgress: snapshot);
    }

    private ActivityClaimStatus ClaimCore(long account, long character, int eventId, string edition, long expectedRevision, string state, string claimKey, string fingerprint, ActivityRewardMail mail, long now, uint? consumedItem, InventoryConsumption consumption, Action? ensureCurrent, uint[]? collectionPets = null, ActivityStateGrant[]? linkedProgress = null)
	{
		Validate(eventId, edition, state);
		if (string.IsNullOrWhiteSpace(claimKey) || claimKey.Length > 256 || string.IsNullOrEmpty(fingerprint))
		{
			throw new ArgumentException("Invalid activity claim key");
		}
		if (consumedItem.HasValue != (consumption != null))
		{
			throw new ArgumentException("Activity inventory debit is incomplete");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		// The write lock may have outlived the original authenticated selection.
		ensureCurrent?.Invoke();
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
		if (collectionPets != null && !HasSnowMages(sqliteConnection, sqliteTransaction, account, collectionPets))
		{
			return ActivityClaimStatus.Conflict;
		}
		if (!Write(sqliteConnection, sqliteTransaction, account, eventId, edition, expectedRevision, state, now))
		{
			return ActivityClaimStatus.Stale;
		}
		if (consumption != null && !ConsumeInventoryItem(sqliteConnection, sqliteTransaction, account, character, consumption))
		{
			return ActivityClaimStatus.Conflict;
		}
		if (consumption != null && SqliteAccountCommonItemStore.IsAccountSpace(consumption.Before.Address.Space))
		{
			SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		}
        if (linkedProgress != null)
        {
            foreach (ActivityStateGrant grant in linkedProgress)
            {
                // Check the target edition before Apply's idempotency fast path.
                ActivityEventRecord current = Find(sqliteConnection, sqliteTransaction, account, grant.Event);
                if (current != null && current.Edition != grant.Edition &&
                    !(grant.EmptyMigrationEdition != null && current.Edition == grant.EmptyMigrationEdition &&
                      string.Equals(current.State.Trim(), "{}", StringComparison.Ordinal)))
                    return ActivityClaimStatus.Conflict;
                if (!Apply(sqliteConnection, sqliteTransaction, account, grant, now))
                    return ActivityClaimStatus.Conflict;
            }
        }
		if ((object)mail != null)
		{
			try
			{
				if (!SqliteInventoryStore.QueueMail(sqliteConnection, sqliteTransaction, account, character, mail.Request, "GM", mail.Attachments, now, mail.ExpiresAt, mail.Body))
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
		// A failure here disposes the whole state/mail/receipt transaction without committing.
		ensureCurrent?.Invoke();
		sqliteTransaction.Commit();
		return ActivityClaimStatus.Applied;
	}

	public ActivityClaimStatus ClaimTownDecoration(long account, long character, string edition, long expectedRevision,
        string state, string claimKey, string fingerprint, ActivityRewardMail mail, long now, InventoryConsumption debit)
    {
        if (debit.Before.Address.Space is not (0 or 44) || !IsSingleItemConsumption(490042133, debit, 2))
            throw new ArgumentException("Invalid town decoration cost", nameof(debit));
        return ClaimCore(account, character, 2832, edition, expectedRevision, state, claimKey, fingerprint, mail, now, 490042133, debit, null);
    }

    private static bool IsSingleItemConsumption(uint item, InventoryConsumption consumption, uint quantity = 1)
	{
		InventoryItemRecord before = consumption.Before;
		byte[] state = before.State;
		if (before.Instance <= 0 || before.Item != item || before.Address.Slot < 0 || state.Length != 212 || before.Sockets.Length != 0 || before.Auxiliary.Length != 0 || before.AvatarSuffix != 0 || (before.Fusion != null && before.Fusion.Length != 0) || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != item)
		{
			return false;
		}
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
		if (count < quantity || count > int.MaxValue)
		{
			return false;
		}
		byte[] remaining = consumption.Remaining;
		if (count == quantity)
		{
			return remaining == null;
		}
		return remaining != null && remaining.Length == 212 && ((ReadOnlySpan<byte>)state.AsSpan(0, 6)).SequenceEqual((ReadOnlySpan<byte>)remaining.AsSpan(0, 6)) && BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(2)) == item && BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(6)) == count - quantity && ((ReadOnlySpan<byte>)state.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)remaining.AsSpan(10));
	}

	private static bool ConsumeInventoryItem(SqliteConnection connection, SqliteTransaction transaction, long account, long character, InventoryConsumption consumption)
	{
		InventoryItemRecord before = consumption.Before;
		if (SqliteAccountCommonItemStore.IsAccountSpace(before.Address.Space))
		{
			return SqliteAccountCommonItemStore.Replace(connection, transaction, account, before, consumption.Remaining);
		}
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$instance", before.Instance);
		command.Parameters.AddWithValue("$item", before.Item);
		command.Parameters.AddWithValue("$space", before.Address.Space);
		command.Parameters.AddWithValue("$slot", before.Address.Slot);
		command.Parameters.AddWithValue("$state", before.State);
		command.Parameters.AddWithValue("$sockets", before.Sockets);
		command.Parameters.AddWithValue("$auxiliary", before.Auxiliary);
		command.Parameters.AddWithValue("$fusion", before.Fusion ?? Array.Empty<byte>());
		command.Parameters.AddWithValue("$avatarSuffix", (long)before.AvatarSuffix);
		if (consumption.Remaining == null)
		{
			command.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=$fusion AND avatar_suffix=$avatarSuffix";
		}
		else
		{
			command.Parameters.AddWithValue("$remaining", consumption.Remaining);
			command.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$state AND sockets=$sockets AND auxiliary=$auxiliary AND fusion=$fusion AND avatar_suffix=$avatarSuffix";
		}
		return command.ExecuteNonQuery() == 1;
	}

	internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long account, ActivityStateGrant grant, long now)
	{
		if (grant.RecordKey != null)
		{
			if (grant.RecordKey.Length is 0 or > 256 || string.IsNullOrWhiteSpace(grant.Fingerprint) || grant.Fingerprint.Length > 256)
			{
				throw new ArgumentException("Invalid activity progress receipt", nameof(grant));
			}
			using SqliteCommand receipt = connection.CreateCommand();
			receipt.Transaction = transaction;
			receipt.CommandText = "SELECT fingerprint FROM account_activity_event_progress WHERE account_id=$account AND event_id=$event AND edition=$edition AND record_key=$key";
			receipt.Parameters.AddWithValue("$account", account);
			receipt.Parameters.AddWithValue("$event", grant.Event);
			receipt.Parameters.AddWithValue("$edition", grant.Edition);
			receipt.Parameters.AddWithValue("$key", grant.RecordKey);
			if (receipt.ExecuteScalar() is string fingerprint)
			{
				return fingerprint == grant.Fingerprint;
			}
		}
		ActivityEventRecord activityEventRecord = Find(connection, transaction, account, grant.Event);
		if (grant.RequireMatchingEdition && activityEventRecord != null && activityEventRecord.Edition != grant.Edition
            && !(grant.EmptyMigrationEdition != null && activityEventRecord.Edition == grant.EmptyMigrationEdition
                && string.Equals(activityEventRecord.State.Trim(), "{}", StringComparison.Ordinal)))
		{
			return false;
		}
		string text = grant.Update((activityEventRecord?.Edition == grant.Edition) ? activityEventRecord.State : null);
		if (text == null)
		{
			return false;
		}
		Validate(grant.Event, grant.Edition, text);
		if (!Write(connection, transaction, account, grant.Event, grant.Edition, activityEventRecord?.Revision ?? 0, text, now))
		{
			return false;
		}
		if (grant.RecordKey != null)
		{
			using SqliteCommand receipt = connection.CreateCommand();
			receipt.Transaction = transaction;
			receipt.CommandText = "INSERT INTO account_activity_event_progress(account_id,event_id,edition,record_key,fingerprint,created_at) VALUES($account,$event,$edition,$key,$fingerprint,$now)";
			receipt.Parameters.AddWithValue("$account", account);
			receipt.Parameters.AddWithValue("$event", grant.Event);
			receipt.Parameters.AddWithValue("$edition", grant.Edition);
			receipt.Parameters.AddWithValue("$key", grant.RecordKey);
			receipt.Parameters.AddWithValue("$fingerprint", grant.Fingerprint!);
			receipt.Parameters.AddWithValue("$now", now);
			receipt.ExecuteNonQuery();
		}
		return true;
	}

	private static bool Write(SqliteConnection connection, SqliteTransaction transaction, long account, int eventId, string edition, long expectedRevision, string state, long now)
	{
		ActivityEventRecord activityEventRecord = Find(connection, transaction, account, eventId);
		if ((activityEventRecord?.Revision ?? 0) != expectedRevision)
		{
			return false;
		}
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
