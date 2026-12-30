using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;



















































/// <summary>账号级优惠券余额。Coupon 是外部注入 id；本文件不定义券种语义。</summary>
public sealed record EndkeeperCouponsCn115(long Account, int Coupon, long Balance, long UpdatedAt);

/// <summary>一个角色的 endkeeper 进度快照。</summary>
public sealed record EndkeeperProgressCn115(long Character, int Clears, long LastEnterAt, int Entries);

public enum EndkeeperStatus
{
	Allowed = 1,
	LevelTooLow = 2,
	PartyTooSmall = 3,
	PartyTooLarge = 4,
	InsufficientCoupons = 5,
	UnknownCoupon = 6,
	DuplicateOperation = 7,
	InvalidIdentity = 8
}

public sealed record EndkeeperOutcome(EndkeeperStatus Status, long Balance = 0L)
{
	public bool Ok => Status == EndkeeperStatus.Allowed;
}

public sealed class Cn115EndkeeperStore(SqliteConnectionFactory factory)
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
			command.CommandText = """
				CREATE TABLE IF NOT EXISTS cn115_endkeeper_coupon(
					account_id INTEGER NOT NULL,
					coupon     INTEGER NOT NULL,
					balance    INTEGER NOT NULL,
					updated_at INTEGER NOT NULL,
					PRIMARY KEY(account_id, coupon)
				);
				CREATE TABLE IF NOT EXISTS cn115_endkeeper_coupon_ledger(
					account_id    INTEGER NOT NULL,
					operation_key TEXT NOT NULL,
					coupon        INTEGER NOT NULL,
					delta         INTEGER NOT NULL,
					balance_after INTEGER NOT NULL,
					reason        TEXT NOT NULL,
					created_at    INTEGER NOT NULL,
					PRIMARY KEY(account_id, operation_key)
				);
				CREATE TABLE IF NOT EXISTS cn115_endkeeper_progress(
					character_id  INTEGER PRIMARY KEY,
					account_id    INTEGER NOT NULL,
					clears        INTEGER NOT NULL DEFAULT 0,
					entries       INTEGER NOT NULL DEFAULT 0,
					last_enter_at INTEGER NOT NULL DEFAULT 0
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public long Balance(long account, int coupon)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT balance FROM cn115_endkeeper_coupon WHERE account_id=$a AND coupon=$c";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$c", coupon);
		object? value = command.ExecuteScalar();
		return value is null ? 0L : Convert.ToInt64(value);
	}

	public bool OperationSeen(long account, string operationKey)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_endkeeper_coupon_ledger WHERE account_id=$a AND operation_key=$k LIMIT 1";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$k", operationKey);
		return command.ExecuteScalar() is not null;
	}

	/// <summary>一条事务同时写余额与流水：不会出现「流水有、余额没变」。</summary>
	public long Apply(long account, int coupon, long delta, string operationKey, string reason, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		long balance;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT balance FROM cn115_endkeeper_coupon WHERE account_id=$a AND coupon=$c";
			read.Parameters.AddWithValue("$a", account);
			read.Parameters.AddWithValue("$c", coupon);
			object? value = read.ExecuteScalar();
			balance = value is null ? 0L : Convert.ToInt64(value);
		}
		balance += delta;
		using (SqliteCommand upsert = connection.CreateCommand())
		{
			upsert.Transaction = transaction;
			upsert.CommandText = """
				INSERT INTO cn115_endkeeper_coupon(account_id,coupon,balance,updated_at) VALUES($a,$c,$b,$now)
				ON CONFLICT(account_id,coupon) DO UPDATE SET balance=excluded.balance, updated_at=excluded.updated_at
				""";
			upsert.Parameters.AddWithValue("$a", account);
			upsert.Parameters.AddWithValue("$c", coupon);
			upsert.Parameters.AddWithValue("$b", balance);
			upsert.Parameters.AddWithValue("$now", now);
			upsert.ExecuteNonQuery();
		}
		using (SqliteCommand ledger = connection.CreateCommand())
		{
			ledger.Transaction = transaction;
			ledger.CommandText = """
				INSERT INTO cn115_endkeeper_coupon_ledger(account_id,operation_key,coupon,delta,balance_after,reason,created_at)
				VALUES($a,$k,$c,$d,$b,$r,$now)
				""";
			ledger.Parameters.AddWithValue("$a", account);
			ledger.Parameters.AddWithValue("$k", operationKey);
			ledger.Parameters.AddWithValue("$c", coupon);
			ledger.Parameters.AddWithValue("$d", delta);
			ledger.Parameters.AddWithValue("$b", balance);
			ledger.Parameters.AddWithValue("$r", reason);
			ledger.Parameters.AddWithValue("$now", now);
			ledger.ExecuteNonQuery();
		}
		transaction.Commit();
		return balance;
	}

	public EndkeeperProgressCn115 Progress(long account, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT clears,entries,last_enter_at FROM cn115_endkeeper_progress WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return new EndkeeperProgressCn115(character, 0, 0L, 0);
		}
		return new EndkeeperProgressCn115(character, reader.GetInt32(0), reader.GetInt64(2), reader.GetInt32(1));
	}

	public void MarkEntry(long account, long character, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_endkeeper_progress(character_id,account_id,clears,entries,last_enter_at)
			VALUES($c,$a,0,1,$now)
			ON CONFLICT(character_id) DO UPDATE SET
				entries=cn115_endkeeper_progress.entries+1, last_enter_at=excluded.last_enter_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public void MarkClear(long account, long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_endkeeper_progress(character_id,account_id,clears,entries,last_enter_at)
			VALUES($c,$a,1,0,0)
			ON CONFLICT(character_id) DO UPDATE SET clears=cn115_endkeeper_progress.clears+1
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		command.ExecuteNonQuery();
	}
}

public sealed class Cn115Endkeeper(Cn115EndkeeperStore store, IProtocolLog log)
{
	/// <summary>PVF: [name] &lt;2::name_EndkeeperofOrder&gt;</summary>
	public const string DungeonNameKey = "EndkeeperofOrder";

	/// <summary>PVF: [minimum required level] 115</summary>
	public const int MinimumLevel = 115;

	/// <summary>PVF: [basis level] 145（仅展示用，不参与准入）</summary>
	public const int BasisLevel = 145;

	/// <summary>PVF: [recommend party] between 1 4</summary>
	public const int MinParty = 1;

	public const int MaxParty = 4;

	/// <summary>PVF: [hunt boss] 109019266 1 —— 通关条件。</summary>
	public const uint ClearBoss = 109019266u;

	/// <summary>PVF: [seal door map index] 100016614</summary>
	public const uint SealDoorMap = 100016614u;

	/// <summary>PVF: [maze chance rate] 992857</summary>
	public const int MazeChanceRate = 992857;

	/// <summary>PVF: 副本目录前缀，用于日志定位。</summary>
	public const string ContentRoot = "contents/2026/endkeeperoforder";

	






	public static ReadOnlyMemory<byte> ReentryState { get; } = Convert.FromHexString("0001000000000100000000000000000000000000000000000000");

	/// <summary>可用的券种集合。未注入 ⇒ 任何券种都按 UnknownCoupon 拒绝（不造 id）。</summary>
	public IReadOnlyCollection<int>? Coupons { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public long Balance(long account, int coupon)
	{
		return store.Balance(account, coupon);
	}

	/// <summary>
	/// 入场判定。只做 PVF 能证明的两件事：等级与队伍规模。
	/// 未绑定原生入场：扣券时点与前置副本条件均无可验证的请求，
	///   所以这里不扣券；扣券要走 <see cref="SpendCoupon"/> 由调用方在同一事务里做。
	/// </summary>
	public EndkeeperOutcome CheckEntry(CharacterRecord character, int partySize)
	{
		if (character.Id <= 0)
		{
			return new EndkeeperOutcome(EndkeeperStatus.InvalidIdentity);
		}
		if (character.Level < MinimumLevel)
		{
			return new EndkeeperOutcome(EndkeeperStatus.LevelTooLow);
		}
		if (partySize < MinParty)
		{
			return new EndkeeperOutcome(EndkeeperStatus.PartyTooSmall);
		}
		if (partySize > MaxParty)
		{
			return new EndkeeperOutcome(EndkeeperStatus.PartyTooLarge);
		}
		return new EndkeeperOutcome(EndkeeperStatus.Allowed);
	}

	/// <summary>入场记账（不扣券、不发奖）。</summary>
	public void Enter(long account, long character)
	{
		store.MarkEntry(account, character, Clock());
		log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"character={character} enter dungeon={DungeonNameKey}", 0L);
	}

	public void Clear(long account, long character)
	{
		store.MarkClear(account, character);
		log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"character={character} clear dungeon={DungeonNameKey}", 0L);
	}

	/// <summary>
	/// 券入账。operationKey 幂等：同一请求 ID 重放不会二次加券。
	/// 券如果最终是**物品**形态，必须由调用方走 Cn115ContentRewards 投递层，
	/// 这里只维护账号计数器与流水，不碰背包。
	/// </summary>
	public EndkeeperOutcome Grant(long account, int coupon, long count, string operationKey, string reason = "grant")
	{
		if (account <= 0 || count <= 0)
		{
			return new EndkeeperOutcome(EndkeeperStatus.InvalidIdentity);
		}
		if (!ValidKey(operationKey))
		{
			return new EndkeeperOutcome(EndkeeperStatus.InvalidIdentity);
		}
		if (Coupons is not null && !Coupons.Contains(coupon))
		{
			return new EndkeeperOutcome(EndkeeperStatus.UnknownCoupon);
		}
		if (store.OperationSeen(account, operationKey))
		{
			return new EndkeeperOutcome(EndkeeperStatus.DuplicateOperation, store.Balance(account, coupon));
		}
		long balance = store.Apply(account, coupon, count, operationKey, reason, Clock());
		log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"account={account} coupon={coupon} +{count} => {balance}", 0L);
		return new EndkeeperOutcome(EndkeeperStatus.Allowed, balance);
	}

	/// <summary>券消耗。余额不足不落库。</summary>
	public EndkeeperOutcome SpendCoupon(long account, int coupon, long count, string operationKey)
	{
		if (account <= 0 || count <= 0)
		{
			return new EndkeeperOutcome(EndkeeperStatus.InvalidIdentity);
		}
		if (!ValidKey(operationKey))
		{
			return new EndkeeperOutcome(EndkeeperStatus.InvalidIdentity);
		}
		if (store.OperationSeen(account, operationKey))
		{
			return new EndkeeperOutcome(EndkeeperStatus.DuplicateOperation, store.Balance(account, coupon));
		}
		long balance = store.Balance(account, coupon);
		if (balance < count)
		{
			return new EndkeeperOutcome(EndkeeperStatus.InsufficientCoupons, balance);
		}
		long after = store.Apply(account, coupon, -count, operationKey, "spend", Clock());
		log.Write(ProtocolLogLevel.Info, "ENDKEEPER", $"account={account} coupon={coupon} -{count} => {after}", 0L);
		return new EndkeeperOutcome(EndkeeperStatus.Allowed, after);
	}

	public EndkeeperProgressCn115 Progress(long account, long character)
	{
		return store.Progress(account, character);
	}

	private static bool ValidKey(string key)
	{
		return !string.IsNullOrWhiteSpace(key) && key.Length <= 64;
	}
}





public sealed class Cn115EndkeeperHandler(Cn115Endkeeper endkeeper, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// No pinned entry request; an ordinary scene event must not debit a coupon.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115Endkeeper has no native request binding in this baseline.");
	}
}
