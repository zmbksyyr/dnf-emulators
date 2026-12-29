using System;
using System.Buffers.Binary;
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

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Hotkeys(SqliteHotkeyStore store, IProtocolLog log)
{
	public async Task RestoreAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		if (connection.Session.AccountId == account && connection.Session.SelectedCharacterId == character)
		{
			byte[] array = new byte[2] { 3, 4 };
			foreach (byte b in array)
			{
				await SendSnapshotAsync(connection, b, store.Read(account, character, b), ct);
			}
			connection.HotkeysReadyCharacter = character;
			log.Write(ProtocolLogLevel.Info, "HOTKEYS", $"Restored keyboard account/character scopes character={character}", connection.ConnectionId);
		}
	}

	public async Task SaveAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, byte[] plain, byte[] trailer, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		if (connection.HotkeysReadyCharacter != character)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null)
		{
			return;
		}
		ushort? hotkeySequence = connection.HotkeySequence;
		if (!hotkeySequence.HasValue)
		{
			return;
		}
		ushort valueOrDefault2 = hotkeySequence.GetValueOrDefault();
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		ushort num2 = (ushort)(num - valueOrDefault2);
		if (num2 >= 32768)
		{
			return;
		}
		if (num2 == 0)
		{
			byte[] hotkeyRequest = connection.HotkeyRequest;
			if (hotkeyRequest != null && ((ReadOnlySpan<byte>)hotkeyRequest.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)plain))
			{
				byte[] hotkeyReply = connection.HotkeyReply;
				if (hotkeyReply != null)
				{
					await connection.Sink.SendAsync(hotkeyReply, "CN115 repeated keyboard save", ct);
				}
			}
			return;
		}
		HotkeysCn115.Request request = HotkeysCn115.Parse(plain);
		SqliteHotkeyStore sqliteHotkeyStore = store;
		byte scope = request.Scope;
		byte num3 = request.Group;
		List<HotkeyRecord> list = new List<HotkeyRecord>();
		list.AddRange(request.Entries.Select((HotkeysCn115.Entry e) => new HotkeyRecord(e.Action, e.Key)));
		HotkeySnapshot snapshot = sqliteHotkeyStore.Save(valueOrDefault, character, scope, num3, new global::_003C_003Ez__ReadOnlyList<HotkeyRecord>(list));
		byte[] array = HotkeysCn115.Saved(request, snapshot.Account != null, snapshot.Character != null, trailer);
		byte[] array2 = GamePacketCn115.Seal(1, 2377, Cn115PacketCipher.Transform(cn115KeyMaterial, 2377, array, encrypt: true));
		connection.HotkeySequence = num;
		connection.HotkeyRequest = plain;
		connection.HotkeyReply = array2;
		await connection.Sink.SendAsync(array2, "CN115 saved keyboard bindings", ct);
		await SendSnapshotAsync(connection, request.Group, snapshot, ct);
		log.Write(ProtocolLogLevel.Info, "HOTKEYS", $"Saved keyboard character={character} scope={request.Scope} group={request.Group} changes={request.Entries.Length}", connection.ConnectionId);
	}

	private static async Task SendSnapshotAsync(GameConnectionState connection, byte group, HotkeySnapshot snapshot, CancellationToken ct)
	{
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		(byte, HotkeyRecord[])[] array = new(byte, HotkeyRecord[])[2]
		{
			(1, snapshot.Account),
			(0, snapshot.Character)
		};
		for (int i = 0; i < array.Length; i++)
		{
			(byte, HotkeyRecord[]) tuple = array[i];
			byte item = tuple.Item1;
			byte[] array2 = HotkeysCn115.Restore(item, group, tuple.Item2?.Select((HotkeyRecord e) => new HotkeysCn115.Entry(e.Action, e.Key)).ToArray());
			using MemoryStream output = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(array2);
			}
			byte[] array3 = output.ToArray();
			byte[] array4 = new byte[(array3.Length + 7) & -8];
			array3.CopyTo(array4, 0);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2822, Cn115PacketCipher.Transform(keys, 2822, array4, encrypt: true), compressed: true), $"CN115 keyboard restore scope={item} group={group}", ct);
		}
	}
}
