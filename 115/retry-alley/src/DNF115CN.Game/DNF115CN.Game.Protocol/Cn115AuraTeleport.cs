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












































/// <summary>
/// 一个已解锁的传送点。Point 是外部注入 id，本文件不定义任何 id 语义。
/// </summary>
public sealed record AuraTeleportCn115(long Character, int Point, long UnlockedAt, long Source);

/// <summary>可传送点定义（由注入的 catalog 提供；本文件不内置任何一条）。</summary>
public sealed record AuraTeleportPointCn115(int Point, uint TownId, ushort Area, uint RequiredLevel);

public enum AuraTeleportStatus
{
	Allowed = 1,
	NotUnlocked = 2,
	AlreadyUnlocked = 3,
	CatalogUnavailable = 4,
	UnknownPoint = 5,
	LevelTooLow = 6,
	NotInTown = 7,
	Cooldown = 8,
	InvalidIdentity = 9
}

public sealed record AuraTeleportOutcome(AuraTeleportStatus Status, AuraTeleportPointCn115? Point = null)
{
	public bool Ok => Status is AuraTeleportStatus.Allowed or AuraTeleportStatus.AlreadyUnlocked;
}

public sealed class Cn115AuraTeleportStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_aura_teleport(
					character_id INTEGER NOT NULL,
					point        INTEGER NOT NULL,
					unlocked_at  INTEGER NOT NULL,
					source       INTEGER NOT NULL DEFAULT 0,
					PRIMARY KEY(character_id, point)
				);
				CREATE TABLE IF NOT EXISTS cn115_aura_teleport_use(
					character_id INTEGER NOT NULL,
					point        INTEGER NOT NULL,
					used_at      INTEGER NOT NULL,
					PRIMARY KEY(character_id, point)
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<AuraTeleportCn115> Unlocked(long character)
	{
		EnsureSchema();
		List<AuraTeleportCn115> rows = new List<AuraTeleportCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT point,unlocked_at,source FROM cn115_aura_teleport WHERE character_id=$c ORDER BY point";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new AuraTeleportCn115(character, reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2)));
		}
		return rows;
	}

	public bool IsUnlocked(long character, int point)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_aura_teleport WHERE character_id=$c AND point=$p LIMIT 1";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$p", point);
		return command.ExecuteScalar() is not null;
	}

	public bool Unlock(long character, int point, long now, long source)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_aura_teleport(character_id,point,unlocked_at,source)
			VALUES($c,$p,$now,$s)
			ON CONFLICT(character_id,point) DO NOTHING
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$p", point);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$s", source);
		return command.ExecuteNonQuery() > 0;
	}

	public long LastUse(long character, int point)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT used_at FROM cn115_aura_teleport_use WHERE character_id=$c AND point=$p";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$p", point);
		object? value = command.ExecuteScalar();
		return value is null ? 0L : Convert.ToInt64(value);
	}

	public void MarkUse(long character, int point, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_aura_teleport_use(character_id,point,used_at) VALUES($c,$p,$now)
			ON CONFLICT(character_id,point) DO UPDATE SET used_at=excluded.used_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$p", point);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}
}

public sealed class Cn115AuraTeleport(Cn115AuraTeleportStore store, IProtocolLog log)
{
	



	public IReadOnlyDictionary<int, AuraTeleportPointCn115>? Points { get; init; }

	/// <summary>[SERVER_POLICY] 本地冷却默认 0，可通过服务配置指定；不驱动实际场景移动。</summary>
	public int CooldownSeconds { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>「是否在城镇」的判定。未注入 ⇒ 视为在城（本阈值不参与经济，只挡副本内误用）。</summary>
	public Func<GameConnectionState, bool>? InTown { get; init; }

	public IReadOnlyList<AuraTeleportCn115> Unlocked(long character)
	{
		return store.Unlocked(character);
	}

	public AuraTeleportOutcome Unlock(long character, int point, long source = 0L)
	{
		if (character <= 0)
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.InvalidIdentity);
		}
		if (Points is null)
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.CatalogUnavailable);
		}
		if (!Points.TryGetValue(point, out AuraTeleportPointCn115? definition))
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.UnknownPoint);
		}
		if (store.IsUnlocked(character, point))
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.AlreadyUnlocked, definition);
		}
		bool added = store.Unlock(character, point, Clock(), source);
		log.Write(ProtocolLogLevel.Info, "AURA", $"character={character} unlock point={point} added={added}", 0L);
		return new AuraTeleportOutcome(added ? AuraTeleportStatus.Allowed : AuraTeleportStatus.AlreadyUnlocked, definition);
	}

	/// <summary>
	/// 传送判定。返回 Allowed 只代表「有资格」，**不执行位移**：
	/// 真正的进图/回城由既有场景入口处理（本文件不碰 Cn115DungeonEntry）。
	/// </summary>
	public AuraTeleportOutcome Request(long character, int point, CharacterRecord record, GameConnectionState? connection = null)
	{
		if (character <= 0)
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.InvalidIdentity);
		}
		if (Points is null)
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.CatalogUnavailable);
		}
		if (!Points.TryGetValue(point, out AuraTeleportPointCn115? definition))
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.UnknownPoint);
		}
		if (connection is not null && InTown is not null && !InTown(connection))
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.NotInTown, definition);
		}
		if (!store.IsUnlocked(character, point))
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.NotUnlocked, definition);
		}
		if (record.Level < definition.RequiredLevel)
		{
			return new AuraTeleportOutcome(AuraTeleportStatus.LevelTooLow, definition);
		}
		long now = Clock();
		if (CooldownSeconds > 0)
		{
			long last = store.LastUse(character, point);
			if (last > 0 && now - last < CooldownSeconds)
			{
				return new AuraTeleportOutcome(AuraTeleportStatus.Cooldown, definition);
			}
		}
		store.MarkUse(character, point, now);
		log.Write(ProtocolLogLevel.Info, "AURA", $"character={character} teleport point={point} town={definition.TownId} area={definition.Area} allowed", 0L);
		return new AuraTeleportOutcome(AuraTeleportStatus.Allowed, definition);
	}
}

/// <summary>
/// 光环传送处理器骨架。opcode 未取证 ⇒ 不实现 IGameMessageHandler，不注册。
/// </summary>
public sealed class Cn115AuraTeleportHandler(Cn115AuraTeleport teleport, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Only a confirmed scene transition may move the character.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115AuraTeleport has no native request binding in this baseline.");
	}
}
