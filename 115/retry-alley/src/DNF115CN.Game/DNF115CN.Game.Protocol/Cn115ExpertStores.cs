using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/*
 * Expert identity and machine rules come from the current client's authored
 * list/expertjob.lst -> character/expertjob/*.exj. PvfExpertJobCatalog reads
 * repair rows, initial endurance and recipe identity; recipe price/delivery
 * semantics remain separate from that index.
 *
 * Native repair senders are C236 (Extraction) / C603 (Enchant), with no fields;
 * C592 closes a shop with one byte. Those actions do not establish the old
 * seven-byte candidate. No handler is registered until response consumers close.
 *
 * Repair(account,character,job,key) commits the real wallet, endurance and replay
 * receipt together. Account-less repair and purchase without a wallet/delivery
 * transaction never report success or mutate business assets.
 */

/// <summary>
/// 副职业身份使用当前 PVF 解锁任务的原始奖励数字：2702=附魔1、2708=炼金2、2710=分解3、2712=人偶4。
/// 角色、机器与订单存储保留这些数字，不做 2/3 互换迁移；只有 Enchant/Extraction 有机器。
/// </summary>
public enum ExpertJobCn115 : byte
{
	Enchant = 1,
	Alchemy = 2,
	Extraction = 3,
	Puppet = 4
}

/// <summary>一个货架槽位（商品）。物品 id 由注入的 catalog 提供。</summary>
public sealed record ExpertStoreSlotCn115(ExpertJobCn115 Job, int Slot, uint Item, uint Price, int MaxPerPurchase);

/// <summary>
/// 一张已冻结的购买单。它只是「要发什么」，**不是已发放**。
/// 调用方必须把它交给 Cn115ContentRewards 投递层（邮/背包规划都是那一层的职责），
/// 本文件不自建任何投递路径。
/// </summary>
public sealed record ExpertStoreOrder(
	long Account,
	long Character,
	ExpertJobCn115 Job,
	int Slot,
	uint Item,
	int Count,
	uint TotalPrice,
	long CreatedAt);

public sealed record ExpertMachineCn115(long Character, ExpertJobCn115 Job, int Durability, long UpdatedAt)
{
    public byte Level { get; init; } = 1;
}

public enum ExpertStoreStatus
{
	Allowed = 1,
	CatalogUnavailable = 2,
	UnknownSlot = 3,
	JobMismatch = 4,
	MachineMissing = 5,
	MachineExhausted = 6,
	TooMany = 7,
	InvalidIdentity = 8,
	NotRepaired = 9,
	Repaired = 10,
	InsufficientGold = 11,
	ReplayConflict = 12,
	TransactionRequired = 13
}

public sealed record ExpertStoreOutcome(ExpertStoreStatus Status, ExpertStoreOrder? Order = null, ExpertMachineCn115? Machine = null, uint Cost = 0, uint Gold = 0, bool Replayed = false)
{
	public bool Ok => Status is ExpertStoreStatus.Allowed or ExpertStoreStatus.Repaired;
}

public sealed class Cn115ExpertStoreStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_expert_machine(
					character_id INTEGER NOT NULL,
					job          INTEGER NOT NULL,
					durability   INTEGER NOT NULL DEFAULT 0,
					level        INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255),
					updated_at   INTEGER NOT NULL,
					PRIMARY KEY(character_id, job)
				);
				CREATE TABLE IF NOT EXISTS cn115_expert_repair(
				    account_id INTEGER NOT NULL,
				    operation_key TEXT NOT NULL,
				    character_id INTEGER NOT NULL,
				    job INTEGER NOT NULL,
				    request_hash BLOB NOT NULL,
				    cost INTEGER NOT NULL,
				    gold_after INTEGER NOT NULL,
				    durability INTEGER NOT NULL,
				    updated_at INTEGER NOT NULL,
				    PRIMARY KEY(account_id, operation_key)
				);
				CREATE TABLE IF NOT EXISTS cn115_expert_order(
					account_id   INTEGER NOT NULL,
					operation_key TEXT NOT NULL,
					character_id INTEGER NOT NULL,
					job          INTEGER NOT NULL,
					slot         INTEGER NOT NULL,
					item_id      INTEGER NOT NULL,
					count        INTEGER NOT NULL,
					total_price  INTEGER NOT NULL,
					created_at   INTEGER NOT NULL,
					PRIMARY KEY(account_id, operation_key)
				);
				""";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('cn115_expert_machine') WHERE name='level'";
            if (Convert.ToInt32(command.ExecuteScalar()) == 0)
            {
                command.CommandText = "ALTER TABLE cn115_expert_machine ADD COLUMN level INTEGER NOT NULL DEFAULT 1 CHECK(level BETWEEN 1 AND 255)";
                command.ExecuteNonQuery();
            }
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('cn115_expert_repair') WHERE name='machine_level'";
            if (Convert.ToInt32(command.ExecuteScalar()) == 0)
            {
                // Old receipts do not record their historical machine level.
                command.CommandText = "ALTER TABLE cn115_expert_repair ADD COLUMN machine_level INTEGER NULL CHECK(machine_level IS NULL OR machine_level BETWEEN 1 AND 255)";
                command.ExecuteNonQuery();
            }
            migrated = true;
		}
	}

	public ExpertMachineCn115? Machine(long character, ExpertJobCn115 job)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT durability,updated_at,level FROM cn115_expert_machine WHERE character_id=$c AND job=$j";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$j", (int)job);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new ExpertMachineCn115(character, job, reader.GetInt32(0), reader.GetInt64(1)) { Level = checked((byte)reader.GetInt32(2)) };
	}

	public void SetMachine(long character, ExpertJobCn115 job, int durability, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_expert_machine(character_id,job,durability,updated_at) VALUES($c,$j,$d,$now)
			ON CONFLICT(character_id,job) DO UPDATE SET durability=excluded.durability, updated_at=excluded.updated_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$j", (int)job);
		command.Parameters.AddWithValue("$d", durability);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}


    public ExpertMachineCn115? InitializeMachine(long account, long character, ExpertJobCn115 job,
        PvfExpertJobCatalog rules, long now)
    {
        if (account <= 0 || character <= 0 || now < 0 || !Cn115ExpertStores.HasMachine(job)) return null;
        var definition = rules.Find(job);
        if (definition == null || definition.InitialDurability <= 0) return null;
        EnsureSchema();
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$j", (int)job);
        command.CommandText = "SELECT e.level FROM character c JOIN character_expert_job e USING(character_id) WHERE c.account_id=$a AND c.character_id=$c AND e.job=$j";
        object? levelValue = command.ExecuteScalar();
        if (levelValue == null || definition.RepairAt(1) is not { } row
            || definition.InitialDurability > row.Maximum) return null;
        command.Parameters.AddWithValue("$initial", definition.InitialDurability);
        command.Parameters.AddWithValue("$now", now);
        command.CommandText = "INSERT INTO cn115_expert_machine(character_id,job,durability,updated_at) VALUES($c,$j,$initial,$now) ON CONFLICT(character_id,job) DO NOTHING";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT durability,updated_at,level FROM cn115_expert_machine WHERE character_id=$c AND job=$j";
        ExpertMachineCn115 machine;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return null;
            machine = new(character, job, reader.GetInt32(0), reader.GetInt64(1)) { Level = checked((byte)reader.GetInt32(2)) };
        }
        transaction.Commit();
        return machine;
    }

    /// <summary>Repair ownership, PVF price, real wallet, machine and replay journal commit together.</summary>
    public ExpertStoreOutcome RepairOnce(long account, long character, ExpertJobCn115 job,
        string operationKey, PvfExpertJobCatalog rules, long now)
        => RepairOnce(account, character, job, operationKey, rules, now, null);

    public ExpertStoreOutcome RepairOnce(long account, long character, ExpertJobCn115 job,
        string operationKey, PvfExpertJobCatalog rules, long now, Action? ensureCurrentSelection)
    {
        if (account <= 0 || character <= 0 || now < 0 || string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 128)
            return new(ExpertStoreStatus.InvalidIdentity);
        EnsureSchema();
        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        // A writer wait can outlive the authenticated selection. Check inside the
        // acquired transaction, then again immediately before the durable commit.
        ensureCurrentSelection?.Invoke();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$j", (int)job);
        command.Parameters.AddWithValue("$k", operationKey);
        command.CommandText = "SELECT e.job,COALESCE(m.level,0) FROM character c JOIN character_expert_job e USING(character_id) LEFT JOIN cn115_expert_machine m ON m.character_id=e.character_id AND m.job=e.job WHERE c.account_id=$a AND c.character_id=$c";
        int level;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return new(ExpertStoreStatus.InvalidIdentity);
            if (reader.GetInt32(0) != (int)job) return new(ExpertStoreStatus.JobMismatch);
            level = reader.GetInt32(1);
        }
        byte[] identity = SHA256.HashData(Encoding.UTF8.GetBytes($"expert-repair-v1:{account}:{character}:{(int)job}"));
        command.CommandText = "SELECT character_id,job,request_hash,cost,gold_after,durability,updated_at,machine_level FROM cn115_expert_repair WHERE account_id=$a AND operation_key=$k";
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                if (reader.GetInt64(0) != character || reader.GetInt32(1) != (int)job
                    || !identity.AsSpan().SequenceEqual((byte[])reader[2])) return new(ExpertStoreStatus.ReplayConflict);
                return new(ExpertStoreStatus.Repaired, Machine: new ExpertMachineCn115(character, job, reader.GetInt32(5), reader.GetInt64(6)) { Level = checked((byte)(reader.IsDBNull(7) ? level : reader.GetInt32(7))) },
                    Cost: checked((uint)reader.GetInt64(3)), Gold: checked((uint)reader.GetInt64(4)), Replayed: true);
            }
        }
        var definition = rules.Find(job);
        var row = definition?.RepairAt(level);
        if (!Cn115ExpertStores.HasMachine(job) || row == null) return new(ExpertStoreStatus.MachineMissing);
        command.CommandText = "SELECT durability,updated_at,level FROM cn115_expert_machine WHERE character_id=$c AND job=$j";
        ExpertMachineCn115 machine;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return new(ExpertStoreStatus.MachineMissing);
            machine = new(character, job, reader.GetInt32(0), reader.GetInt64(1)) { Level = checked((byte)reader.GetInt32(2)) };
        }
        if (machine.Durability < 0 || machine.Durability > row.Maximum)
            return new(ExpertStoreStatus.MachineMissing, Machine: machine);
        if (machine.Durability == row.Maximum) return new(ExpertStoreStatus.NotRepaired, Machine: machine);
        uint cost = definition!.RepairPrice(level, machine.Durability);
        command.CommandText = "SELECT COALESCE((SELECT gold FROM character_wallet WHERE character_id=$c),0)";
        uint gold = checked(Convert.ToUInt32(command.ExecuteScalar()));
        if (gold < cost) return new(ExpertStoreStatus.InsufficientGold, Machine: machine, Cost: cost, Gold: gold);
        command.Parameters.AddWithValue("$cost", (long)cost);
        command.Parameters.AddWithValue("$gold", (long)gold);
        command.CommandText = "UPDATE character_wallet SET gold=gold-$cost WHERE character_id=$c AND gold=$gold AND gold >= $cost";
        if (command.ExecuteNonQuery() != 1) return new(ExpertStoreStatus.InsufficientGold, Machine: machine);
        command.Parameters.AddWithValue("$max", row.Maximum);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$before", machine.Durability);
        command.CommandText = "UPDATE cn115_expert_machine SET durability=$max,updated_at=$now WHERE character_id=$c AND job=$j AND durability=$before";
        if (command.ExecuteNonQuery() != 1) return new(ExpertStoreStatus.MachineMissing);
        command.Parameters.AddWithValue("$hash", identity);
        command.Parameters.AddWithValue("$after", (long)(gold - cost));
        command.Parameters.AddWithValue("$level", level);
        command.CommandText = "INSERT INTO cn115_expert_repair(account_id,operation_key,character_id,job,request_hash,cost,gold_after,durability,updated_at,machine_level) VALUES($a,$k,$c,$j,$hash,$cost,$after,$max,$now,$level)";
        command.ExecuteNonQuery();
        ensureCurrentSelection?.Invoke();
        transaction.Commit();
        return new(ExpertStoreStatus.Repaired, Machine: new ExpertMachineCn115(character, job, row.Maximum, now) { Level = checked((byte)level) }, Cost: cost, Gold: gold - cost);
    }

	public bool OrderSeen(long account, string operationKey)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_expert_order WHERE account_id=$a AND operation_key=$k LIMIT 1";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$k", operationKey);
		return command.ExecuteScalar() is not null;
	}

	public void Record(ExpertStoreOrder order, string operationKey)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_expert_order(account_id,operation_key,character_id,job,slot,item_id,count,total_price,created_at)
			VALUES($a,$k,$c,$j,$s,$i,$n,$p,$now)
			ON CONFLICT(account_id,operation_key) DO NOTHING
			""";
		command.Parameters.AddWithValue("$a", order.Account);
		command.Parameters.AddWithValue("$k", operationKey);
		command.Parameters.AddWithValue("$c", order.Character);
		command.Parameters.AddWithValue("$j", (int)order.Job);
		command.Parameters.AddWithValue("$s", order.Slot);
		command.Parameters.AddWithValue("$i", order.Item);
		command.Parameters.AddWithValue("$n", order.Count);
		command.Parameters.AddWithValue("$p", order.TotalPrice);
		command.Parameters.AddWithValue("$now", order.CreatedAt);
		command.ExecuteNonQuery();
	}
}

public sealed class Cn115ExpertStores(Cn115ExpertStoreStore store, IProtocolLog log)
{
	public PvfExpertJobCatalog? Rules { get; init; }

	/// <summary>
	/// 货架。key = (职业, 槽位)。未注入 ⇒ 一切购买 CatalogUnavailable。
	/// EXJ recipes identify ingredients/results, not a priced NPC purchase contract.
	/// </summary>
	public IReadOnlyDictionary<(ExpertJobCn115 Job, int Slot), ExpertStoreSlotCn115>? Catalog { get; init; }

	/// <summary>
	/// Legacy injected maximum. Authenticated machine initialization uses Rules instead.
	/// </summary>
	public Func<ExpertJobCn115, int>? MachineDurability { get; init; }

	/// <summary>Legacy injection retained for source compatibility; repair uses level-specific Rules.</summary>
	public Func<ExpertJobCn115, int, uint>? RepairCost { get; init; }

	/// <summary>Legacy candidate; the authored EXJ contains two reduction values, whose action mapping remains gated.</summary>
	public int DurabilityPerUse { get; init; } = 1;

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>
	/// 只有附魔师与分解师有机器。
	/// 证据 0x6112614「expertJob.machine：只有附魔师与分解师有机器。」
	/// </summary>
	public static bool HasMachine(ExpertJobCn115 job)
	{
		return job is ExpertJobCn115.Enchant or ExpertJobCn115.Extraction;
	}

	public ExpertMachineCn115? Machine(long character, ExpertJobCn115 job)
	{
		return HasMachine(job) ? store.Machine(character, job) : null;
	}

	/// <summary>
	/// 取得（或初始化）机器状态。没有 PVF 耐久定义时返回 null 由调用方判定 ——
	/// 与 0x611266c 的语义一致：定义缺失不是「满耐久」。
	/// </summary>
	public ExpertMachineCn115? EnsureMachine(long character, ExpertJobCn115 job)
        => Machine(character, job);

    public ExpertMachineCn115? EnsureMachine(long account, long character, ExpertJobCn115 job)
        => Rules == null ? null : store.InitializeMachine(account, character, job, Rules, Clock());

	/// <summary>
	/// Purchase stays closed until wallet debit, real delivery and durability
	/// settlement share one authenticated transaction; catalog checks are not a sale.
	/// </summary>
	public ExpertStoreOutcome Purchase(long account, long character, ExpertJobCn115 job, int slot, int count, string operationKey)
	{
		if (account <= 0 || character <= 0 || count <= 0)
		{
			return new ExpertStoreOutcome(ExpertStoreStatus.InvalidIdentity);
		}
		if (Catalog is null)
		{
			return new ExpertStoreOutcome(ExpertStoreStatus.CatalogUnavailable);
		}
		if (!Catalog.TryGetValue((job, slot), out ExpertStoreSlotCn115? product))
		{
			return new ExpertStoreOutcome(ExpertStoreStatus.UnknownSlot);
		}
		if (product.Job != job)
		{
			return new ExpertStoreOutcome(ExpertStoreStatus.JobMismatch);
		}
		if (product.MaxPerPurchase > 0 && count > product.MaxPerPurchase)
		{
			return new ExpertStoreOutcome(ExpertStoreStatus.TooMany);
		}
		// Catalog identity alone cannot commit a sale. Keep unimplemented wallet,
        // delivery and endurance settlement closed instead of recording an unpaid order.
        return new ExpertStoreOutcome(ExpertStoreStatus.TransactionRequired);
    }

	/// <summary>Legacy account-less calls cannot authorize a wallet debit or grant free endurance.</summary>
    public ExpertStoreOutcome Repair(long character, ExpertJobCn115 job)
        => new(ExpertStoreStatus.TransactionRequired, Machine: Machine(character, job));

    public ExpertStoreOutcome Repair(long account, long character, ExpertJobCn115 job, string operationKey)
        => Repair(account, character, job, operationKey, null);

    public ExpertStoreOutcome Repair(long account, long character, ExpertJobCn115 job, string operationKey, Action? ensureCurrentSelection)
    {
        if (Rules == null) return new(ExpertStoreStatus.NotRepaired);
        ExpertStoreOutcome outcome = store.RepairOnce(account, character, job, operationKey, Rules, Clock(), ensureCurrentSelection);
        if (outcome.Ok && !outcome.Replayed)
            log.Write(ProtocolLogLevel.Info, "EXPERT-STORE", $"account={account} character={character} job={job} repaired cost={outcome.Cost} gold={outcome.Gold}", 0L);
        return outcome;
    }

}

/// <summary>Compatibility holder; native response contracts remain gated.</summary>
public sealed class Cn115ExpertStoresHandler(Cn115ExpertStores stores, ICharacterStore characters, IProtocolLog log)
{
    public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;
    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        log.Write(ProtocolLogLevel.Warn, "EXPERT-STORE", "Native expert response contract not established; no business state changed", connection.ConnectionId);
        return Task.CompletedTask;
    }
}