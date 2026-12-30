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







































/// <summary>社交面板的一行：账号 + 关系 + 是否被拉黑 + 对方心情。</summary>
public sealed record SocialPeerCn115(
	long Account,
	long Character,
	byte[] NameBytes,
	uint Level,
	bool Friend,
	bool Blocked,
	bool PendingOutgoing,
	bool PendingIncoming,
	int Mood)
{
	/// <summary>客户端显示名走原始 CP936 字节（同 name/name_bytes 双写）。</summary>
	public string DisplayName
	{
		get
		{
			try
			{
				return Cn115NameCheckHandler.DecodeName(NameBytes);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
			{
				return string.Empty;
			}
		}
	}
}

/// <summary>社交聚合快照。只读投影，不落库。</summary>
public sealed record Cn115SocialSnapshot(
	long Account,
	IReadOnlyList<SocialPeerCn115> Friends,
	IReadOnlyList<SocialPeerCn115> Requests,
	IReadOnlyList<SocialPeerCn115> Blocked,
	int UnreadWhispers);

public enum SocialStatus
{
	Applied = 1,
	SelfReference = 2,
	AlreadyBlocked = 3,
	NotBlocked = 4,
	Full = 5,
	InvalidIdentity = 6
}

public sealed record SocialOutcome(SocialStatus Status)
{
	public bool Ok => Status == SocialStatus.Applied;
}

public sealed class Cn115SocialStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_social_block(
					account_id   INTEGER NOT NULL,
					peer_account INTEGER NOT NULL,
					created_at   INTEGER NOT NULL,
					reason       BLOB NULL,
					PRIMARY KEY(account_id, peer_account),
					CHECK(account_id <> peer_account)
				);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<long> Blocked(long account)
	{
		EnsureSchema();
		List<long> rows = new List<long>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT peer_account FROM cn115_social_block WHERE account_id=$a ORDER BY created_at, peer_account";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(reader.GetInt64(0));
		}
		return rows;
	}

	public bool IsBlocked(long account, long peer)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_social_block WHERE account_id=$a AND peer_account=$p LIMIT 1";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", peer);
		return command.ExecuteScalar() is not null;
	}

	public int Count(long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_social_block WHERE account_id=$a";
		command.Parameters.AddWithValue("$a", account);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	public bool Insert(long account, long peer, long now, byte[]? reason)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_social_block(account_id,peer_account,created_at,reason)
			VALUES($a,$p,$now,$reason)
			ON CONFLICT(account_id,peer_account) DO NOTHING
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", peer);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$reason", (object?)reason ?? DBNull.Value);
		return command.ExecuteNonQuery() > 0;
	}

	public bool Delete(long account, long peer)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_social_block WHERE account_id=$a AND peer_account=$p";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", peer);
		return command.ExecuteNonQuery() > 0;
	}
}

public sealed class Cn115Social(Cn115SocialStore store, ICharacterStore characters, IProtocolLog log)
{
	
	public int MaxBlocked { get; init; } = 100;

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>好友关系唯一真相源；未注入时聚合里好友与请求恒为空（不猜）。</summary>
	public Cn115Friend? Friends { get; init; }

	/// <summary>心情状态源；未注入时 Mood = 0（未知）。</summary>
	public Cn115Moods? Moods { get; init; }

	public bool IsBlocked(long account, long peer)
	{
		return store.IsBlocked(account, peer);
	}

	public SocialOutcome Block(long account, long peer, byte[]? reason = null)
	{
		if (account <= 0 || peer <= 0)
		{
			return new SocialOutcome(SocialStatus.InvalidIdentity);
		}
		if (account == peer)
		{
			return new SocialOutcome(SocialStatus.SelfReference);
		}
		if (store.Count(account) >= MaxBlocked)
		{
			return new SocialOutcome(SocialStatus.Full);
		}
		bool added = store.Insert(account, peer, Clock(), reason);
		log.Write(ProtocolLogLevel.Info, "SOCIAL", $"account={account} block={peer} added={added}", 0L);
		return new SocialOutcome(added ? SocialStatus.Applied : SocialStatus.AlreadyBlocked);
	}

	public SocialOutcome Unblock(long account, long peer)
	{
		bool removed = store.Delete(account, peer);
		log.Write(ProtocolLogLevel.Info, "SOCIAL", $"account={account} unblock={peer} removed={removed}", 0L);
		return new SocialOutcome(removed ? SocialStatus.Applied : SocialStatus.NotBlocked);
	}

	/// <summary>
	/// 聚合快照。好友/请求来自 Cn115Friend（只读），黑名单来自本 store，心情来自 Cn115Moods。
	/// 拉黑的一方不出现在 Friends 里：客户端不该把「已拉黑」画成好友行。
	/// </summary>
	public Cn115SocialSnapshot Snapshot(long account)
	{
		List<SocialPeerCn115> friends = new List<SocialPeerCn115>();
		List<SocialPeerCn115> requests = new List<SocialPeerCn115>();
		List<SocialPeerCn115> blocked = new List<SocialPeerCn115>();
		HashSet<long> blockedAccounts = new HashSet<long>(store.Blocked(account));
		IReadOnlyList<AccountFriendCn115> relations = Friends?.Relations(account) ?? Array.Empty<AccountFriendCn115>();
		foreach (AccountFriendCn115 relation in relations)
		{
			if (blockedAccounts.Contains(relation.PeerAccount))
			{
				// 已拉黑的一方不画成好友行。
				continue;
			}
			friends.Add(Project(relation.PeerAccount, friend: true, blocked: false, pendingOut: false, pendingIn: false));
		}
		if (Friends is not null)
		{
			foreach (AccountFriendCn115 relation in Friends.PendingOutgoing(account))
			{
				requests.Add(Project(relation.PeerAccount, friend: false, blocked: false, pendingOut: true, pendingIn: false));
			}
			foreach (AccountFriendCn115 relation in Friends.PendingIncoming(account))
			{
				requests.Add(Project(relation.PeerAccount, friend: false, blocked: false, pendingOut: false, pendingIn: true));
			}
		}
		foreach (long peer in blockedAccounts)
		{
			bool isFriend = relations.Any(r => r.PeerAccount == peer);
			blocked.Add(Project(peer, isFriend, blocked: true, pendingOut: false, pendingIn: false));
		}
		int unread = Friends?.Pending(account, take: 128).Count ?? 0;
		return new Cn115SocialSnapshot(account, friends, requests, blocked, unread);
	}

	private SocialPeerCn115 Project(long peer, bool friend, bool blocked, bool pendingOut, bool pendingIn)
	{
		CharacterRecord? character = characters.List(peer)
			.OrderByDescending(static c => c.Level)
			.ThenBy(static c => c.Id)
			.FirstOrDefault();
		int mood = 0;
		if (Moods is not null && character is not null)
		{
			mood = Moods.Current(peer, character.Id).Mood;
		}
		return new SocialPeerCn115(
			peer,
			character?.Id ?? 0L,
			character?.NameBytes ?? Array.Empty<byte>(),
			character is null ? 0u : (uint)character.Level,
			friend,
			blocked,
			pendingOut,
			pendingIn,
			mood);
	}
}

/// <summary>
/// Observes the two-byte C2391 sender found in the pinned 56.2.17.0 client.
/// Its response and business meaning still require native evidence.
/// </summary>
public sealed class Cn115SocialHandler
{
	public const ushort RequestOpCode = 2391;
	private readonly IProtocolLog log;

	public Cn115SocialHandler(Cn115Social social, IProtocolLog log)
	{
		ArgumentNullException.ThrowIfNull(social);
		ArgumentNullException.ThrowIfNull(log);
		this.log = log;
	}

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.AccountId is null)
		{
			return Task.CompletedTask;
		}

		try
		{
			byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span);
			// sub_1442C0880 and sub_1442C8F70 both serialize exactly two bytes.
			// The previous account-id block/unblock parser had no matching sender.
			// The session cipher preserves its eight-byte block padding on decrypt.
			if (body.Length != 8 || body.AsSpan(2).IndexOfAnyExcept((byte)0) >= 0)
			{
				log.Write(ProtocolLogLevel.Warn, "SOCIAL-QUERY",
					$"op=2391 body={body.Length} expectedPadded=8 accepted=0", connection.ConnectionId);
				return Task.CompletedTask;
			}
			log.Write(ProtocolLogLevel.Info, "SOCIAL-QUERY",
				$"op=2391 body=2 padded={body.Length} byte0={body[0]} byte1={body[1]} observationOnly=1", connection.ConnectionId);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "SOCIAL-QUERY", "Invalid C2391 frame: " + ex.Message, connection.ConnectionId);
		}
		return Task.CompletedTask;
	}
}
