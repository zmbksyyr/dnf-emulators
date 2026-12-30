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

	public Cn115PartyInvitations? Invitations { get; set; }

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
		var r44Identity = connection.Session.ReadIdentity();
        if (r44Identity.Account != character.AccountId || r44Identity.Character != character.Id ||
            !connection.Session.Owns(r44Identity)) return;
		ItemMoveCn115.Request request;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if(array.Length>=14 && (array[0] != 0 || array[11] != 0))
                log.Write(ProtocolLogLevel.Info,"ITEM-ROUTE",$"C19 source={array[0]} destination={array[11]}",connection.ConnectionId);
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
				ushort shieldSequenceR321 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key = Cn110NativeUtilityWireReplayR321.ShieldMove(valueOrDefault, valueOrDefault2, shieldSequenceR321, request);
                if (!connection.Session.Owns(r44Identity)) return;
				body = knightShields.Move(character, key, request, body).Response;
			}
			catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException || ex2 is SqliteException) ? true : false)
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
			try
			{
				inventory.BuildBags(connection, character);
				Cn115Storage.Bodies(storage.Read(valueOrDefault, valueOrDefault2));
				if (changesCharm)
				{
					inventory.BuildRefresh(connection, character);
				}
				ushort storageSequenceR321 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key2 = Cn110NativeUtilityWireReplayR321.StorageMove(valueOrDefault, valueOrDefault2, storageSequenceR321, request);
                if (!connection.Session.Owns(r44Identity)) return;
				StorageReceipt storageReceipt = storage.Move(character, request, key2, ItemMoveCn115.BuildRequest(request), body);
                if (!connection.Session.Owns(r44Identity)) return;
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, storageReceipt.Response, encrypt: true)), "CN115 committed storage movement", ct);
			}
			catch (Exception ex3) when ((ex3 is InvalidDataException || ex3 is OverflowException || ex3 is ArgumentException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "STORAGE", "Storage move rejected: " + ex3.Message, connection.ConnectionId);
			}
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
            if (!connection.Session.Owns(r44Identity)) return;
			await storage.SendAsync(connection, character, ct);
			if (changesCharm)
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
			return;
		}
		// Cross-bag moves can change both containers and equipment projections.
		Task RefreshMovedBagsAsync() =>
			request.Bag == request.OtherBag && request.Bag is 0 or 7
				? inventory.SendSpacesSnapshotAsync(connection, character, [request.Bag], ct)
				: inventory.SendBagsAsync(connection, character, ct);

		if (stacks != null && (object)inventory.Rule(request.Item) == null && (object)inventory.Rule(request.OtherItem) == null)
		{
			inventory.BuildBags(connection, character);
			try
			{
				byte[] requestIdentity = ItemMoveCn115.BuildRequest(request);
				// A partial top-up can still match both slots after it commits. Keep its
				// receipt across reconnects, but allow sequence reuse after expiry or a body change.
				string key3 = Cn110EconomicWireReplayR130.Resolve(valueOrDefault, valueOrDefault2, "stack-move",
					BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), requestIdentity);
                if (!connection.Session.Owns(r44Identity)) return;
				byte[] array2 = stacks.Move(character, request, key3, requestIdentity, body);
				if (array2 != null)
				{
                    if (!connection.Session.Owns(r44Identity)) return;
					await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, array2, encrypt: true)), "CN115 committed stack movement", ct);
				}
				else
				{
					log.Write(ProtocolLogLevel.Warn, "ITEM", "Stack movement rejected; no inventory change", connection.ConnectionId);
				}
			}
			catch (Exception ex4) when ((ex4 is InvalidDataException || ex4 is OverflowException || ex4 is ArgumentException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "ITEM", "Stack movement rejected: " + ex4.Message, connection.ConnectionId);
			}
            if (!connection.Session.Owns(r44Identity)) return;
			await RefreshMovedBagsAsync();
			return;
		}
		bool changesWorn = request.Bag == 3 || request.OtherBag == 3 || (request.Bag == 47 && request.Slot >= 200) || (request.OtherBag == 47 && request.OtherSlot >= 200);
		if (changesWorn && character.Level > options.SupportedTownMaximumLevel)
		{
			return;
		}
        // The client has already received a complete inventory. For normal equipment slots
        // the transaction validates the live rows; pre-move wire snapshots are never sent.
        var selection = connection.Session.ReadIdentity();
        if (!inventory.IsOrdinaryEquipmentMove(request) || connection.FullInventorySent != selection
            || selection.Account != character.AccountId || selection.Character != character.Id || !connection.Session.Owns(selection)
            || Cn115WeiyangCraftViews.Delivered(connection, character) == null)
        {
            if (changesWorn || changesCharm)
                inventory.BuildRefresh(connection, character);
            inventory.BuildBags(connection, character);
        }
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        string operationKey = Cn110CreatureWireReplayR137.IsCreatureEquipmentMove(request)
            ? Cn110CreatureWireReplayR137.MoveKey(valueOrDefault, valueOrDefault2, sequence, request)
            : Cn110AppearanceWireReplayR138.IsAppearanceMove(request)
                ? Cn110AppearanceWireReplayR138.MoveKey(valueOrDefault, valueOrDefault2, sequence, request)
                : Cn110EquipmentConfigWireReplayR142.IsTitleMove(request)
                    ? Cn110EquipmentConfigWireReplayR142.TitleMoveKey(valueOrDefault, valueOrDefault2, sequence, request)
                    : $"equipment-move:{instance}:{connection.ConnectionId}:{sequence}";
        byte[]? committed;
		try
		{
            if (!connection.Session.Owns(r44Identity)) return;
			committed = inventory.MoveWithResponse(character, request, operationKey);
		}
		catch (Exception ex5) when ((ex5 is InvalidDataException || ex5 is ArgumentException || ex5 is OverflowException || ex5 is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", $"Rejected move {request.Bag}/{request.Slot} to {request.OtherBag}/{request.OtherSlot} seq={sequence} item={request.Item} other={request.OtherItem}: {ex5.Message}", connection.ConnectionId);
			await RefreshMovedBagsAsync();
            if (changesWorn) await inventory.RefreshAsync(connection, character, ct);
			return;
		}
		if (committed == null && await Cn110AppearanceMovement.RejectLockedAsync(connection, character, request, inventory, ct)) return;
        if (committed == null)
        {
            log.Write(ProtocolLogLevel.Warn, "ITEM", $"Rejected move {request.Bag}/{request.Slot} to {request.OtherBag}/{request.OtherSlot} seq={sequence} item={request.Item} other={request.OtherItem}", connection.ConnectionId);
            if (changesWorn)
            {
                await RefreshMovedBagsAsync();
                await inventory.RefreshAsync(connection, character, ct);
            }
            return;
		}
        if (!connection.Session.Owns(r44Identity)) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 19, Cn115PacketCipher.Transform(keys, 19, committed, encrypt: true)), "CN115 committed item movement", ct);
        if (!changesWorn || !await inventory.TryRefreshOrdinaryMoveAsync(connection, character, committed, ct))
        {
            await RefreshMovedBagsAsync();
            if (changesWorn || changesCharm)
                await inventory.RefreshAsync(connection, character, ct);
        }
		if (changesWorn && connection.Session.Owns(r44Identity) &&
			(request.Bag == 3 && request.Slot is >= 14 and <= 18 || request.OtherBag == 3 && request.OtherSlot is >= 14 and <= 18))
			await inventory.Armory.SendAsync(connection, character, ct);
		log.Write(ProtocolLogLevel.Info, "ITEM", $"Saved move {request.Bag}/{request.Slot} to {request.OtherBag}/{request.OtherSlot} seq={sequence} committed={committed[1]}/{BinaryPrimitives.ReadInt16LittleEndian(committed.AsSpan(2))}->{committed[8]}/{BinaryPrimitives.ReadInt16LittleEndian(committed.AsSpan(9))}", connection.ConnectionId);
	}
}
