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
/// 一个已注册的服务端 MOD。
/// StableId 是「稳定 ID」（0x6163f8c 原文用词），组件/权限/依赖都挂在它上面。
/// </summary>
public sealed record ServerModCn115(
	string StableId,
	string Name,
	int ApiVersion,
	IReadOnlyList<string> Components,
	IReadOnlyList<string> Permissions,
	IReadOnlyList<string> Dependencies,
	string LibraryFingerprint,
	bool Authorized,
	bool Enabled,
	uint SpawnAreaId,
	long RegisteredAt);

/// <summary>MOD 侧的一条榜单（每 MOD 最多 8 个）。</summary>
public sealed record ServerModLeaderboardCn115(string ModId, int Index, string Name, long UpdatedAt);

/// <summary>MOD 侧的一名玩家数据（每 MOD 最多 10000 人、每人最多 512 字节）。</summary>
public sealed record ServerModPlayerDataCn115(string ModId, long Account, byte[] Payload, long UpdatedAt);

public enum ServerModStatus
{
	Accepted = 1,
	EmptyPlan = 2,
	TooManyRules = 3,
	PlanTooLarge = 4,
	UnsupportedApi = 5,
	InvalidSourceIdentity = 6,
	NotAuthorized = 7,
	DependencyNotDirect = 8,
	PermissionNotDeclared = 9,
	InvalidLibraryFingerprint = 10,
	AreaMismatch = 11,
	NameInUse = 12,
	TooManyLeaderboards = 13,
	PlayerDataTooLarge = 14,
	TooManyPlayers = 15,
	AiDisabledByOwner = 16,
	InvalidStableId = 17
}

public sealed record ServerModOutcome(ServerModStatus Status, ServerModCn115? Mod = null)
{
	public bool Ok => Status is ServerModStatus.Accepted;
}

public sealed class Cn115ServerModStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_server_mod(
					stable_id    TEXT PRIMARY KEY,
					name         TEXT NOT NULL,
					api_version  INTEGER NOT NULL,
					components   TEXT NOT NULL,
					permissions  TEXT NOT NULL,
					dependencies TEXT NOT NULL,
					fingerprint  TEXT NOT NULL,
					authorized   INTEGER NOT NULL,
					enabled      INTEGER NOT NULL,
					spawn_area   INTEGER NOT NULL,
					registered_at INTEGER NOT NULL
				);
				CREATE TABLE IF NOT EXISTS cn115_server_mod_leaderboard(
					stable_id TEXT NOT NULL,
					idx       INTEGER NOT NULL,
					name      TEXT NOT NULL,
					updated_at INTEGER NOT NULL,
					PRIMARY KEY(stable_id, idx)
				);
				CREATE TABLE IF NOT EXISTS cn115_server_mod_player(
					stable_id  TEXT NOT NULL,
					account_id INTEGER NOT NULL,
					payload    BLOB NOT NULL,
					updated_at INTEGER NOT NULL,
					PRIMARY KEY(stable_id, account_id)
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public ServerModCn115? Read(string stableId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT name,api_version,components,permissions,dependencies,fingerprint,authorized,enabled,spawn_area,registered_at FROM cn115_server_mod WHERE stable_id=$id";
		command.Parameters.AddWithValue("$id", stableId);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new ServerModCn115(
			stableId,
			reader.GetString(0),
			reader.GetInt32(1),
			Split(reader.GetString(2)),
			Split(reader.GetString(3)),
			Split(reader.GetString(4)),
			reader.GetString(5),
			reader.GetInt32(6) != 0,
			reader.GetInt32(7) != 0,
			(uint)reader.GetInt64(8),
			reader.GetInt64(9));
	}

	public IReadOnlyList<ServerModCn115> All()
	{
		EnsureSchema();
		List<ServerModCn115> rows = new List<ServerModCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT stable_id,name,api_version,components,permissions,dependencies,fingerprint,authorized,enabled,spawn_area,registered_at FROM cn115_server_mod ORDER BY stable_id";
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new ServerModCn115(
				reader.GetString(0),
				reader.GetString(1),
				reader.GetInt32(2),
				Split(reader.GetString(3)),
				Split(reader.GetString(4)),
				Split(reader.GetString(5)),
				reader.GetString(6),
				reader.GetInt32(7) != 0,
				reader.GetInt32(8) != 0,
				(uint)reader.GetInt64(9),
				reader.GetInt64(10)));
		}
		return rows;
	}

	public void Upsert(ServerModCn115 mod)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_server_mod(stable_id,name,api_version,components,permissions,dependencies,fingerprint,authorized,enabled,spawn_area,registered_at)
			VALUES($id,$n,$api,$c,$p,$d,$f,$a,$e,$area,$now)
			ON CONFLICT(stable_id) DO UPDATE SET
				name=excluded.name, api_version=excluded.api_version,
				components=excluded.components, permissions=excluded.permissions,
				dependencies=excluded.dependencies, fingerprint=excluded.fingerprint,
				authorized=excluded.authorized, enabled=excluded.enabled,
				spawn_area=excluded.spawn_area
			""";
		command.Parameters.AddWithValue("$id", mod.StableId);
		command.Parameters.AddWithValue("$n", mod.Name);
		command.Parameters.AddWithValue("$api", mod.ApiVersion);
		command.Parameters.AddWithValue("$c", Join(mod.Components));
		command.Parameters.AddWithValue("$p", Join(mod.Permissions));
		command.Parameters.AddWithValue("$d", Join(mod.Dependencies));
		command.Parameters.AddWithValue("$f", mod.LibraryFingerprint);
		command.Parameters.AddWithValue("$a", mod.Authorized ? 1 : 0);
		command.Parameters.AddWithValue("$e", mod.Enabled ? 1 : 0);
		command.Parameters.AddWithValue("$area", (long)mod.SpawnAreaId);
		command.Parameters.AddWithValue("$now", mod.RegisteredAt);
		command.ExecuteNonQuery();
	}

	public bool NameInUse(string name, string excludeStableId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		// 证据 0x6167e3c「该名称已由启用的假人 MOD 使用。」⇒ 只在启用范围内唯一。
		command.CommandText = "SELECT 1 FROM cn115_server_mod WHERE name=$n AND enabled<>0 AND stable_id<>$id LIMIT 1";
		command.Parameters.AddWithValue("$n", name);
		command.Parameters.AddWithValue("$id", excludeStableId);
		return command.ExecuteScalar() is not null;
	}

	public int LeaderboardCount(string stableId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_server_mod_leaderboard WHERE stable_id=$id";
		command.Parameters.AddWithValue("$id", stableId);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	public bool PutLeaderboard(string stableId, int index, string name, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_server_mod_leaderboard(stable_id,idx,name,updated_at) VALUES($id,$i,$n,$now)
			ON CONFLICT(stable_id,idx) DO UPDATE SET name=excluded.name, updated_at=excluded.updated_at
			""";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$i", index);
		command.Parameters.AddWithValue("$n", name);
		command.Parameters.AddWithValue("$now", now);
		return command.ExecuteNonQuery() > 0;
	}

	public int PlayerCount(string stableId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_server_mod_player WHERE stable_id=$id";
		command.Parameters.AddWithValue("$id", stableId);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	public bool HasPlayer(string stableId, long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_server_mod_player WHERE stable_id=$id AND account_id=$a LIMIT 1";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$a", account);
		return command.ExecuteScalar() is not null;
	}

	public bool HasLeaderboard(string stableId, int index)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_server_mod_leaderboard WHERE stable_id=$id AND idx=$i LIMIT 1";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$i", index);
		return command.ExecuteScalar() is not null;
	}

	public byte[]? ReadPlayer(string stableId, long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT payload FROM cn115_server_mod_player WHERE stable_id=$id AND account_id=$a";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$a", account);
		object? value = command.ExecuteScalar();
		return value as byte[];
	}

	public void PutPlayer(string stableId, long account, byte[] payload, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_server_mod_player(stable_id,account_id,payload,updated_at) VALUES($id,$a,$p,$now)
			ON CONFLICT(stable_id,account_id) DO UPDATE SET payload=excluded.payload, updated_at=excluded.updated_at
			""";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", payload);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public IReadOnlyList<ServerModPlayerDataCn115> Players(string stableId, int take)
	{
		EnsureSchema();
		List<ServerModPlayerDataCn115> rows = new List<ServerModPlayerDataCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT account_id,payload,updated_at FROM cn115_server_mod_player WHERE stable_id=$id ORDER BY account_id LIMIT $n";
		command.Parameters.AddWithValue("$id", stableId);
		command.Parameters.AddWithValue("$n", take);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new ServerModPlayerDataCn115(stableId, reader.GetInt64(0), (byte[])reader.GetValue(1), reader.GetInt64(2)));
		}
		return rows;
	}

	private static string Join(IReadOnlyList<string> values)
	{
		return string.Join('\u001f', values);
	}

	private static IReadOnlyList<string> Split(string value)
	{
		return string.IsNullOrEmpty(value) ? Array.Empty<string>() : value.Split('\u001f');
	}
}

public sealed class Cn115ServerMods(Cn115ServerModStore store, IProtocolLog log)
{
	/// <summary>证据 0x616409c「服务端 MOD 计划无效或超过 128 条规则。」</summary>
	public const int MaxRules = 128;

	/// <summary>证据 0x6164024「服务端 MOD 编码计划超过 64 MiB。」</summary>
	public const int MaxPlanBytes = 64 * 1024 * 1024;

	/// <summary>证据 0x6164fd4「每个 MOD 最多 8 个排行榜。」</summary>
	public const int MaxLeaderboards = 8;

	/// <summary>证据 0x616500c「每名玩家的 MOD 数据超过 512 字节。」</summary>
	public const int MaxPlayerDataBytes = 512;

	/// <summary>证据 0x6167cac「该 MOD 记录的玩家数据已达 10000 人。」</summary>
	public const int MaxPlayersPerMod = 10000;

	/// <summary>联网 AI 权限的声明名（证据 0x61644fc「本 MOD 没有声明 server.ai。」）</summary>
	public const string AiPermission = "server.ai";

	/// <summary>摊位权限的声明名（证据 0x6002d3c「MOD 未获授权：stall」）</summary>
	public const string StallPermission = "stall";

	/// <summary>合法的 server.apiVersion 集合。无证据（串里只有 3/6 的用法上下文）⇒ 必须注入。</summary>
	public IReadOnlyCollection<int>? SupportedApiVersions { get; init; }

	/// <summary>
	/// 服务器主人总闸。
	/// 证据 0x6163e8c「服务器主人关闭了所有 MOD 的联网 AI。」⇒ 关了就一律不许用 AI。
	/// </summary>
	public bool OwnerAllowsAi { get; init; }

	/// <summary>库指纹校验：返回 false 表示指纹无效（证据 0x615e084）。</summary>
	public Func<string, bool>? FingerprintValid { get; init; }

	/// <summary>出场区域校验：MOD 声明的 SpawnAreaId 是否与当前 PVF 匹配（证据 0x615e0c4）。</summary>
	public Func<uint, bool>? AreaMatches { get; init; }

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public IReadOnlyList<ServerModCn115> List()
	{
		return store.All();
	}

	public ServerModCn115? Find(string stableId)
	{
		return store.Read(stableId);
	}

	



	public ServerModOutcome Register(ServerModCn115 mod)
	{
		if (!ValidStableId(mod.StableId))
		{
			// 证据 0x6163fec「服务端 MOD 来源身份无效。」（稳定 ID 就是来源身份）
			return new ServerModOutcome(ServerModStatus.InvalidSourceIdentity);
		}
		if (string.IsNullOrWhiteSpace(mod.Name) || mod.Name.Length > 64)
		{
			return new ServerModOutcome(ServerModStatus.InvalidSourceIdentity);
		}
		if (SupportedApiVersions is not null && !SupportedApiVersions.Contains(mod.ApiVersion))
		{
			// 证据 0x615d34c「不支持的服务端 MOD API 或规则数量。」
			return new ServerModOutcome(ServerModStatus.UnsupportedApi);
		}
		if (FingerprintValid is not null && !FingerprintValid(mod.LibraryFingerprint))
		{
			// 证据 0x615e084「假人 MOD 依赖、权限或库指纹无效。」
			return new ServerModOutcome(ServerModStatus.InvalidLibraryFingerprint);
		}
		if (AreaMatches is not null && mod.SpawnAreaId != 0 && !AreaMatches(mod.SpawnAreaId))
		{
			// 证据 0x615e0c4「假人 PVF 或 MOD 出场区域不匹配」
			return new ServerModOutcome(ServerModStatus.AreaMismatch);
		}
		if (store.NameInUse(mod.Name, mod.StableId))
		{
			// 证据 0x6167e3c
			return new ServerModOutcome(ServerModStatus.NameInUse);
		}
		// 依赖必须是**已注册**的直接依赖：SendTo 不能绕过依赖（0x6083dc4 / 0x6083e04）。
		foreach (string dependency in mod.Dependencies)
		{
			if (dependency == mod.StableId || store.Read(dependency) is null)
			{
				return new ServerModOutcome(ServerModStatus.DependencyNotDirect);
			}
		}
		store.Upsert(mod with { RegisteredAt = mod.RegisteredAt > 0 ? mod.RegisteredAt : Clock() });
		log.Write(ProtocolLogLevel.Info, "SERVER-MOD", $"registered id={mod.StableId} api={mod.ApiVersion} deps={mod.Dependencies.Count}", 0L);
		return new ServerModOutcome(ServerModStatus.Accepted, store.Read(mod.StableId));
	}

	/// <summary>
	/// 授权/启停。授权位与启用位分开：未授权（0x6002d14）与未启用是两件事。
	/// </summary>
	public ServerModOutcome Authorize(string stableId, bool authorized, bool enabled)
	{
		ServerModCn115? mod = store.Read(stableId);
		if (mod is null)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		store.Upsert(mod with { Authorized = authorized, Enabled = enabled });
		log.Write(ProtocolLogLevel.Info, "SERVER-MOD", $"id={stableId} authorized={authorized} enabled={enabled}", 0L);
		return new ServerModOutcome(ServerModStatus.Accepted, store.Read(stableId));
	}

	/// <summary>MOD 能否使用联网 AI：三把锁都要过（总闸 / 声明 / 本 MOD 权限）。</summary>
	public ServerModOutcome CheckAi(string stableId)
	{
		ServerModCn115? mod = store.Read(stableId);
		if (mod is null)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		if (!OwnerAllowsAi)
		{
			// 证据 0x6163e8c「服务器主人关闭了所有 MOD 的联网 AI。」
			return new ServerModOutcome(ServerModStatus.AiDisabledByOwner, mod);
		}
		if (!mod.Permissions.Contains(AiPermission))
		{
			// 证据 0x61644fc「本 MOD 没有声明 server.ai。」
			return new ServerModOutcome(ServerModStatus.PermissionNotDeclared, mod);
		}
		if (!mod.Authorized || !mod.Enabled)
		{
			// 证据 0x6002d14「MOD 未获授权：」
			return new ServerModOutcome(ServerModStatus.NotAuthorized, mod);
		}
		return new ServerModOutcome(ServerModStatus.Accepted, mod);
	}

	/// <summary>MOD 能否开摊位：需要独立 stall 授权（0x6002d3c）。</summary>
	public ServerModOutcome CheckStall(string stableId)
	{
		ServerModCn115? mod = store.Read(stableId);
		if (mod is null)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		if (!mod.Permissions.Contains(StallPermission))
		{
			return new ServerModOutcome(ServerModStatus.PermissionNotDeclared, mod);
		}
		if (!mod.Authorized || !mod.Enabled)
		{
			return new ServerModOutcome(ServerModStatus.NotAuthorized, mod);
		}
		return new ServerModOutcome(ServerModStatus.Accepted, mod);
	}

	/// <summary>
	/// 调另一个 MOD：只允许**直接依赖**。
	/// 证据 0x6083dc4「SendTo 不能绕过 MOD 依赖。」/ 0x6083e04「SendTo 目标不在当前 MOD 的直接依赖范围内。」
	/// </summary>
	public ServerModOutcome CanCall(string fromStableId, string targetStableId)
	{
		ServerModCn115? from = store.Read(fromStableId);
		if (from is null || store.Read(targetStableId) is null)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		if (!from.Dependencies.Contains(targetStableId))
		{
			return new ServerModOutcome(ServerModStatus.DependencyNotDirect, from);
		}
		return new ServerModOutcome(ServerModStatus.Accepted, from);
	}

	/// <summary>规则数量准入（0x616409c：128 条）。</summary>
	public ServerModOutcome CheckRules(int rules, long planBytes)
	{
		if (rules <= 0)
		{
			// 证据 0x616406c「服务端 MOD 计划为空。」
			return new ServerModOutcome(ServerModStatus.EmptyPlan);
		}
		if (rules > MaxRules)
		{
			return new ServerModOutcome(ServerModStatus.TooManyRules);
		}
		if (planBytes > MaxPlanBytes)
		{
			// 证据 0x6164024 / 0x61640e4
			return new ServerModOutcome(ServerModStatus.PlanTooLarge);
		}
		return new ServerModOutcome(ServerModStatus.Accepted);
	}

	/// <summary>新增/更新一个排行榜（0x6164fd4：每 MOD 最多 8 个）。</summary>
	public ServerModOutcome PutLeaderboard(string stableId, int index, string name)
	{
		if (store.Read(stableId) is null)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		if (index < 0 || index >= MaxLeaderboards)
		{
			return new ServerModOutcome(ServerModStatus.TooManyLeaderboards);
		}
		// 换掉已有槽位不算新增；只有开新槽位才吃 8 个的上限。
		if (!store.HasLeaderboard(stableId, index) && store.LeaderboardCount(stableId) >= MaxLeaderboards)
		{
			return new ServerModOutcome(ServerModStatus.TooManyLeaderboards);
		}
		store.PutLeaderboard(stableId, index, name, Clock());
		return new ServerModOutcome(ServerModStatus.Accepted, store.Read(stableId));
	}

	/// <summary>
	/// 写一名玩家在某个 MOD 下的数据。
	/// 两条上限：每人 ≤512 字节（0x616500c）、每 MOD ≤10000 人（0x6167cac）。
	/// 已有该玩家时只受 512 限制（不占新名额）。
	/// </summary>
	public ServerModOutcome PutPlayerData(string stableId, long account, byte[] payload)
	{
		ServerModCn115? mod = store.Read(stableId);
		if (mod is null || account <= 0)
		{
			return new ServerModOutcome(ServerModStatus.InvalidStableId);
		}
		if (payload.Length > MaxPlayerDataBytes)
		{
			return new ServerModOutcome(ServerModStatus.PlayerDataTooLarge, mod);
		}
		if (!store.HasPlayer(stableId, account) && store.PlayerCount(stableId) >= MaxPlayersPerMod)
		{
			return new ServerModOutcome(ServerModStatus.TooManyPlayers, mod);
		}
		store.PutPlayer(stableId, account, payload, Clock());
		return new ServerModOutcome(ServerModStatus.Accepted, mod);
	}

	public byte[]? PlayerData(string stableId, long account)
	{
		return store.ReadPlayer(stableId, account);
	}

	private static bool ValidStableId(string stableId)
	{
		// 稳定 ID 按「来源身份」处理（0x6163fec）：只接受 [a-z0-9._-]，1..64。
		if (string.IsNullOrWhiteSpace(stableId) || stableId.Length > 64)
		{
			return false;
		}
		foreach (char c in stableId)
		{
			bool ok = c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-';
			if (!ok)
			{
				return false;
			}
		}
		return true;
	}
}






public sealed class Cn115ServerModsHandler(Cn115ServerMods mods, IProtocolLog log)
{
	/// <summary>仅服务端管理，不开放玩家侧请求。</summary>
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Server extension administration is not callable by game frames.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115ServerMods has no native request binding in this baseline.");
	}
}
