using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;





























public sealed record ChatShortcutEntry(int Slot, byte[] Text);

public enum ChatShortcutStatus
{
	Saved = 1,
	TooMany = 2,
	TooLong = 3,
	InvalidText = 4,
	Duplicate = 5,
	SlotOutOfRange = 6
}

public sealed record ChatShortcutSaveOutcome(ChatShortcutStatus Status, int Saved = 0)
{
	public bool Ok => Status == ChatShortcutStatus.Saved;
}

public sealed class Cn115ChatShortcutStore(SqliteConnectionFactory factory)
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
			command.CommandText = "CREATE TABLE IF NOT EXISTS character_chat_shortcut(\r\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\r\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 63),\r\n    text BLOB NOT NULL CHECK(length(text) BETWEEN 1 AND 96),\r\n    updated_at INTEGER NOT NULL,\r\n    PRIMARY KEY(character_id,slot))";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	public IReadOnlyList<ChatShortcutEntry> List(long characterId)
	{
		EnsureSchema();
		List<ChatShortcutEntry> entries = new List<ChatShortcutEntry>();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT slot, text FROM character_chat_shortcut WHERE character_id=$character ORDER BY slot";
		command.Parameters.AddWithValue("$character", characterId);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			entries.Add(new ChatShortcutEntry(reader.GetInt32(0), (byte[])reader.GetValue(1)));
		}
		return entries;
	}

	public void Replace(long characterId, IReadOnlyList<ChatShortcutEntry> entries, long nowUnix)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction();
		using (SqliteCommand delete = connection.CreateCommand())
		{
			delete.Transaction = transaction;
			delete.CommandText = "DELETE FROM character_chat_shortcut WHERE character_id=$character";
			delete.Parameters.AddWithValue("$character", characterId);
			delete.ExecuteNonQuery();
		}
		foreach (ChatShortcutEntry entry in entries)
		{
			using SqliteCommand insert = connection.CreateCommand();
			insert.Transaction = transaction;
			insert.CommandText = "INSERT INTO character_chat_shortcut(character_id,slot,text,updated_at) VALUES($character,$slot,$text,$now)";
			insert.Parameters.AddWithValue("$character", characterId);
			insert.Parameters.AddWithValue("$slot", entry.Slot);
			insert.Parameters.AddWithValue("$text", entry.Text);
			insert.Parameters.AddWithValue("$now", nowUnix);
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
	}
}

public sealed class Cn115ChatShortcuts(Cn115ChatShortcutStore store, IProtocolLog log)
{
	/// <summary>[SERVER_POLICY] Ten independently persisted shortcut slots.</summary>
	public int MaxShortcuts { get; init; } = 10;

	/// <summary>[SERVER_POLICY] Limit a shortcut to 64 CP936 bytes.</summary>
	public int MaxBytes { get; init; } = 64;

	public Func<long> Clock { get; init; } = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	public IReadOnlyList<ChatShortcutEntry> Load(CharacterRecord character)
	{
		return store.List(character.Id);
	}

	public ChatShortcutSaveOutcome Save(CharacterRecord character, IReadOnlyList<ChatShortcutEntry> entries)
	{
		if (entries.Count > MaxShortcuts)
		{
			return new ChatShortcutSaveOutcome(ChatShortcutStatus.TooMany);
		}
		HashSet<int> slots = new HashSet<int>();
		HashSet<string> texts = new HashSet<string>(StringComparer.Ordinal);
		foreach (ChatShortcutEntry entry in entries)
		{
			if (entry.Slot < 0 || entry.Slot >= MaxShortcuts)
			{
				return new ChatShortcutSaveOutcome(ChatShortcutStatus.SlotOutOfRange);
			}
			if (!slots.Add(entry.Slot))
			{
				return new ChatShortcutSaveOutcome(ChatShortcutStatus.SlotOutOfRange);
			}
			if (entry.Text.Length < 1 || entry.Text.Length > MaxBytes)
			{
				return new ChatShortcutSaveOutcome(ChatShortcutStatus.TooLong);
			}
			string text;
			try
			{
				text = Cn115NameCheckHandler.DecodeName(entry.Text);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
			{
				return new ChatShortcutSaveOutcome(ChatShortcutStatus.InvalidText);
			}
			if (!texts.Add(text))
			{
				return new ChatShortcutSaveOutcome(ChatShortcutStatus.Duplicate);
			}
		}
		store.Replace(character.Id, entries, Clock());
		log.Write(ProtocolLogLevel.Info, "CHAT-SHORTCUT", $"character={character.Id} saved={entries.Count}", 0L);
		return new ChatShortcutSaveOutcome(ChatShortcutStatus.Saved, entries.Count);
	}
}

public sealed class Cn115ChatShortcutsHandler(Cn115ChatShortcuts service, ICharacterStore characters, IProtocolLog log)
{
	
	public const ushort RequestOpCode = Cn115AvatarFamilyWire.PendingOpCode;

	/// <summary>
	/// 候选载荷：[1B 操作][1B 条数][条数 × (1B 槽位 + 1B 长度 + N 字节 CP936 文本)]。
	/// 此解析器仅适用于本地格式校验；不是原生快捷语的请求布局。
	/// </summary>
	public static (byte Operation, IReadOnlyList<ChatShortcutEntry> Entries) ParseRequest(ReadOnlySpan<byte> body, int maxBytes)
	{
		if (body.Length < 2)
		{
			throw new InvalidDataException("Chat shortcut request is shorter than 2 bytes");
		}
		byte operation = body[0];
		int count = body[1];
		List<ChatShortcutEntry> entries = new List<ChatShortcutEntry>(count);
		int offset = 2;
		for (int i = 0; i < count; i++)
		{
			if (offset + 2 > body.Length)
			{
				throw new InvalidDataException("Chat shortcut entry header is truncated");
			}
			int slot = body[offset];
			int length = body[offset + 1];
			offset += 2;
			if (length < 1 || length > maxBytes || offset + length > body.Length)
			{
				throw new InvalidDataException("Chat shortcut text length is outside the accepted range");
			}
			entries.Add(new ChatShortcutEntry(slot, body.Slice(offset, length).ToArray()));
			offset += length;
		}
		if (offset != body.Length || operation > 1 || (operation == 1 && count != 0))
		{
			throw new InvalidDataException("Chat shortcut request has an invalid operation or trailing bytes");
		}
		return (operation, entries);
	}

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Local shortcut editing uses GmSocialApi; no pinned game request is bound.
		// Fail explicitly if a custom host calls an unbound adapter directly.
		ct.ThrowIfCancellationRequested();
		throw new NotSupportedException("Cn115ChatShortcuts has no native request binding in this baseline.");
	}
}
