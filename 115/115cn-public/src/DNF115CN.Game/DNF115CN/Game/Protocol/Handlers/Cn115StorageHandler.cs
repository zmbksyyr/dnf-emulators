using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115StorageHandler(ushort op, ICharacterStore characters, Cn115Storage storage, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => op;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ushort num = op;
		bool flag = ((num == 20 || (uint)(num - 305) <= 3u) ? true : false);
		if (!flag || frame.Length < 13 || connection.Session.State != SessionState.CharacterSelected)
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
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
        // R46: bind every storage transaction and all follow-up snapshots to the same
        // authenticated character generation. A committed request may finish after a
        // reconnect/reselect; in that case keep the durable commit but never leak its
        // success/snapshots into the newer character session.
        var r46Identity = connection.Session.ReadIdentity();
        if (r46Identity.Account != character.AccountId || r46Identity.Character != character.Id ||
            !connection.Session.Owns(r46Identity)) return;
		num = op;
		bool flag2;
		if ((uint)(num - 305) <= 1u)
		{
			flag2 = frame.Length != 13;
		}
		else
		{
			bool flag3;
			if (op == 20)
			{
				flag3 = frame.Length < 21 || (frame.Length - 13) % 8 != 0;
			}
			else
			{
				int length = frame.Length;
				bool flag4 = ((length == 21 || length == 29) ? true : false);
				flag3 = !flag4;
			}
			flag2 = flag3;
		}
		if (flag2)
		{
			return;
		}
		byte? sorting = null;
		bool replied = false;
		try
		{
			byte[] storageIdentityR321 = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false);
			ushort sequenceR321 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string key = Cn110NativeUtilityWireReplayR321.Storage(valueOrDefault, valueOrDefault2, op, sequenceR321, storageIdentityR321);
			StorageReceipt storageReceipt;
            if (!connection.Session.Owns(r46Identity)) return;
			if (op == 20)
			{
				byte[] array = storageIdentityR321;
				if (array.Length != 0 && array[0] < 128)
				{
					sorting = array[0];
				}
				StorageCommandCn115.SortRequest sortRequest = StorageCommandCn115.Sort(array);
				storageReceipt = storage.ClientSort(character, sortRequest, key, StorageCommandCn115.SortSuccess(sortRequest.Space));
			}
			else
			{
				num = op;
				if ((uint)(num - 305) <= 1u)
				{
					storageReceipt = storage.UpgradeAccount(character, op == 305, key, StorageCommandCn115.UpgradeSuccess(op));
				}
				else
				{
					uint amount = StorageCommandCn115.GoldAmount(storageIdentityR321);
					storageReceipt = storage.Gold(valueOrDefault, valueOrDefault2, amount, op == 307, key, null, StorageCommandCn115.GoldSuccess(amount));
				}
			}
            if (!connection.Session.Owns(r46Identity)) return;
			// The client unlocks sorting on ACK20. Send the new container first.
			if (sorting is byte space)
			{
				if (Cn115Storage.IsStorage(space))
					await storage.SendAsync(connection, character, ct);
				else
					await inventory.SendSpacesSnapshotAsync(connection, character, [space], ct);
				if (!connection.Session.Owns(r46Identity)) return;
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, op, Cn115PacketCipher.Transform(keys, op, storageReceipt.Response, encrypt: true)), $"CN115 committed storage C{op}", ct);
			replied = true;
			if (sorting.HasValue || !connection.Session.Owns(r46Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
			if (connection.Session.Owns(r46Identity)) await storage.SendAsync(connection, character, ct);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "STORAGE", $"C{op} rejected: {ex.Message}", connection.ConnectionId);
			if (sorting.HasValue)
			{
				byte valueOrDefault4 = sorting.GetValueOrDefault();
				if (!replied)
				{
					await connection.Sink.SendAsync(GamePacketCn115.Seal(1, op, Cn115PacketCipher.Transform(keys, op, StorageCommandCn115.SortFailure(valueOrDefault4, 19), encrypt: true)), $"CN115 rejected sort C{op} space={valueOrDefault4}", ct);
				}
			}
		}
	}
}
