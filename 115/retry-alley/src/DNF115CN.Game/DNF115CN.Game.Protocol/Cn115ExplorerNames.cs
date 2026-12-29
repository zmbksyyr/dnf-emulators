using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

// 56.2.17.0 C1437 uses U32 name length, name bytes and two U16 fields.
// The canonical account_explorer snapshot stores up to16 encoded bytes.

/// <summary>
/// 一条冒险团名记录。NameBytes 是客户端原样回显用的 CP936 字节。
/// </summary>
public sealed record ExplorerNameCn115(long Account, byte[] NameBytes, long CreatedAt, long UpdatedAt)
{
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

/// <summary>冒险团列表的一行：名字 + 成员数（成员数由注入的委托提供，缺省 0=未知）。</summary>
public sealed record ExplorerListEntryCn115(long Account, byte[] NameBytes, int Members, long CreatedAt)
{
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

public enum ExplorerNameStatus
{
	Applied = 1,
	AlreadyNamed = 2,
	RenameNotSupported = 3,
	NameTaken = 4,
	TooShort = 5,
	TooLong = 6,
	InvalidEncoding = 7,
	InvalidIdentity = 8
}

public sealed record ExplorerNameOutcome(ExplorerNameStatus Status, ExplorerNameCn115? Name = null)
{
	public bool Ok => Status is ExplorerNameStatus.Applied or ExplorerNameStatus.AlreadyNamed;
}

public sealed class Cn115ExplorerNameStore(SqliteConnectionFactory factory)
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
				CREATE TABLE IF NOT EXISTS cn115_explorer_name(
					account_id INTEGER PRIMARY KEY,
					name_text  TEXT NOT NULL,
					name_bytes BLOB NOT NULL,
					created_at INTEGER NOT NULL,
					updated_at INTEGER NOT NULL
				);
				CREATE UNIQUE INDEX IF NOT EXISTS ux_cn115_explorer_name_text
					ON cn115_explorer_name(name_text);
				DELETE FROM cn115_explorer_name
				WHERE EXISTS(SELECT 1 FROM account_explorer e
					WHERE e.account_id=cn115_explorer_name.account_id
					AND length(e.name)>0 AND e.name<>cn115_explorer_name.name_bytes);
				INSERT OR IGNORE INTO account_explorer(account_id)
					SELECT n.account_id FROM cn115_explorer_name n JOIN account a USING(account_id);
				UPDATE account_explorer AS e SET name=(
					SELECT n.name_bytes FROM cn115_explorer_name n WHERE n.account_id=e.account_id)
				WHERE length(e.name)=0 AND EXISTS(
					SELECT 1 FROM cn115_explorer_name n WHERE n.account_id=e.account_id
					AND length(n.name_bytes) BETWEEN 1 AND 16 AND instr(n.name_bytes,x'00')=0
					AND NOT EXISTS(SELECT 1 FROM account_explorer other
						WHERE other.account_id<>e.account_id AND other.name=n.name_bytes));
				""";
			using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
			command.Transaction = transaction;
			command.ExecuteNonQuery();
			transaction.Commit();
			migrated = true;
		}
	}

	public ExplorerNameCn115? Read(long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT e.name,COALESCE(n.created_at,CAST(strftime('%s',a.created_at) AS INTEGER),0),
				COALESCE(n.updated_at,CAST(strftime('%s',a.created_at) AS INTEGER),0)
			FROM account_explorer e JOIN account a USING(account_id)
			LEFT JOIN cn115_explorer_name n USING(account_id)
			WHERE e.account_id=$a AND length(e.name)>0
			""";
		command.Parameters.AddWithValue("$a", account);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new ExplorerNameCn115(account, (byte[])reader.GetValue(0), reader.GetInt64(1), reader.GetInt64(2));
	}

	public bool Taken(string text, long excludeAccount)
	{
		EnsureSchema();
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM account_explorer WHERE name=$b AND account_id<>$a LIMIT 1";
		command.Parameters.AddWithValue("$b", Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback,
			DecoderFallback.ExceptionFallback).GetBytes(text));
		command.Parameters.AddWithValue("$a", excludeAccount);
		return command.ExecuteScalar() is not null;
	}

	/// <summary>保留既有写入入口。名字及旧表元数据在同一事务中更新。</summary>
	public void Write(long account, string text, byte[] bytes, long now, bool insertOnly)
	{
		Apply(account, text, bytes, now, allowRename: !insertOnly);
	}

	public ExplorerNameWriteStatus Apply(long account, string text, byte[] bytes, long now, bool allowRename)
	{
		if (Cn115NameCheckHandler.DecodeName(bytes) != text)
		{
			return ExplorerNameWriteStatus.Invalid;
		}
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using (SqliteCommand bootstrap = connection.CreateCommand())
        {
            bootstrap.Transaction=transaction;
            bootstrap.CommandText="INSERT OR IGNORE INTO account_explorer(account_id) SELECT account_id FROM account WHERE account_id=$a";
            bootstrap.Parameters.AddWithValue("$a",account);
            bootstrap.ExecuteNonQuery();
        }
        ExplorerNameWriteStatus status = SqliteExplorerStore.TrySetName(connection, transaction, account, bytes, allowRename);
		if (status is not (ExplorerNameWriteStatus.Applied or ExplorerNameWriteStatus.Unchanged))
		{
			return status;
		}
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
				INSERT INTO cn115_explorer_name(account_id,name_text,name_bytes,created_at,updated_at)
				VALUES($a,$t,$b,$now,$now)
				ON CONFLICT(account_id) DO UPDATE SET
					name_text=excluded.name_text, name_bytes=excluded.name_bytes,
					updated_at=CASE WHEN name_bytes=excluded.name_bytes THEN updated_at ELSE excluded.updated_at END
				""";
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$t", text);
		command.Parameters.AddWithValue("$b", bytes);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
		transaction.Commit();
		return status;
	}

	public IReadOnlyList<ExplorerNameCn115> All(int take)
	{
		EnsureSchema();
		List<ExplorerNameCn115> rows = new List<ExplorerNameCn115>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT e.account_id,e.name,
				COALESCE(n.created_at,CAST(strftime('%s',a.created_at) AS INTEGER),0),
				COALESCE(n.updated_at,CAST(strftime('%s',a.created_at) AS INTEGER),0)
			FROM account_explorer e JOIN account a USING(account_id)
			LEFT JOIN cn115_explorer_name n USING(account_id)
			WHERE length(e.name)>0 ORDER BY 3,e.account_id LIMIT $n
			""";
		command.Parameters.AddWithValue("$n", take);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			rows.Add(new ExplorerNameCn115(reader.GetInt64(0), (byte[])reader.GetValue(1), reader.GetInt64(2), reader.GetInt64(3)));
		}
		return rows;
	}

	public int Count()
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT count(*) FROM account_explorer WHERE length(name)>0";
		return Convert.ToInt32(command.ExecuteScalar() ?? 0);
	}
}

public sealed class Cn115ExplorerNames(Cn115ExplorerNameStore store, IProtocolLog log)
{
	public const int MinBytes = 1;

	public const int MaxBytes = 16;

	public static ReadOnlyMemory<byte> BootstrapBody { get; } = new byte[3];

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	/// <summary>
	/// 成员数来源。Cn115ExplorerClub 的成员账本在 Persistence 的 SqliteExplorerStore 里，
	/// 本文件不直连那张表（不动主库结构），改为注入。
	/// 未注入 ⇒ Members = 0（未知），列表照样可用。
	/// </summary>
	public Func<long, int>? MemberCount { get; init; }

	public ExplorerNameCn115? Read(long account)
	{
		return store.Read(account);
	}

	/// <summary>既有设名入口。改名授权由独立业务入口提供。</summary>
	public ExplorerNameOutcome Name(long account, byte[] nameBytes, bool allowRename = false)
	{
		if (account <= 0)
		{
			return new ExplorerNameOutcome(ExplorerNameStatus.InvalidIdentity);
		}
		if (nameBytes.Length < MinBytes)
		{
			return new ExplorerNameOutcome(ExplorerNameStatus.TooShort);
		}
		if (nameBytes.Length > MaxBytes)
		{
			return new ExplorerNameOutcome(ExplorerNameStatus.TooLong);
		}
		string text;
		try
		{
			text = Cn115NameCheckHandler.DecodeName(nameBytes);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			return new ExplorerNameOutcome(ExplorerNameStatus.InvalidEncoding);
		}
		if (!PvfRenamePolicy.Live.Accept(text, nameBytes, MaxBytes))
			return new ExplorerNameOutcome(ExplorerNameStatus.InvalidEncoding);
		long now = Clock();
		ExplorerNameWriteStatus status = store.Apply(account, text, nameBytes, now, allowRename: allowRename);
		if (status != ExplorerNameWriteStatus.Applied)
		{
			return new ExplorerNameOutcome(status switch
			{
				ExplorerNameWriteStatus.Unchanged => ExplorerNameStatus.AlreadyNamed,
				ExplorerNameWriteStatus.AlreadyNamed => ExplorerNameStatus.RenameNotSupported,
				ExplorerNameWriteStatus.Taken => ExplorerNameStatus.NameTaken,
				_ => ExplorerNameStatus.InvalidIdentity
			}, store.Read(account));
		}
		ExplorerNameCn115 written = store.Read(account)!;
		log.Write(ProtocolLogLevel.Info, "EXPLORER-NAME", $"account={account} named=1 bytes={nameBytes.Length}", 0L);
		return new ExplorerNameOutcome(ExplorerNameStatus.Applied, written);
	}

	/// <summary>冒险团列表。默认按创建时间，最多 <paramref name="take"/> 条（客户端一屏量级）。</summary>
	public IReadOnlyList<ExplorerListEntryCn115> List(int take = 64)
	{
		if (take <= 0)
		{
			return Array.Empty<ExplorerListEntryCn115>();
		}
		return store.All(take)
			.Select(n => new ExplorerListEntryCn115(n.Account, n.NameBytes, MemberCount?.Invoke(n.Account) ?? 0, n.CreatedAt))
			.ToArray();
	}
}

/// <summary>
/// 当前基线的 C1437 请求观察入口。
/// </summary>
public sealed class Cn115ExplorerNamesHandler(Cn115ExplorerNames names, IProtocolLog log)
{
	public const ushort RequestOpCode = 1437;

	// 56.2.17.0 senders 140DF73B0/140DF7600 use14208D180(U32/string),
	// then1401DAD30(U16) twice. Selector and mode semantics need separate evidence.
	public static (ushort Selector, ushort Mode, byte[] NameBytes) ParseRequest(ReadOnlySpan<byte> body, int maxBytes)
	{
		if (body.Length < 8)
		{
			throw new InvalidDataException("Explorer name request is shorter than its fixed fields");
		}
		uint length = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (maxBytes < 1 || length < 1 || length > (uint)maxBytes || length > (uint)(body.Length - 8))
		{
			throw new InvalidDataException("Explorer name length is outside the accepted range");
		}
		int end = checked(8 + (int)length);
		int padding = body.Length - end;
		if (padding > 0 && (padding > 15 || body.Length % 16 != 0 || body.Slice(end).IndexOfAnyExcept((byte)0) >= 0))
		{
			throw new InvalidDataException("Explorer name request has an unexpected tail");
		}
		ReadOnlySpan<byte> name = body.Slice(4, (int)length);
		if (name.Contains((byte)0))
		{
			throw new InvalidDataException("Explorer name contains a terminator");
		}
		return (BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4 + (int)length)),
			BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6 + (int)length)), name.ToArray());
	}

    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        byte[] reply=new byte[8]; ushort error=1;
        if(connection.Session.State==SessionState.CharacterSelected && connection.Session.AccountId is long account)
        {
            try
            {
                var request=ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span),Cn115ExplorerNames.MaxBytes);
                if(request.Mode>1) throw new InvalidDataException("Unknown explorer rename mode");
                // [SERVER_POLICY] Both native UI flows are free local renames. Selector does not burn a ticket.
                var outcome=names.Name(account,request.NameBytes,allowRename:true);
                if(outcome.Ok) reply[0]=1;
                error=outcome.Status==ExplorerNameStatus.NameTaken ? (ushort)19 : (ushort)2;
                log.Write(ProtocolLogLevel.Info,"EXPLORER-NAME",$"account={account} applied={reply[0]} mode={request.Mode}",connection.ConnectionId);
            }
            catch(Exception e) when(e is InvalidDataException or ArgumentException or SqliteException) {error=2;}
        }
        if(reply[0]==0) BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1),error);
        await Cn115AvatarFamilyWire.SendAsync(connection,RequestOpCode,reply,"CN115 explorer name result",ct).ConfigureAwait(false);
    }
}
