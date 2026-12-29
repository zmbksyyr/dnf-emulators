using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MoveItemHandler(ICharacterStore characters, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log, Cn115StackableMovement? stacks = null, Cn115Storage? storage = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 19;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 45)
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
		if ((object)character == null || character.Level < 1)
		{
			return;
		}
		ItemMoveCn115.Request request;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			request = ItemMoveCn115.Parse(array, allowEmpty: true);
			if (inventory.KnightShields == null || !Cn115KnightShields.Handles(character, request))
			{
				request = ItemMoveCn115.Parse(array);
			}
		}
		catch (InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", "Unsupported C19 body; no invented failure response", connection.ConnectionId);
			return;
		}
		byte[] body = ItemMoveCn115.BuildSuccess(request, Convert.FromHexString(options.EquipmentMoveTrailerHex));
		bool changesCharm = inventory.ChangesQuickCharm(request);
		Cn115KnightShields knightShields = inventory.KnightShields;
		if (knightShields != null && Cn115KnightShields.Handles(character, request))
		{
			try
			{
				string key = $"shield-move:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				body = knightShields.Move(character, key, request, body).Response;
			}
			catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException || ex2 is SqliteException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "SHIELD", "Move rejected: " + ex2.Message, connection.ConnectionId);
				await knightShields.SendAsync(connection, character, ct);
				return;
			}
			await knightShields.SendAsync(connection, character, ct);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, body, encrypt: true)), "CN115 shield selection movement", ct);
			await inventory.RefreshAsync(connection, character, ct);
			return;
		}
		if (storage != null && (Cn115Storage.IsStorage(request.Bag) || Cn115Storage.IsStorage(request.OtherBag)))
		{
			Cn115TitleSync.SelectionToken selection = Cn115TitleSync.CaptureSelection(connection);
			string? operationToken = connection.Session.Token;
			bool Current() => !ct.IsCancellationRequested
				&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, selection)
				&& ReferenceEquals(connection.Cn115KeyMaterial, keys)
				&& ReferenceEquals(connection.Session.Token, operationToken);
			StorageReceipt? committed = null;
			try
			{
				inventory.BuildBags(connection, character);
				Cn115Storage.Bodies(storage.Read(valueOrDefault, valueOrDefault2));
				if (changesCharm)
				{
					inventory.BuildRefresh(connection, character);
				}
				string key2 = $"storage-move:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				if (!Current()) return;
				committed = storage.Move(character, request, key2, ItemMoveCn115.BuildRequest(request), body);
			}
			catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is OverflowException || ex3 is ArgumentException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "STORAGE", "Storage move rejected: " + ex3.Message, connection.ConnectionId);
			}
			TitleGrantReportCn115 titleGrant = new(0, 0, 0, 0, 0, 0);
			if (committed is not null)
			{
				// Persisted facts authorize grants. Reconcile before transport so an ACK failure
				// cannot skip the committed event; replay reuses canonical grant idempotence.
				if (request.Bag == 0 || request.OtherBag == 0)
				{
					try
					{
						titleGrant = Cn115TitleCollectWiring.Achievements()?.ReportAfterInventoryChange(
							valueOrDefault, valueOrDefault2, connection.ConnectionId) ?? titleGrant;
					}
					catch (Exception ex) when (ex is not OperationCanceledException)
					{
						log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"origin=storage-move character={valueOrDefault2} committed=1 reconciliation failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
					}
				}
				Cn115TitleCollectWiring.StageCommittedEntries(connection, valueOrDefault, valueOrDefault2, titleGrant, selection, Current, log);
				if (!Current()) return;
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, committed.Response, encrypt: true)), "CN115 committed storage movement", ct);
				if (!Current()) return;
				await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(
					connection, valueOrDefault, valueOrDefault2, titleGrant, log, ct, selection, Current);
			}
			if (!Current()) return;
			await inventory.SendBagsAsync(connection, character, ct, Current);
			if (!Current()) return;
			await storage.SendAsync(connection, character, ct, Current);
			if (!Current()) return;
			if (changesCharm)
			{
				await inventory.RefreshAsync(connection, character, ct, Current);
			}
			return;
		}
		if (stacks != null && (object)inventory.Rule(request.Item) == null && (object)inventory.Rule(request.OtherItem) == null)
		{
			inventory.BuildBags(connection, character);
			try
			{
				byte[] requestIdentity = ItemMoveCn115.BuildRequest(request);
				string key3 = $"move:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				byte[] array2 = stacks.Move(character, request, key3, requestIdentity, body);
				if (array2 != null)
				{
					await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, array2, encrypt: true)), "CN115 committed stack movement", ct);
				}
				else
				{
					log.Write(ProtocolLogLevel.Warn, "ITEM", "Stack movement rejected; no inventory change", connection.ConnectionId);
				}
			}
			catch (Exception ex4) when (((ex4 is InvalidDataException || ex4 is OverflowException || ex4 is ArgumentException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "ITEM", "Stack movement rejected: " + ex4.Message, connection.ConnectionId);
			}
			await inventory.SendBagsAsync(connection, character, ct);
			return;
		}
		var equipmentSelection = Cn115TitleSync.CaptureSelection(connection);
		string? equipmentToken = connection.Session.Token;
		bool EquipmentCurrent() => !ct.IsCancellationRequested
			&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, equipmentSelection)
			&& connection.Session.State == SessionState.CharacterSelected
			&& ReferenceEquals(connection.LiveCn115KeyMaterial, keys)
			&& ReferenceEquals(connection.Session.Token, equipmentToken);
		void EnsureEquipmentSelection()
		{
			if (!EquipmentCurrent()) throw new InvalidDataException("Equipment movement selection changed");
		}
		if (!EquipmentCurrent()) return;
		bool changesWorn = request.Bag == 3 || request.OtherBag == 3;
		if (changesWorn && character.Level > options.SupportedTownMaximumLevel)
		{
			return;
		}
		if (changesWorn | changesCharm)
		{
			inventory.BuildRefresh(connection, character);
		}
		inventory.BuildBags(connection, character);
		long sequence = GameDispatcher.ObserveRequestSequence(connection, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		string operationKey = "equipment-move:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
			$"{instance}:{connection.ConnectionId}:{valueOrDefault}:{valueOrDefault2}:{equipmentSelection.Epoch}:{sequence}")));
		bool flag;
		try
		{
			flag = inventory.Move(character, request, operationKey, EnsureEquipmentSelection);
		}
		catch (Exception ex5) when (((ex5 is InvalidDataException || ex5 is ArgumentException || ex5 is OverflowException || ex5 is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", "Equipment movement rejected: " + ex5.Message, connection.ConnectionId);
			if (!EquipmentCurrent()) return;
			using var rejectedProjection = connection.GuardRequestProjection(keys, EquipmentCurrent);
			await inventory.SendBagsAsync(connection, character, ct, EquipmentCurrent);
			return;
		}
		if (!flag)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", $"Rejected move {request.Bag}/{request.Slot} to {request.OtherBag}/{request.OtherSlot}", connection.ConnectionId);
			return;
		}
		if (!EquipmentCurrent()) return;
		using var equipmentProjection = connection.GuardRequestProjection(keys, EquipmentCurrent);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, body, encrypt: true)), "CN115 committed item movement", ct);
		if (!EquipmentCurrent()) return;
		await inventory.SendBagsAsync(connection, character, ct, EquipmentCurrent);
		if (changesWorn | changesCharm)
		{
			if (!EquipmentCurrent()) return;
			await inventory.RefreshAsync(connection, character, ct, EquipmentCurrent);
		}
		log.Write(ProtocolLogLevel.Info, "ITEM", $"Saved move {request.Bag}/{request.Slot} to {request.OtherBag}/{request.OtherSlot}; fame={inventory.Fame(character)}", connection.ConnectionId);
	}
}
