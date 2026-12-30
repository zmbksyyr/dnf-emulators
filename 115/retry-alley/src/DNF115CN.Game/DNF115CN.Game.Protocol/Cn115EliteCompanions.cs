using System;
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




































/// <summary>精锐小队里的一个编成位。</summary>
public sealed record EliteCompanionCn115(long Character, int Slot, int Companion, long AppointedAt);

public enum EliteCompanionStatus
{
	Applied = 1,
	Cleared = 2,
	SlotOutOfRange = 3,
	Duplicate = 4,
	UnknownCompanion = 5,
	CatalogUnavailable = 6,
	ChannelNotEligible = 7,
	InvalidIdentity = 8
}

public sealed record EliteCompanionOutcome(EliteCompanionStatus Status, EliteCompanionCn115? Entry = null)
{
	public bool Ok => Status is EliteCompanionStatus.Applied or EliteCompanionStatus.Cleared;
}

public sealed class Cn115EliteCompanionStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_elite_companion(
					character_id INTEGER NOT NULL,
					slot         INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 7),
					companion_id INTEGER NOT NULL,
					appointed_at INTEGER NOT NULL,
					PRIMARY KEY(character_id, slot)
				);
				CREATE UNIQUE INDEX IF NOT EXISTS ux_cn115_elite_companion_member
					ON cn115_elite_companion(character_id, companion_id);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<EliteCompanionCn115> Roster(long character)
	{
		EnsureSchema();
		List<EliteCompanionCn115> rows = new List<EliteCompanionCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT slot,companion_id,appointed_at FROM cn115_elite_companion WHERE character_id=$c ORDER BY slot";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new EliteCompanionCn115(character, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt64(2)));
		}
		return rows;
	}

	public bool Has(long character, int companion)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_elite_companion WHERE character_id=$c AND companion_id=$m LIMIT 1";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$m", companion);
		return command.ExecuteScalar() is not null;
	}

	public void Set(long character, int slot, int companion, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_elite_companion(character_id,slot,companion_id,appointed_at)
			VALUES($c,$s,$m,$now)
			ON CONFLICT(character_id,slot) DO UPDATE SET
				companion_id=excluded.companion_id, appointed_at=excluded.appointed_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$s", slot);
		command.Parameters.AddWithValue("$m", companion);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public bool Clear(long character, int slot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_elite_companion WHERE character_id=$c AND slot=$s";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$s", slot);
		return command.ExecuteNonQuery() > 0;
	}
}

public sealed class Cn115EliteCompanions(Cn115EliteCompanionStore store, IProtocolLog log)
{
	/// <summary>[SERVER_POLICY] 本地编队槽位配置；不推断原生上限。</summary>
	public int MaxSlots { get; init; } = 3;

	/// <summary>可用伙伴集合。未注入 ⇒ 编成请求一律 CatalogUnavailable（不造 id）。</summary>
	public IReadOnlyCollection<int>? Companions { get; init; }

	/// <summary>
	/// 频道是否「原生开启精锐伙伴」。
	/// 证据：0x6168a7c「这个频道原生开启精锐伙伴，规则不同，假人在城镇等你回来。」
	/// 数据源未取证 ⇒ 只能注入；未注入时按「关闭」处理（保守：不开就不特殊）。
	/// </summary>
	public Func<GameConnectionState, bool>? ChannelEnabled { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public bool IsChannelEnabled(GameConnectionState connection)
	{
		return ChannelEnabled?.Invoke(connection) ?? false;
	}

	/// <summary>
	/// 能否把假人（机器人）带进当前频道。
	/// 原句：0x6168a7c 明说开精锐伙伴的频道要把假人留城 ⇒ 返回 false。
	/// 这是跨 Cn115RobotHandl 的唯一硬约束，写在两个文件里互为镜像。
	/// </summary>
	public bool CanBringRobot(GameConnectionState connection)
	{
		return !IsChannelEnabled(connection);
	}

	public IReadOnlyList<EliteCompanionCn115> Roster(long character)
	{
		return store.Roster(character);
	}

	public EliteCompanionOutcome Appoint(long character, int slot, int companion, GameConnectionState? connection = null)
	{
		if (character <= 0)
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.InvalidIdentity);
		}
		if (slot < 0 || slot >= MaxSlots)
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.SlotOutOfRange);
		}
		if (connection is not null && ChannelEnabled is not null && !IsChannelEnabled(connection))
		{
			// 频道没开这个功能就不接编成请求：与「原生开启」语义一致。
			return new EliteCompanionOutcome(EliteCompanionStatus.ChannelNotEligible);
		}
		if (Companions is null)
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.CatalogUnavailable);
		}
		if (!Companions.Contains(companion))
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.UnknownCompanion);
		}
		if (store.Has(character, companion))
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.Duplicate);
		}
		long now = Clock();
		store.Set(character, slot, companion, now);
		EliteCompanionCn115 entry = new EliteCompanionCn115(character, slot, companion, now);
		log.Write(ProtocolLogLevel.Info, "ELITE", $"character={character} slot={slot} companion={companion} appointed", 0L);
		return new EliteCompanionOutcome(EliteCompanionStatus.Applied, entry);
	}

	public EliteCompanionOutcome Remove(long character, int slot)
	{
		if (slot < 0 || slot >= MaxSlots)
		{
			return new EliteCompanionOutcome(EliteCompanionStatus.SlotOutOfRange);
		}
		bool removed = store.Clear(character, slot);
		log.Write(ProtocolLogLevel.Info, "ELITE", $"character={character} slot={slot} removed={removed}", 0L);
		return new EliteCompanionOutcome(removed ? EliteCompanionStatus.Cleared : EliteCompanionStatus.SlotOutOfRange);
	}
}





public sealed class Cn115EliteCompanionsHandler(Cn115EliteCompanions companions, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// A saved roster does not establish an in-dungeon companion request.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115EliteCompanions has no native request binding in this baseline.");
	}
}
