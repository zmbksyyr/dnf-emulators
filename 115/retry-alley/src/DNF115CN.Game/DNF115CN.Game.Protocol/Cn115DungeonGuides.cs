using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DungeonGuides(SqliteDungeonGuideStore store, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1774;

	public Cn115CharacterOptions? CharacterOptions { get; init; }

	public byte OculusImage(long account, long character)
	{
		return store.OculusImage(account, character);
	}

	public async Task RestoreAsync(GameConnectionState c, CancellationToken ct)
	{
		if (!Owner(c, out var account, out var character))
		{
			return;
		}
		ClientSettingRecord[] source = store.Read(account, character);
		List<ClientSettingsCn115.Entry> list = new List<ClientSettingsCn115.Entry>();
		list.AddRange(source.Select((ClientSettingRecord e) => new ClientSettingsCn115.Entry((ushort)e.Key, (ushort)e.Value)));
		byte[] array = DungeonGuidesCn115.Restore(new global::_003C_003Ez__ReadOnlyList<ClientSettingsCn115.Entry>(list));
		if (CharacterOptions != null)
		{
			array = CharacterOptionsCn115.AppendToDungeonSettings(array, CharacterOptions.Restore(account, character));
		}
		using MemoryStream output = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array);
		}
		await Send(c, 0, 2821, output.ToArray(), compressed: true, ct);
	}

	public async Task SaveAsync(GameConnectionState c, ReadOnlyMemory<byte> plain, byte[] trailer, CancellationToken ct)
	{
		if (!Owner(c, out var account, out var character))
		{
			return;
		}
		byte[] body;
		try
		{
			ClientSettingsCn115.Request request = DungeonGuidesCn115.ParseSettings(plain.Span);
			SqliteDungeonGuideStore sqliteDungeonGuideStore = store;
			long account2 = account;
			long character2 = character;
			List<ClientSettingRecord> list = new List<ClientSettingRecord>();
			list.AddRange(request.Entries.Select((ClientSettingsCn115.Entry e) => new ClientSettingRecord(e.Key, e.Value)));
			if (!sqliteDungeonGuideStore.Save(account2, character2, new global::_003C_003Ez__ReadOnlyList<ClientSettingRecord>(list)))
			{
				return;
			}
			body = DungeonGuidesCn115.Saved(request, trailer);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "DUNGEON_GUIDE", "C2377 group5 rejected: " + ex.Message, c.ConnectionId);
			return;
		}
		await Send(c, 1, 2377, body, compressed: false, ct);
	}

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!Owner(c, out var account, out var character) || frame.Length != 21)
		{
			return;
		}
		try
		{
			bool hidden = DungeonGuidesCn115.ParseImage(Cn115PacketCipher.Transform(c.Cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			if (!store.SetOculusImage(account, character, hidden))
			{
				return;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "DUNGEON_GUIDE", "C1774 rejected: " + ex.Message, c.ConnectionId);
			return;
		}
		await Send(c, 1, OpCode, new byte[1] { 1 }, compressed: false, ct);
	}

	private static bool Owner(GameConnectionState c, out long account, out long character)
	{
		account = c.Session.AccountId.GetValueOrDefault();
		character = c.Session.SelectedCharacterId.GetValueOrDefault();
		if (account > 0 && character > 0 && c.Session.State == SessionState.CharacterSelected)
		{
			byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
			if (cn115KeyMaterial != null)
			{
				return cn115KeyMaterial.Length == 334;
			}
			return false;
		}
		return false;
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, bool compressed, CancellationToken ct)
	{
		byte[] array = new byte[(body.Length + 7) & -8];
		body.CopyTo(array, 0);
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, array, encrypt: true), compressed), "CN115 dungeon guide settings", ct);
	}
}
