using System.Buffers.Binary;
using System.Text;
using DNF115CN.Protocol.Game;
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

// Pinned local friend persistence. [SERVER_POLICY] 50 friends, offline auto-accept.

/// <summary>一条好友关系行（账号级）。语义务必与 AccountFriendCn115 的账号语义一致。</summary>
public sealed record AccountFriendCn115(long Account, long PeerAccount, byte Status, long CreatedAt, long AcceptedAt)
{
	/// <summary>0 = 我发出的待接受请求；1 = 已确认好友。</summary>
	public const byte Pending = 0;

	public const byte Accepted = 1;

	public bool IsFriend => Status == Accepted;
}

/// <summary>回给客户端的一条好友投影：对方账号 + 对方用于显示的角色身份。</summary>
public sealed record FriendCn115(
	long PeerAccount,
	long PeerCharacter,
	byte[] NameBytes,
	byte Job,
	byte Growth,
	byte Awakening,
	uint Level,
	long AddedAt,
	bool Online)
{
	/// <summary>
	/// 客户端显示名用的是原始 CP936 字节（同 name/name_bytes 双写），
	/// 所以这里不存 string，只透传 NameBytes。
	/// </summary>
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

/// <summary>一条私聊待投递消息。只入队不回包：投递要等 S2C opcode 取证。</summary>
public sealed record FriendMessageCn115(
	long FromAccount,
	long FromCharacter,
	long ToAccount,
	long ToCharacter,
	byte[] Body,
	long CreatedAt);

public enum FriendStatus
{
	Applied = 1,
	AlreadyFriend = 2,
	SelfReference = 3,
	Full = 4,
	NotFound = 5,
	PeerFull = 6,
	MessageTooLong = 7,
	MessageEmpty = 8,
	NotFriend = 9,
	InvalidIdentity = 10
}

public sealed record FriendOutcome(FriendStatus Status, AccountFriendCn115? Relation = null, bool Mutual = false)
{
	public bool Ok => Status is FriendStatus.Applied or FriendStatus.AlreadyFriend;
}

public sealed class Cn115FriendStore(SqliteConnectionFactory factory)
{
	private readonly object gate = new();

	private bool migrated;

    public long ResolvePeer(string name)
    {
        using var c=factory.Open(); using var q=c.CreateCommand();
        q.CommandText="SELECT account_id FROM character WHERE name=$n COLLATE NOCASE ORDER BY character_id LIMIT 1";
        q.Parameters.AddWithValue("$n",name);return Convert.ToInt64(q.ExecuteScalar() ?? 0L);
    }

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
				CREATE TABLE IF NOT EXISTS cn115_friend(
					account_id   INTEGER NOT NULL,
					peer_account INTEGER NOT NULL,
					status       INTEGER NOT NULL CHECK(status IN (0,1)),
					created_at   INTEGER NOT NULL,
					accepted_at  INTEGER NOT NULL DEFAULT 0,
					PRIMARY KEY(account_id, peer_account),
					CHECK(account_id <> peer_account)
				);
				CREATE TABLE IF NOT EXISTS cn115_friend_message(
					seq            INTEGER PRIMARY KEY AUTOINCREMENT,
					from_account   INTEGER NOT NULL,
					from_character INTEGER NOT NULL,
					to_account     INTEGER NOT NULL,
					to_character   INTEGER NOT NULL,
					body           BLOB NOT NULL,
					created_at     INTEGER NOT NULL,
					read_at        INTEGER NOT NULL DEFAULT 0
				);
				CREATE INDEX IF NOT EXISTS ix_cn115_friend_message_inbox
					ON cn115_friend_message(to_account, read_at);
				""";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<AccountFriendCn115> Rows(long account, bool friendsOnly)
	{
		EnsureSchema();
		List<AccountFriendCn115> rows = new List<AccountFriendCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = friendsOnly
			? "SELECT peer_account,status,created_at,accepted_at FROM cn115_friend WHERE account_id=$a AND status=1 ORDER BY accepted_at, peer_account"
			: "SELECT peer_account,status,created_at,accepted_at FROM cn115_friend WHERE account_id=$a ORDER BY status, peer_account";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new AccountFriendCn115(account, reader.GetInt64(0), (byte)reader.GetInt32(1), reader.GetInt64(2), reader.GetInt64(3)));
		}
		return rows;
	}

	public AccountFriendCn115? Find(long account, long peer)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT status,created_at,accepted_at FROM cn115_friend WHERE account_id=$a AND peer_account=$p";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", peer);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new AccountFriendCn115(account, peer, (byte)reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2));
	}

	public IReadOnlyList<long> Incoming(long account)
	{
		EnsureSchema();
		List<long> rows = new List<long>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT account_id FROM cn115_friend WHERE peer_account=$a AND status=0 ORDER BY created_at";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(reader.GetInt64(0));
		}
		return rows;
	}

	public int Count(long account, byte status)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM cn115_friend WHERE account_id=$a AND status=$s";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$s", status);
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}

	/// <summary>
	/// 双向写入。两边要么都是 Accepted，要么都不动：单向好友是 115CN 没有的状态。
	/// </summary>
	public bool Link(long account, long peer, byte status, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		Upsert(connection, transaction, account, peer, status, now);
		Upsert(connection, transaction, peer, account, status, now);
		transaction.Commit();
		return true;
	}

	/// <summary>
	/// 单向写一行（用于「我发出、等对方确认」的待接受请求）。
	/// 与 <see cref="Link"/> 的区别：Link 是双向且同状态，这里刻意只动发起方。
	/// </summary>
	public bool LinkOneWay(long account, long peer, byte status, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		Upsert(connection, transaction, account, peer, status, now);
		transaction.Commit();
		return true;
	}

	private static void Upsert(SqliteConnection connection, SqliteTransaction transaction, long account, long peer, byte status, long now)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			INSERT INTO cn115_friend(account_id,peer_account,status,created_at,accepted_at)
			VALUES($a,$p,$s,$now,$accepted)
			ON CONFLICT(account_id,peer_account) DO UPDATE SET
				status=excluded.status,
				accepted_at=CASE WHEN excluded.accepted_at>0 THEN excluded.accepted_at ELSE cn115_friend.accepted_at END
			""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$p", peer);
		command.Parameters.AddWithValue("$s", status);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$accepted", status == AccountFriendCn115.Accepted ? now : 0L);
		command.ExecuteNonQuery();
	}

	// [SERVER_POLICY] A pending edge points from the requester to the recipient.
    // Reciprocal adds accept it; a requester cannot accept their own pending edge.
    internal FriendOutcome ChangeRequest(long account,long peer,int limit,long now,bool acceptOnly)
    {
        EnsureSchema();
        using var db=factory.Open();
        using var tx=db.BeginTransaction(deferred:false);
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$a",account);
        cmd.Parameters.AddWithValue("$p",peer);
        int Scalar(string sql) {cmd.CommandText=sql;return Convert.ToInt32(cmd.ExecuteScalar());}
        if(Scalar("SELECT COUNT(*) FROM account WHERE account_id IN ($a,$p)")!=2) return new FriendOutcome(FriendStatus.NotFound);
        int mine=Scalar("SELECT COALESCE((SELECT status FROM cn115_friend WHERE account_id=$a AND peer_account=$p),-1)");
        int theirs=Scalar("SELECT COALESCE((SELECT status FROM cn115_friend WHERE account_id=$p AND peer_account=$a),-1)");
        if(mine==AccountFriendCn115.Accepted) return new FriendOutcome(FriendStatus.AlreadyFriend);
        bool mutual=theirs==AccountFriendCn115.Pending;
        if(acceptOnly && !mutual)return new FriendOutcome(FriendStatus.NotFound);
        if(Scalar("SELECT COUNT(*) FROM cn115_friend WHERE account_id=$a AND status=1")>=limit)return new FriendOutcome(FriendStatus.Full);
        if(Scalar("SELECT COUNT(*) FROM cn115_friend WHERE account_id=$p AND status=1")>=limit)return new FriendOutcome(FriendStatus.PeerFull);
        if(mutual)
        {
            Upsert(db,tx,account,peer,AccountFriendCn115.Accepted,now);
            Upsert(db,tx,peer,account,AccountFriendCn115.Accepted,now);
        }
        else if(mine<0) Upsert(db,tx,account,peer,AccountFriendCn115.Pending,now);
        tx.Commit();
        return new FriendOutcome(FriendStatus.Applied,Find(account,peer),mutual);
    }

    public bool Unlink(long account, long peer)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		int removed = 0;
		foreach ((long a, long p) in new[] { (account, peer), (peer, account) })
		{
			using SqliteCommand command = connection.CreateCommand();
			command.Transaction = transaction;
			command.CommandText = "DELETE FROM cn115_friend WHERE account_id=$a AND peer_account=$p";
			command.Parameters.AddWithValue("$a", a);
			command.Parameters.AddWithValue("$p", p);
			removed += command.ExecuteNonQuery();
		}
		transaction.Commit();
		return removed > 0;
	}

	public long Enqueue(long fromAccount, long fromCharacter, long toAccount, long toCharacter, byte[] body, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_friend_message(from_account,from_character,to_account,to_character,body,created_at,read_at)
			VALUES($fa,$fc,$ta,$tc,$body,$now,0)
			""";
		command.Parameters.AddWithValue("$fa", fromAccount);
		command.Parameters.AddWithValue("$fc", fromCharacter);
		command.Parameters.AddWithValue("$ta", toAccount);
		command.Parameters.AddWithValue("$tc", toCharacter);
		command.Parameters.AddWithValue("$body", body);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
		command.Parameters.Clear();
		command.CommandText = "SELECT last_insert_rowid()";
		return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
	}

	public IReadOnlyList<FriendMessageCn115> Inbox(long account, bool unreadOnly, int take)
	{
		EnsureSchema();
		List<FriendMessageCn115> rows = new List<FriendMessageCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = unreadOnly
			? "SELECT from_account,from_character,to_account,to_character,body,created_at FROM cn115_friend_message WHERE to_account=$a AND read_at=0 ORDER BY seq LIMIT $n"
			: "SELECT from_account,from_character,to_account,to_character,body,created_at FROM cn115_friend_message WHERE to_account=$a ORDER BY seq DESC LIMIT $n";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$n", take);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new FriendMessageCn115(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), (byte[])reader.GetValue(4), reader.GetInt64(5)));
		}
		return rows;
	}
}

public sealed class Cn115Friend(Cn115FriendStore store, ICharacterStore characters, IProtocolLog log)
{
	/// <summary>[SERVER_POLICY] Maximum local friend relations.</summary>
	public int MaxFriends { get; init; } = 50;

	/// <summary>[SERVER_POLICY] Maximum CP936 message size.</summary>
	public int MaxMessageBytes { get; init; } = 256;

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public long ResolvePeer(string name) => store.ResolvePeer(name);
    public FriendOutcome LocalAdd(long account,long peer) => peer<=0
        ? new FriendOutcome(FriendStatus.NotFound) : Add(account,peer);

    public IReadOnlyList<AccountFriendCn115> Relations(long account)
	{
		return store.Rows(account, friendsOnly: true);
	}

	/// <summary>我发出、对方尚未确认的请求。</summary>
	public IReadOnlyList<AccountFriendCn115> PendingOutgoing(long account)
	{
		return store.Rows(account, friendsOnly: false).Where(static r => !r.IsFriend).ToArray();
	}

	/// <summary>对方发出、等我确认的请求。关系行在对方那侧，所以这里按 peer_account 反查。</summary>
	public IReadOnlyList<AccountFriendCn115> PendingIncoming(long account)
	{
		return store.Incoming(account).Select(peer => store.Find(peer, account)).OfType<AccountFriendCn115>().ToArray();
	}

	/// <summary>
	/// 好友列表投影。对方显示角色取该账号下等级最高的角色；
	/// [SERVER_POLICY] 显示对方最高等级的本地角色，
	///   现在按等级降序取第一条，可复现且不会返回空身份。
	/// </summary>
	public IReadOnlyList<FriendCn115> Project(long account)
	{
		List<FriendCn115> rows = new List<FriendCn115>();
		foreach (AccountFriendCn115 relation in Relations(account))
		{
			CharacterRecord? peer = characters.List(relation.PeerAccount)
				.OrderByDescending(static c => c.Level)
				.ThenBy(static c => c.Id)
				.FirstOrDefault();
			if (peer is null)
			{
				// 对方账号下已无角色：保留关系行但不投影（客户端好友栏不该出现空行）。
				continue;
			}
			rows.Add(new FriendCn115(
				relation.PeerAccount,
				peer.Id,
				peer.NameBytes,
				peer.Job,
				peer.Growth,
				peer.Awakening,
				(uint)peer.Level,
				relation.AcceptedAt,
				Online: false));
		}
		return rows;
	}

	/// <summary>
	/// 添加好友。互加时自动成为好友（对方先发起过请求）。
	/// 返回结构化状态，不 throw：调用方按 Status 决定回包。
	/// </summary>
	public FriendOutcome Add(long account, long peer) => Change(account,peer,acceptOnly:false);

    public FriendOutcome Accept(long account, long peer) => Change(account,peer,acceptOnly:true);

    private FriendOutcome Change(long account,long peer,bool acceptOnly)
    {
        if (account<=0 || peer<=0) return new FriendOutcome(FriendStatus.InvalidIdentity);
        if (account==peer) return new FriendOutcome(FriendStatus.SelfReference);
        var outcome=store.ChangeRequest(account,peer,MaxFriends,Clock(),acceptOnly);
        if(outcome.Status==FriendStatus.Applied)
            log.Write(ProtocolLogLevel.Info,"FRIEND",$"account={account} peer={peer} mutual={outcome.Mutual}",0L);
        return outcome;
    }

    public FriendOutcome Remove(long account, long peer)
	{
		if (store.Find(account, peer) is null && store.Find(peer, account) is null)
		{
			return new FriendOutcome(FriendStatus.NotFound);
		}
		bool removed = store.Unlink(account, peer);
		log.Write(ProtocolLogLevel.Info, "FRIEND", $"account={account} peer={peer} removed={removed}", 0L);
		return removed ? new FriendOutcome(FriendStatus.Applied) : new FriendOutcome(FriendStatus.NotFound);
	}

	/// <summary>
	/// 私聊。只对已是好友的账号开放，且只入队。
	/// 为什么不在线就投递：送达/已读要靠已取证的 S2C 包，未取证前不能造。
	/// </summary>
	public FriendOutcome Whisper(long account, long character, long peer, byte[] body)
	{
		if (body.Length == 0)
		{
			return new FriendOutcome(FriendStatus.MessageEmpty);
		}
		if (body.Length > MaxMessageBytes)
		{
			return new FriendOutcome(FriendStatus.MessageTooLong);
		}
		if (store.Find(account, peer) is not { IsFriend: true })
		{
			return new FriendOutcome(FriendStatus.NotFriend);
		}
		string text;
		try
		{
			text = Cn115NameCheckHandler.DecodeName(body);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			return new FriendOutcome(FriendStatus.MessageTooLong);
		}
		_ = text;
		long seq = store.Enqueue(account, character, peer, 0L, body, Clock());
		log.Write(ProtocolLogLevel.Info, "FRIEND", $"whisper seq={seq} account={account}->{peer} bytes={body.Length}", 0L);
		return new FriendOutcome(FriendStatus.Applied);
	}

	public IReadOnlyList<FriendMessageCn115> Pending(long account, int take = 32)
	{
		return store.Inbox(account, unreadOnly: true, take);
	}
}










// C1434 native senders 1442C1039 and 1442C11A9. Success reads one operation byte.
public sealed class Cn115FriendHandler(Cn115Friend friends,ICharacterStore characters,IProtocolLog log)
{
    public const ushort RequestOpCode=1434;
    public static (byte Operation,string Name) ParseRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length<6 || body[0] is not (4 or 5)) throw new InvalidDataException("Invalid friend operation");
        int n=checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)));
        if(n<1 || n>12 || n>body.Length-5) throw new InvalidDataException("Invalid friend name length");
        int end=5+n,pad=body.Length-end;
        if(pad>0 && (pad>15 || body.Length%8!=0 || body.Slice(end).IndexOfAnyExcept((byte)0)>=0)) throw new InvalidDataException("Invalid friend padding");
        return(body[0],Cn115NameCheckHandler.DecodeName(body.Slice(5,n).ToArray()));
    }
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        byte[] reply=new byte[8]; ushort error=2;
        if(connection.Session.State==SessionState.CharacterSelected && connection.Session.AccountId is long account
            && connection.Session.SelectedCharacterId is long id && characters.Find(account,id) is not null)
        {
            try
            {
                var request=ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span));
                long peer=friends.ResolvePeer(request.Name);
                // [SERVER_POLICY] 4 adds an offline local friend, 5 removes it. Unknown operations fail closed.
                var result=request.Operation==4 ? friends.LocalAdd(account,peer) : friends.Remove(account,peer);
                bool ok=result.Status is FriendStatus.Applied or FriendStatus.AlreadyFriend;
                reply[0]=(byte)(ok ? 1 : 0); if(ok) reply[1]=request.Operation;
                error=result.Status==FriendStatus.SelfReference ? (ushort)3 : (ushort)2;
                log.Write(ProtocolLogLevel.Info,"FRIEND",$"op={request.Operation} applied={ok}",connection.ConnectionId);
            }
            catch(Exception e) when(e is InvalidDataException or ArgumentException or SqliteException or OverflowException) {error=2;}
        }
        if(reply[0]==0) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1),error);
        await Cn115AvatarFamilyWire.SendAsync(connection,RequestOpCode,reply,"CN115 local friend result",ct).ConfigureAwait(false);
    }
}


#nullable enable annotations
/// <summary>Window 305: C1676 is a complete edit; C1677 reads N1682.
/// The confirmed index in C2391 is not a friend identifier or an edit payload.</summary>
internal static class Cn115FriendGroupWire
{
    internal const ushort Save = 1676, Read = 1677, Snapshot = 1682;
    internal const int Rows = 8, Size = 145;
    private const int Colors = 1, Orders = 33, Names = 41, Stride = 13;

    internal static bool ValidEdit(ReadOnlySpan<byte> body)
    {
        if (body.Length != Size || body[0] != 0) return false;
        int seen = 0;
        for (int i = 0; i < Rows; i++)
        {
            int sort = body[Orders + i];
            if (sort is < 1 or > Rows || (seen & (1 << sort)) != 0) return false;
            seen |= 1 << sort;
            var name = body.Slice(Names + i * Stride, Stride);
            int end = name.IndexOf((byte)0);
            if (end < 0 || name[end..].IndexOfAnyExcept((byte)0) >= 0) return false;
            if (end == 0) continue; // Empty rows and a reset are representable.
            try { _ = Cn115NameCheckHandler.DecodeName(name[..end].ToArray()); }
            catch (Exception e) when (e is InvalidDataException or DecoderFallbackException or EncoderFallbackException)
            { return false; }
        }
        return true;
    }

    internal static byte[]? Edit(ReadOnlySpan<byte> body)
        => body.Length is Size or 148 && body[Size..].IndexOfAnyExcept((byte)0) < 0
            && ValidEdit(body[..Size]) ? body[..Size].ToArray() : null;

    internal static byte[] Encode(byte[]? edit)
    {
        // Zero order on an unconfigured account asks the window to apply its defaults.
        if (edit is null) return new byte[Rows * 9];
        if (!ValidEdit(edit)) throw new InvalidDataException("Invalid saved friend groups");
        using var buffer = new MemoryStream(Rows * 21);
        using var writer = new BinaryWriter(buffer);
        for (int i = 0; i < Rows; i++)
        {
            writer.Write(BinaryPrimitives.ReadUInt32LittleEndian(edit.AsSpan(Colors + i * 4)));
            writer.Write(edit[Orders + i]);
            var field = edit.AsSpan(Names + i * Stride, Stride);
            int count = field.IndexOf((byte)0);
            writer.Write(count);
            writer.Write(field[..count]);
        }
        return buffer.ToArray();
    }
}

/// <summary>[SERVER_POLICY] Account-local presentation data only. A single conditional
/// UPSERT atomically commits all eight groups and makes unmodified retries no-ops.</summary>
internal sealed class Cn115FriendGroupStore(SqliteConnectionFactory factory)
{
    internal static void EnsureSchema(SqliteConnectionFactory factory)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS cn115_friend_groups(
                account_id INTEGER PRIMARY KEY CHECK(account_id > 0),
                layout BLOB NOT NULL CHECK(typeof(layout)='blob' AND length(layout)=145),
                revision INTEGER NOT NULL CHECK(revision > 0)
            );
            """;
        cmd.ExecuteNonQuery();
    }

    internal byte[]? Find(long account)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT layout FROM cn115_friend_groups WHERE account_id=$account";
        cmd.Parameters.AddWithValue("$account", account);
        return (byte[]?)cmd.ExecuteScalar();
    }

    internal bool Save(long account, byte[] layout)
    {
        if (account <= 0 || !Cn115FriendGroupWire.ValidEdit(layout)) throw new InvalidDataException("Group edit rejected");
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cn115_friend_groups(account_id,layout,revision) VALUES($account,$layout,1)
            ON CONFLICT(account_id) DO UPDATE SET layout=excluded.layout,revision=revision+1
            WHERE cn115_friend_groups.layout<>excluded.layout;
            """;
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.Add("$layout", SqliteType.Blob).Value = layout;
        return cmd.ExecuteNonQuery() == 1;
    }
}

internal sealed class Cn115FriendGroupHandler(ushort op, Cn115FriendGroupStore store, SqliteConnectionFactory factory,
    ICharacterStore characters, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => op;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account
            || account <= 0 || connection.Session.SelectedCharacterId is not long id || characters.Find(account,id) is null
            || connection.Cn115KeyMaterial is not { Length: 334 } key) return;
        ct.ThrowIfCancellationRequested();
        byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, op, frame.Span);
        if (op == Cn115FriendGroupWire.Save)
        {
            var edit = Cn115FriendGroupWire.Edit(body);
            if (edit is null) { Note("reject"); return; }
            Note(store.Save(account,edit) ? "changed" : "unchanged");
            return; // No speculative S1676 or unsolicited account notification.
        }
        if (op != Cn115FriendGroupWire.Read || body.Length is not (0 or 8) || body.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
        { Note("reject"); return; }
        byte[] snapshot = Cn115FriendGroupWire.Encode(store.Find(account));
        const ushort notification = Cn115FriendGroupWire.Snapshot;
        byte[] packet = GamePacketCn115.Seal(0, notification,
            Cn115PacketCipher.Transform(key, notification, snapshot, encrypt:true));
        await connection.Sink.SendAsync(packet, "CN115 account friend groups N1682", ct).ConfigureAwait(false);
        Note("snapshot");
        await Cn115FriendMemberHandler.SendRosterAsync(connection,account,factory,characters,log,ct).ConfigureAwait(false);
        void Note(string state) => log.Write(ProtocolLogLevel.Info, "FRIEND-GROUPS",
            $"op={op} state={state}", connection.ConnectionId);
    }
}

// Current client: the two strings identify the displayed peer and the private note.
// [SERVER_POLICY] Membership belongs to the directed, accepted account relation.
// Use the same representative as Project(), not the character who happens to be logged in.
internal sealed record Cn115FriendMember(byte[] Display, byte[] Note, byte Group);

internal static class Cn115FriendMemberWire
{
    public const ushort Edit = 1435, Roster = 1364;

    private static byte[] Field(ReadOnlySpan<byte> body, ref int offset, int max, bool allowEmpty)
    {
        if (body.Length - offset < 4) throw new InvalidDataException("Missing friend field");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset));
        offset += 4;
        if (count > max || count > body.Length - offset || (!allowEmpty && count == 0))
            throw new InvalidDataException("Invalid friend field length");
        byte[] value = body.Slice(offset, (int)count).ToArray();
        offset += value.Length;
        if (value.Length != 0) _ = Cn115NameCheckHandler.DecodeName(value);
        return value;
    }

    internal static Cn115FriendMember Parse(ReadOnlySpan<byte> body)
    {
        int offset = 0;
        var display = Field(body, ref offset, 16, false);
        var note = Field(body, ref offset, 40, true);
        if (offset == body.Length || body[offset] > Cn115FriendGroupWire.Rows)
            throw new InvalidDataException("Invalid friend group");
        byte group = body[offset++];
        if (body.Length != offset && (body.Length % 8 != 0 || body.Length - offset > 15 ||
            body[offset..].IndexOfAnyExcept((byte)0) >= 0)) throw new InvalidDataException("Invalid friend padding");
        return new(display, note, group);
    }

    private static void WriteField(BinaryWriter w, byte[] value)
    {
        w.Write(value.Length);
        w.Write(value);
    }

    internal static byte[] Reply(Cn115FriendMember? row)
    {
        if (row is null) return [0, 2, 0]; // locally rejected, no echo on failure
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)1);
        WriteField(w, row.Display);
        WriteField(w, row.Note);
        w.Write(row.Group);
        return ms.ToArray();
    }

    internal static byte[] EncodeRoster(IReadOnlyList<(FriendCn115 Peer, Cn115FriendMember Detail)> entries)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(checked((byte)entries.Count));
        foreach (var (peer, detail) in entries)
        {
            // N1364: offline projection. Do not invent a remote session, channel or presence event.
            w.Write((ushort)0); w.Write((byte)0);
            WriteField(w, peer.NameBytes);
            w.Write(peer.Job); w.Write(peer.Growth); w.Write(peer.Awakening);
            w.Write(checked((ushort)peer.Level));
            WriteField(w, detail.Display);
            WriteField(w, detail.Note);
            w.Write(0); w.Write((byte)0); w.Write(detail.Group);
            w.Write((byte)0); w.Write(0); w.Write(0); w.Write((byte)0); w.Write(0);
        }
        return ms.ToArray();
    }
}

internal sealed class Cn115FriendMemberStore(SqliteConnectionFactory factory)
{
    internal static void EnsureSchema(SqliteConnectionFactory factory)
    {
        using var db = factory.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS cn115_friend_membership(
                account_id INTEGER NOT NULL, peer_account INTEGER NOT NULL,
                group_id INTEGER NOT NULL CHECK(group_id BETWEEN 0 AND 8),
                note BLOB NOT NULL CHECK(typeof(note)='blob' AND length(note)<=40),
                revision INTEGER NOT NULL CHECK(revision>0),
                PRIMARY KEY(account_id,peer_account), CHECK(account_id<>peer_account),
                FOREIGN KEY(account_id,peer_account) REFERENCES cn115_friend(account_id,peer_account) ON DELETE CASCADE
            );
            CREATE TRIGGER IF NOT EXISTS cn115_friend_membership_delete AFTER DELETE ON cn115_friend
            BEGIN
                DELETE FROM cn115_friend_membership WHERE account_id=OLD.account_id AND peer_account=OLD.peer_account;
            END;
            CREATE TRIGGER IF NOT EXISTS cn115_friend_membership_pending AFTER UPDATE OF status ON cn115_friend
            WHEN NEW.status<>1 BEGIN
                DELETE FROM cn115_friend_membership WHERE account_id=OLD.account_id AND peer_account=OLD.peer_account;
            END;
            """;
        cmd.ExecuteNonQuery();
    }

    internal bool Save(long account, long peer, Cn115FriendMember entry)
    {
        if (account <= 0 || peer <= 0 || account == peer) return false;
        using var db = factory.Open();
        using var tx = db.BeginTransaction();
        using var q = db.CreateCommand();
        q.Transaction = tx;
        q.CommandText = """
            SELECT 1 FROM cn115_friend f
             WHERE f.account_id=$a AND f.peer_account=$p AND f.status=1
               AND $display=(SELECT name_bytes FROM character WHERE account_id=$p
                             ORDER BY level DESC,character_id LIMIT 1)
            """;
        q.Parameters.AddWithValue("$a", account);
        q.Parameters.AddWithValue("$p", peer);
        q.Parameters.Add("$display", SqliteType.Blob).Value = entry.Display;
        if (q.ExecuteScalar() is null) return false;
        q.CommandText = """
            INSERT INTO cn115_friend_membership(account_id,peer_account,group_id,note,revision)
            VALUES($a,$p,$group,$note,1)
            ON CONFLICT(account_id,peer_account) DO UPDATE SET
              group_id=excluded.group_id,note=excluded.note,revision=revision+1
            WHERE group_id<>excluded.group_id OR note<>excluded.note
            """;
        q.Parameters.AddWithValue("$group", entry.Group);
        q.Parameters.Add("$note", SqliteType.Blob).Value = entry.Note;
        q.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    internal List<(FriendCn115 Peer, Cn115FriendMember Detail)> Roster(long account, IReadOnlyList<FriendCn115> projection)
    {
        var result = new List<(FriendCn115, Cn115FriendMember)>();
        if (projection.Count == 0) return result;
        var visible = projection.ToDictionary(p => p.PeerAccount);
        using var db = factory.Open();
        using var q = db.CreateCommand();
        q.CommandText = """
            SELECT f.peer_account,coalesce(m.group_id,0),coalesce(m.note,X'')
              FROM cn115_friend f LEFT JOIN cn115_friend_membership m
                ON f.account_id=m.account_id AND f.peer_account=m.peer_account
             WHERE f.account_id=$a AND f.status=1 ORDER BY f.peer_account
            """;
        q.Parameters.AddWithValue("$a",account);
        using var reader = q.ExecuteReader();
        while (reader.Read())
        {
            if (!visible.TryGetValue(reader.GetInt64(0),out var p)) continue;
            result.Add((p,new(p.NameBytes,(byte[])reader.GetValue(2),checked((byte)reader.GetInt32(1)))));
        }
        return result;
    }
}

internal sealed class Cn115FriendMemberHandler(SqliteConnectionFactory factory, ICharacterStore characters,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => Cn115FriendMemberWire.Edit;
    private readonly Cn115Friend friends = new(new Cn115FriendStore(factory), characters, log);
    private readonly Cn115FriendMemberStore members = new(factory);

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account
            || account <= 0 || connection.Session.SelectedCharacterId is not long id || characters.Find(account,id) is null
            || connection.Cn115KeyMaterial is not { Length: 334 }) return;
        ct.ThrowIfCancellationRequested();
        Cn115FriendMember? saved = null;
        try
        {
            var request = Cn115FriendMemberWire.Parse(Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span));
            var targets = friends.Project(account).Where(p => p.NameBytes.AsSpan().SequenceEqual(request.Display)).Take(2).ToArray();
            if (targets.Length == 1 && members.Save(account,targets[0].PeerAccount,request)) saved = request;
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException)
        {
            // Reject malformed values. The authenticated account is never part of the request body.
        }
        await Cn115AvatarFamilyWire.SendAsync(connection,OpCode,Cn115FriendMemberWire.Reply(saved),
            "CN115 friend note and group",ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info,"FRIEND-MEMBER",$"op={OpCode} accepted={saved is not null}",connection.ConnectionId);
    }

    internal static async Task SendRosterAsync(GameConnectionState connection, long account,
        SqliteConnectionFactory factory, ICharacterStore characters, IProtocolLog log, CancellationToken ct)
    {
        // [SERVER_POLICY] Refresh offline rows after the native group read, even on a fresh session.
        var view = new Cn115Friend(new Cn115FriendStore(factory), characters, log).Project(account);
        if (view.Count == 0) return;
        var rows = new Cn115FriendMemberStore(factory).Roster(account, view);
        if (rows.Count == 0 || connection.Cn115KeyMaterial is not { Length: 334 } key) return;
        var body = Cn115FriendMemberWire.EncodeRoster(rows);
        const ushort notification = Cn115FriendMemberWire.Roster;
        byte[] packet = GamePacketCn115.Seal(0,notification,
            Cn115PacketCipher.Transform(key,notification,body,encrypt:true));
        await connection.Sink.SendAsync(packet,"CN115 offline friend roster N1364",ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info,"FRIEND-MEMBER",$"op={notification} rows={rows.Count}",connection.ConnectionId);
    }
}
