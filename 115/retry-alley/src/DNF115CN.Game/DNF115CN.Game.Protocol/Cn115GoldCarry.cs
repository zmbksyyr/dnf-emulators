using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;















































public enum GoldCarryStatus
{
	Allowed = 1,
	InsufficientGold = 2,
	AtMaximum = 3,
	LimitUnavailable = 4,
	Overflow = 5,
	DuplicateOperation = 6,
	InvalidIdentity = 7
}


public sealed record GoldCarryOutcome(GoldCarryStatus Status, int Tier = 0, long Limit = 0L, long Cost = 0L)
{
	public bool Ok => Status is GoldCarryStatus.Allowed;
}

public sealed class Cn115GoldCarryStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_gold_carry(
					character_id INTEGER PRIMARY KEY,
					account_id   INTEGER NOT NULL,
					tier         INTEGER NOT NULL DEFAULT 0,
					updated_at   INTEGER NOT NULL
				);
				CREATE TABLE IF NOT EXISTS cn115_gold_carry_ledger(
					character_id  INTEGER NOT NULL,
					operation_key TEXT NOT NULL,
					tier_before   INTEGER NOT NULL,
					tier_after    INTEGER NOT NULL,
					cost          INTEGER NOT NULL,
					created_at    INTEGER NOT NULL,
					PRIMARY KEY(character_id, operation_key)
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public int Tier(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT tier FROM cn115_gold_carry WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		object? value = command.ExecuteScalar();
		return value is null ? 0 : Convert.ToInt32(value);
	}

	public bool OperationSeen(long character, string operationKey)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_gold_carry_ledger WHERE character_id=$c AND operation_key=$k LIMIT 1";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$k", operationKey);
		return command.ExecuteScalar() is not null;
	}

	/// <summary>提一级并在同一事务写凭据：重放同一 operation key 不会提两级。</summary>
	public int Advance(long account, long character, string operationKey, long cost, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		int before;
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT tier FROM cn115_gold_carry WHERE character_id=$c";
			read.Parameters.AddWithValue("$c", character);
			object? value = read.ExecuteScalar();
			before = value is null ? 0 : Convert.ToInt32(value);
		}
		int after = before + 1;
		using (SqliteCommand upsert = connection.CreateCommand())
		{
			upsert.Transaction = transaction;
			upsert.CommandText = """
				INSERT INTO cn115_gold_carry(character_id,account_id,tier,updated_at) VALUES($c,$a,$t,$now)
				ON CONFLICT(character_id) DO UPDATE SET tier=excluded.tier, updated_at=excluded.updated_at
				""";
			upsert.Parameters.AddWithValue("$c", character);
			upsert.Parameters.AddWithValue("$a", account);
			upsert.Parameters.AddWithValue("$t", after);
			upsert.Parameters.AddWithValue("$now", now);
			upsert.ExecuteNonQuery();
		}
		using (SqliteCommand ledger = connection.CreateCommand())
		{
			ledger.Transaction = transaction;
			ledger.CommandText = """
				INSERT INTO cn115_gold_carry_ledger(character_id,operation_key,tier_before,tier_after,cost,created_at)
				VALUES($c,$k,$b,$t,$cost,$now)
				""";
			ledger.Parameters.AddWithValue("$c", character);
			ledger.Parameters.AddWithValue("$k", operationKey);
			ledger.Parameters.AddWithValue("$b", before);
			ledger.Parameters.AddWithValue("$t", after);
			ledger.Parameters.AddWithValue("$cost", cost);
			ledger.Parameters.AddWithValue("$now", now);
			ledger.ExecuteNonQuery();
		}
		transaction.Commit();
		return after;
	}
}

public sealed class Cn115GoldCarry(Cn115GoldCarryStore store, IProtocolLog log)
{
	/// <summary>
	/// 扩容单价。证据：re109/109_server_json_keys.txt:103
	///   game.bootstrap.goldCarryExpansionCost = 5000000
	/// </summary>
	public const long ExpansionCost = 5000000L;

	/// <summary>
	/// 金币存档上限（u32）。证据 0x6169164「金币必须在 0 到 4294967295 之间。」
	/// 注意：这是**钱包**物理上限，不是携带上限，两者不能混用。
	/// </summary>
	public const long WalletMaximum = 4294967295L;

	/// <summary>
	/// bootstrap 的携带状态不透明体。证据：109_server_json_keys.txt:104
	///   game.bootstrap.goldCarryStateOpaqueHex = '3e745e7a40'（5 字节）
	/// 位义未取证 ⇒ 原样复现，不解释、不参与计算。
	/// </summary>
	public static ReadOnlyMemory<byte> StateOpaque { get; } = Convert.FromHexString("3e745e7a40");

	/// <summary>
	/// 携带上限来源：等级 + 已扩容档位 → 上限金币数。
	/// 未注入 ⇒ LimitUnavailable（PVF 0 命中，server.json 只有单价）。
	/// </summary>
	// [SERVER_POLICY] Local play starts with the full unsigned 32-bit wallet capacity.
    // Expansion at this capacity returns AtMaximum without charging the wallet.
    public Func<int, int, long>? Limit { get; init; } = static (_, _) => WalletMaximum;

	/// <summary>可扩容到的最大档位。无证据，默认 0 表示「不可再扩」，由部署方显式打开。</summary>
	public int MaxTier { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public GoldCarryOutcome Current(CharacterRecord character)
	{
		int tier = store.Tier(character.Id);
		if (Limit is null)
		{
			return new GoldCarryOutcome(GoldCarryStatus.LimitUnavailable, tier);
		}
		long limit = Limit(character.Level, tier);
		if (limit <= 0 || limit > WalletMaximum)
		{
			// 上限必须落在钱包 u32 之内，否则这个「上限」没有意义。
			return new GoldCarryOutcome(GoldCarryStatus.Overflow, tier, limit);
		}
		return new GoldCarryOutcome(GoldCarryStatus.Allowed, tier, limit);
	}

	/// <summary>
	/// 判定一次扩容。
	/// <para>
	/// <paramref name="gold"/> 是调用方**此刻**的钱包余额（本文件不读钱包）。
	/// 返回 Allowed 时 <see cref="GoldCarryOutcome.Cost"/> 就是本次应扣的钱；
	/// 真正的扣款必须由调用方在「角色钱包与账号金库同事务」的既有钱包路径里完成
	/// （证据 0x61691ec / 0x6167ad4：绝对赋值、重放幂等、不增发）。
	/// 本文件只维护档位账本，**绝不**在这里加钱/减钱。
	/// </para>
	/// </summary>
	public GoldCarryOutcome Expand(CharacterRecord character, long account, long gold, string operationKey)
	{
		if (character.Id <= 0)
		{
			return new GoldCarryOutcome(GoldCarryStatus.InvalidIdentity);
		}
		if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 64)
		{
			return new GoldCarryOutcome(GoldCarryStatus.InvalidIdentity);
		}
		if (Limit is null)
		{
			return new GoldCarryOutcome(GoldCarryStatus.LimitUnavailable, store.Tier(character.Id));
		}
		int tier = store.Tier(character.Id);
		if (MaxTier > 0 && tier >= MaxTier)
		{
			return new GoldCarryOutcome(GoldCarryStatus.AtMaximum, tier, Limit(character.Level, tier));
		}
		long next = Limit(character.Level, tier + 1);
		long current = Limit(character.Level, tier);
		if (next <= current)
		{
			// 注入了不增长的上限表：视为已到顶，而不是无限吃钱。
			return new GoldCarryOutcome(GoldCarryStatus.AtMaximum, tier, current);
		}
		if (next > WalletMaximum)
		{
			return new GoldCarryOutcome(GoldCarryStatus.Overflow, tier, next, ExpansionCost);
		}
		if (gold < ExpansionCost)
		{
			// 证据 0x6169134/0x616913e：金币不足要回报「需要多少」。
			return new GoldCarryOutcome(GoldCarryStatus.InsufficientGold, tier, current, ExpansionCost);
		}
		if (store.OperationSeen(character.Id, operationKey))
		{
			return new GoldCarryOutcome(GoldCarryStatus.DuplicateOperation, tier, current, ExpansionCost);
		}
		int after = store.Advance(account, character.Id, operationKey, ExpansionCost, Clock());
		log.Write(ProtocolLogLevel.Info, "GOLD-CARRY", $"character={character.Id} tier {tier}->{after} cost={ExpansionCost}", 0L);
		return new GoldCarryOutcome(GoldCarryStatus.Allowed, after, Limit(character.Level, after), ExpansionCost);
	}
}

/// <summary>
/// 金币携带处理器骨架。opcode 未取证 ⇒ 不实现 IGameMessageHandler，不注册。
/// </summary>
public sealed class Cn115GoldCarryHandler(Cn115GoldCarry carry, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Gold limits are domain policy; no separate upgrade request is registered.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115GoldCarry has no native request binding in this baseline.");
	}
}
