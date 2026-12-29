using System;
using DNF115CN.Protocol.Game;
using System.IO;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Local character-slot ledger only. Recruitment leave (C657) is not a slot
/// purchase, and this ledger supplies no client-initiated slot grants.
/// </summary>
public sealed record CharacterSlotLedger(long AccountId, int Base, int Extra, int Maximum)
{
	public int Effective
	{
		get
		{
			if (Base < 0 || Extra < 0 || Maximum < Base || Maximum > CharacterRosterCn115.MaximumEntries)
				throw new InvalidDataException("Invalid local roster capacity");
			return (int)Math.Min((long)Base + Extra, Maximum);
		}
	}

	public bool IsFull(int characterCount)
	{
		return characterCount >= Effective;
	}
}

public sealed class Cn115CharacterSlotStore(SqliteConnectionFactory factory)
{
	private readonly object gate = new();
	private bool migrated;

	public void EnsureSchema()
	{
		lock (gate)
		{
			if (migrated)
			{
				return;
			}
			using SqliteConnection connection = factory.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = "CREATE TABLE IF NOT EXISTS account_character_slot(\r\n    account_id INTEGER PRIMARY KEY,\r\n    extra INTEGER NOT NULL DEFAULT 0 CHECK(extra>=0),\r\n    updated_at INTEGER NOT NULL)";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public int Extra(long accountId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT extra FROM account_character_slot WHERE account_id=$account";
		command.Parameters.AddWithValue("$account", accountId);
		object? value = command.ExecuteScalar();
		if (value is null || value is DBNull)
		{
			return 0;
		}
		long extra = Convert.ToInt64(value);
		if (extra < 0 || extra > CharacterRosterCn115.MaximumEntries)
			throw new InvalidDataException("Invalid stored roster capacity");
		return (int)extra;
	}

	// Local entitlement only. Serialized by SQLite, not by a per-instance lock:
	// two independent stores must not overwrite each other's increment.
	public int Add(long accountId, int delta, int maximumExtra, long nowUnix)
	{
		if (delta is <= 0 or > CharacterRosterCn115.MaximumEntries || maximumExtra is < 0 or > CharacterRosterCn115.MaximumEntries)
			throw new InvalidDataException("Invalid local slot grant");
		EnsureSchema();
		using SqliteConnection db = factory.Open();
		using SqliteCommand cmd = db.CreateCommand();
		cmd.CommandText = """
			INSERT INTO account_character_slot(account_id,extra,updated_at)
			SELECT account_id, min($delta,$maximum), $now FROM account WHERE account_id=$account
			ON CONFLICT(account_id) DO UPDATE SET
			    extra=max(extra,min(extra+$delta,$maximum)),
			    updated_at=CASE WHEN extra<$maximum THEN $now ELSE updated_at END
			WHERE extra BETWEEN 0 AND $bound
			RETURNING extra
			""";
		cmd.Parameters.AddWithValue("$account",accountId);
		cmd.Parameters.AddWithValue("$delta",delta);
		cmd.Parameters.AddWithValue("$maximum",maximumExtra);
		cmd.Parameters.AddWithValue("$bound",CharacterRosterCn115.MaximumEntries);
		cmd.Parameters.AddWithValue("$now",nowUnix);
		return Convert.ToInt32(cmd.ExecuteScalar() ?? throw new InvalidDataException("Missing account or invalid roster ledger"));
	}
}

public sealed class Cn115CharacterSlots(Cn115CharacterSlotStore store, ICharacterStore characters, IProtocolLog log)
{
	// The server supplies the baseline from its own mode-2 roster header.
	public int BaseCapacity { get; init; }
	public int MaximumCapacity { get; init; } = CharacterRosterCn115.MaximumEntries;

	public Func<long> Clock { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public CharacterSlotLedger Ledger(long accountId)
	{
		return new CharacterSlotLedger(accountId, BaseCapacity, store.Extra(accountId), MaximumCapacity);
	}

	/// <summary>账户现有角色数 vs 有效容量。</summary>
	public (CharacterSlotLedger Ledger, int Count, bool Full) Status(long accountId)
	{
		CharacterSlotLedger ledger = Ledger(accountId);
		int count = characters.List(accountId).Count;
		return (ledger, count, ledger.IsFull(count));
	}

	public CharacterSlotLedger Grant(long accountId, int slots)
	{
		if (slots <= 0 || slots > MaximumCapacity)
		{
			throw new InvalidDataException("Character slot grant is outside the accepted range");
		}
		int extra = store.Add(accountId, slots, MaximumCapacity - BaseCapacity, Clock());
		log.Write(ProtocolLogLevel.Info, "CHARACTER-SLOTS", $"account={accountId} granted={slots} extra={extra}", 0L);
		return new CharacterSlotLedger(accountId, BaseCapacity, extra, MaximumCapacity);
	}
}
