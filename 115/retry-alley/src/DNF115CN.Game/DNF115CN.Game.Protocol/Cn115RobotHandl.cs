using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;









































/// <summary>假人本体。Behavior 是外部行为 id（Lua/脚本 MOD 侧），本文件不解释。</summary>
public sealed record RobotCn115(
	long Robot,
	long OwnerAccount,
	byte[] NameBytes,
	string Behavior,
	uint AreaId,
	bool Deployed,
	long CreatedAt);

/// <summary>假人的一个待处理事件（事件队列元素，上限 256）。</summary>
public sealed record RobotEventCn115(long Robot, long Seq, byte Kind, byte[] Payload, long CreatedAt);

public enum RobotStatus
{
	Accepted = 1,
	QueueFull = 2,
	NotDeployed = 3,
	Deployed = 4,
	ChannelForbidsRobot = 5,
	UnknownRobot = 6,
	NameTooLong = 7,
	NameInvalid = 8,
	VaultFull = 9,
	InventoryFull = 10,
	InvalidIdentity = 11
}

public sealed record RobotOutcome(RobotStatus Status, RobotCn115? Robot = null, int Queued = 0)
{
	public bool Ok => Status is RobotStatus.Accepted;
}

public sealed class Cn115RobotStore(SqliteConnectionFactory factory)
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
			// 注意：表名与 Cn115RobotTrade 的 cn115_robot_stall* 刻意分开，避免语义互相污染。
			command.CommandText = """
				CREATE TABLE IF NOT EXISTS cn115_robot_body(
					robot_id     INTEGER PRIMARY KEY,
					owner_account INTEGER NOT NULL,
					name_bytes   BLOB NOT NULL,
					behavior     TEXT NOT NULL,
					area_id      INTEGER NOT NULL DEFAULT 0,
					deployed     INTEGER NOT NULL DEFAULT 0,
					created_at   INTEGER NOT NULL
				);
				CREATE TABLE IF NOT EXISTS cn115_robot_event(
					robot_id  INTEGER NOT NULL,
					seq       INTEGER PRIMARY KEY AUTOINCREMENT,
					kind      INTEGER NOT NULL,
					payload   BLOB NOT NULL,
					created_at INTEGER NOT NULL
				);
				CREATE INDEX IF NOT EXISTS ix_cn115_robot_event_robot ON cn115_robot_event(robot_id, seq);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public RobotCn115? Read(long robot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT owner_account,name_bytes,behavior,area_id,deployed,created_at FROM cn115_robot_body WHERE robot_id=$r";
		command.Parameters.AddWithValue("$r", robot);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new RobotCn115(robot, reader.GetInt64(0), (byte[])reader.GetValue(1), reader.GetString(2), (uint)reader.GetInt64(3), reader.GetInt64(4) != 0, reader.GetInt64(5));
	}

	public IReadOnlyList<RobotCn115> Owned(long account)
	{
		EnsureSchema();
		List<RobotCn115> rows = new List<RobotCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT robot_id,name_bytes,behavior,area_id,deployed,created_at FROM cn115_robot_body WHERE owner_account=$a ORDER BY robot_id";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new RobotCn115(reader.GetInt64(0), account, (byte[])reader.GetValue(1), reader.GetString(2), (uint)reader.GetInt64(3), reader.GetInt64(4) != 0, reader.GetInt64(5)));
		}
		return rows;
	}

	public void Insert(RobotCn115 robot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_robot_body(robot_id,owner_account,name_bytes,behavior,area_id,deployed,created_at)
			VALUES($r,$a,$n,$b,$area,$d,$now)
			ON CONFLICT(robot_id) DO NOTHING
			""";
		command.Parameters.AddWithValue("$r", robot.Robot);
		command.Parameters.AddWithValue("$a", robot.OwnerAccount);
		command.Parameters.AddWithValue("$n", robot.NameBytes);
		command.Parameters.AddWithValue("$b", robot.Behavior);
		command.Parameters.AddWithValue("$area", (long)robot.AreaId);
		command.Parameters.AddWithValue("$d", robot.Deployed ? 1 : 0);
		command.Parameters.AddWithValue("$now", robot.CreatedAt);
		command.ExecuteNonQuery();
	}

	public void SetDeployed(long robot, bool deployed)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "UPDATE cn115_robot_body SET deployed=$d WHERE robot_id=$r";
		command.Parameters.AddWithValue("$d", deployed ? 1 : 0);
		command.Parameters.AddWithValue("$r", robot);
		command.ExecuteNonQuery();
	}

	public int Queued(long robot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_robot_event WHERE robot_id=$r";
		command.Parameters.AddWithValue("$r", robot);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	/// <summary>该账号此刻已出勤的假人数（用于「一次最多 3 名」这条上限）。</summary>
	public int DeployedCount(long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_robot_body WHERE owner_account=$a AND deployed<>0";
		command.Parameters.AddWithValue("$a", account);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	public long Enqueue(long robot, byte kind, byte[] payload, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "INSERT INTO cn115_robot_event(robot_id,kind,payload,created_at) VALUES($r,$k,$p,$now)";
		command.Parameters.AddWithValue("$r", robot);
		command.Parameters.AddWithValue("$k", kind);
		command.Parameters.AddWithValue("$p", payload);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
		command.Parameters.Clear();
		command.CommandText = "SELECT last_insert_rowid()";
		return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
	}

	public IReadOnlyList<RobotEventCn115> Drain(long robot, int take)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		List<RobotEventCn115> rows = new List<RobotEventCn115>();
		using (SqliteCommand read = connection.CreateCommand())
		{
			read.Transaction = transaction;
			read.CommandText = "SELECT seq,kind,payload,created_at FROM cn115_robot_event WHERE robot_id=$r ORDER BY seq LIMIT $n";
			read.Parameters.AddWithValue("$r", robot);
			read.Parameters.AddWithValue("$n", take);
			using SqliteDataReader reader = read.ExecuteReader();
			while (reader.Read())
			{
				rows.Add(new RobotEventCn115(robot, reader.GetInt64(0), (byte)reader.GetInt32(1), (byte[])reader.GetValue(2), reader.GetInt64(3)));
			}
		}
		if (rows.Count > 0)
		{
			using SqliteCommand delete = connection.CreateCommand();
			delete.Transaction = transaction;
			delete.CommandText = "DELETE FROM cn115_robot_event WHERE robot_id=$r AND seq<=$max";
			delete.Parameters.AddWithValue("$r", robot);
			delete.Parameters.AddWithValue("$max", rows[^1].Seq);
			delete.ExecuteNonQuery();
		}
		transaction.Commit();
		return rows;
	}
}

public sealed class Cn115RobotHandl(Cn115RobotStore store, IProtocolLog log)
{
	/// <summary>
	/// 事件队列上限。
	/// 证据 0x615e154「假人事件队列超过 256 项。」
	/// </summary>
	public const int MaxQueuedEvents = 256;

	/// <summary>
	/// 同队假人上限。
	/// 证据 0x615d204「一次最多 3 名假人随队出征，本次留城。」
	/// </summary>
	public const int MaxDeployed = 3;

	/// <summary>[SERVER_POLICY] 仅限制本地机器人名称长度，不作为客户端线长。</summary>
	public int MaxNameBytes { get; init; } = 30;

	/// <summary>频道是否禁止假人。接到 Cn115EliteCompanions.IsChannelEnabled 的相反值。</summary>
	public Func<GameConnectionState, bool>? ChannelForbids { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public RobotCn115? Find(long robot)
	{
		return store.Read(robot);
	}

	public IReadOnlyList<RobotCn115> Owned(long account)
	{
		return store.Owned(account);
	}

	/// <summary>登记一个假人。名字走 CP936 往返校验（同角色名/冒险团名的同一套规则）。</summary>
	public RobotOutcome Register(long account, long robot, byte[] nameBytes, string behavior, uint area)
	{
		if (account <= 0 || robot <= 0)
		{
			return new RobotOutcome(RobotStatus.InvalidIdentity);
		}
		if (string.IsNullOrWhiteSpace(behavior) || behavior.Length > 128)
		{
			return new RobotOutcome(RobotStatus.NameInvalid);
		}
		if (nameBytes.Length > MaxNameBytes)
		{
			return new RobotOutcome(RobotStatus.NameTooLong);
		}
		try
		{
			_ = Cn115NameCheckHandler.DecodeName(nameBytes);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			return new RobotOutcome(RobotStatus.NameInvalid);
		}
		if (store.Read(robot) is not null)
		{
			return new RobotOutcome(RobotStatus.UnknownRobot);
		}
		store.Insert(new RobotCn115(robot, account, nameBytes, behavior, area, false, Clock()));
		log.Write(ProtocolLogLevel.Info, "ROBOT", $"account={account} register robot={robot} behavior={behavior}", 0L);
		return new RobotOutcome(RobotStatus.Accepted, store.Read(robot));
	}

	/// <summary>
	/// 出勤（带进副本/频道）。
	/// 两条硬约束：精锐频道不许带（0x6168a7c）；未知假人不许带。
	/// </summary>
	public RobotOutcome Deploy(long robot, GameConnectionState? connection)
	{
		RobotCn115? body = store.Read(robot);
		if (body is null)
		{
			return new RobotOutcome(RobotStatus.UnknownRobot);
		}
		if (connection is not null && ChannelForbids is not null && ChannelForbids(connection))
		{
			return new RobotOutcome(RobotStatus.ChannelForbidsRobot, body);
		}
		if (body.Deployed)
		{
			return new RobotOutcome(RobotStatus.Deployed, body);
		}
		if (store.DeployedCount(body.OwnerAccount) >= MaxDeployed)
		{
			// 证据 0x615d204「一次最多 3 名假人随队出征，本次留城。」
			return new RobotOutcome(RobotStatus.Deployed, body);
		}
		store.SetDeployed(robot, true);
		log.Write(ProtocolLogLevel.Info, "ROBOT", $"robot={robot} deployed area={body.AreaId}", 0L);
		return new RobotOutcome(RobotStatus.Accepted, store.Read(robot));
	}

	public RobotOutcome Recall(long robot)
	{
		RobotCn115? body = store.Read(robot);
		if (body is null)
		{
			return new RobotOutcome(RobotStatus.UnknownRobot);
		}
		store.SetDeployed(robot, false);
		log.Write(ProtocolLogLevel.Info, "ROBOT", $"robot={robot} recalled", 0L);
		return new RobotOutcome(RobotStatus.Accepted, store.Read(robot));
	}

	/// <summary>
	/// 城镇动作准入。
	/// 证据 0x615e5d4「假人随队出征期间不能执行城镇动作。」⇒ 出勤中拒绝。
	/// </summary>
	public RobotOutcome TownAction(long robot)
	{
		RobotCn115? body = store.Read(robot);
		if (body is null)
		{
			return new RobotOutcome(RobotStatus.UnknownRobot);
		}
		if (body.Deployed)
		{
			return new RobotOutcome(RobotStatus.Deployed, body);
		}
		return new RobotOutcome(RobotStatus.Accepted, body);
	}

	/// <summary>投递一个事件。超过 256 项直接拒绝（不丢最旧、不静默覆盖）。</summary>
	public RobotOutcome Post(long robot, byte kind, byte[] payload)
	{
		RobotCn115? body = store.Read(robot);
		if (body is null)
		{
			return new RobotOutcome(RobotStatus.UnknownRobot);
		}
		int queued = store.Queued(robot);
		if (queued >= MaxQueuedEvents)
		{
			return new RobotOutcome(RobotStatus.QueueFull, body, queued);
		}
		long seq = store.Enqueue(robot, kind, payload, Clock());
		log.Write(ProtocolLogLevel.Info, "ROBOT", $"robot={robot} event seq={seq} kind={kind} queued={queued + 1}", 0L);
		return new RobotOutcome(RobotStatus.Accepted, body, queued + 1);
	}

	/// <summary>运行时代取事件（取出即删，真值只在内存里的调用方那侧）。</summary>
	public IReadOnlyList<RobotEventCn115> Take(long robot, int take = 32)
	{
		return store.Drain(robot, Math.Clamp(take, 1, MaxQueuedEvents));
	}
}





public sealed class Cn115RobotHandlHandler(Cn115RobotHandl robots, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Robot administration is not a player action. Stall trades use the trade service.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115RobotHandl has no native request binding in this baseline.");
	}
}
