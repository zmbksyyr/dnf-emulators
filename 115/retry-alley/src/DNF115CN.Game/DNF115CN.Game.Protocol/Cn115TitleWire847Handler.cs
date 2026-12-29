#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current-client Title Book action (1,847).
/// C2S: u32 item id, u32 marker=16, u8 action. Current direct sender traces use
/// action 0 for animation selection; the sibling UI path uses action 1 for release.
/// S2C cat=1 847 consumes a u32-sized record followed by a u32 total count.
/// </summary>
public sealed class Cn115TitleWire847Handler(
	Cn115TitleBook book,
	Cn115TitleBookStore store,
	ICharacterStore characters,
	SqliteInventoryStore inventory,
	IProtocolLog log) : IGameMessageHandler
{
	public const ushort OpCode847 = 847;
	public const byte RequestCategory = 1;
	public const int BodyLength = 9;
	public const int BodyLengthPadded = 16;
	public const uint ActionMarker = 16;

	public byte Category => RequestCategory;
	public ushort OpCode => OpCode847;

	public readonly record struct Request(uint ItemId, uint Marker, byte Action);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != BodyLength && body.Length != BodyLengthPadded)
		{
			throw new InvalidDataException($"C2S 847 body is {body.Length}B; expected 9B or zero-padded 16B");
		}
		for (int i = BodyLength; i < body.Length; i++)
		{
			if (body[i] != 0)
			{
				throw new InvalidDataException($"C2S 847 padding is non-zero at offset {i}");
			}
		}

		uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body[..4]);
		uint marker = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4, 4));
		byte action = body[8];
		if (itemId == 0 || itemId > int.MaxValue)
		{
			throw new InvalidDataException($"C2S 847 item id {itemId} is outside the supported range");
		}
		if (marker != ActionMarker)
		{
			throw new InvalidDataException($"C2S 847 marker {marker} does not match current marker {ActionMarker}");
		}
		if (action > 1)
		{
			throw new InvalidDataException($"C2S 847 action {action} is not a boolean");
		}
		return new Request(itemId, marker, action);
	}

	/// <summary>
	/// Current cat=1 S2C 847 receiver reads a length-prefixed byte record, then one u32.
	/// [SERVER_POLICY]: the record carries item id, marker and success; the trailing
	/// u32 is the persistent title-book-owned count.
	/// </summary>
	public static byte[] BuildReply(uint itemId, uint marker, bool succeeded, uint ownedCount)
	{
		byte[] body = new byte[4 + BodyLength + 4];
		BinaryPrimitives.WriteUInt32LittleEndian(body, BodyLength);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4, 4), itemId);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8, 4), marker);
		body[12] = succeeded ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13, 4), ownedCount);
		return body;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Disconnected.IsCancellationRequested
			|| connection.Session.State < SessionState.CharacterSelected
			|| connection.Session.AccountId is not long accountId
			|| connection.Session.SelectedCharacterId is not long characterId)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", "request dropped: no selected character", connection.ConnectionId);
			return;
		}
		if (characters.Find(accountId, characterId) is null)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"character={characterId} is not owned by account={accountId}", connection.ConnectionId);
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 })
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", "request dropped: missing CN115 session key", connection.ConnectionId);
			return;
		}

		Cn115TitleOperationSelection operation = Cn115TitleOperationSelection.Capture(connection, accountId, characterId);
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode847, frame.Span);
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"body could not be opened: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}

		Request request;
		try
		{
			request = Parse(body);
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", ex.Message, connection.ConnectionId);
			return;
		}

		bool succeeded = false;
		string disposition;
		try
		{
			operation.EnsureCurrent(ct);
			TitleInventorySnapshot snapshot = inventory.ReadTitleInventorySnapshot(accountId, characterId);
			int itemId = checked((int)request.ItemId);
			if (request.Action == 0)
			{
				long? source = null;
				if (!store.Owns(characterId, itemId))
				{
					InventoryItemRecord? bagItem = snapshot.Items.FirstOrDefault(
						row => row.Item == request.ItemId && row.Address.Space == Cn115TitleSlots.BagSpace);
					if (bagItem is null)
					{
						disposition = "animation-rejected:not-owned-in-title-book-or-current-inventory";
						goto SendReply;
					}
					source = ((long)bagItem.Address.Space << 16) | (uint)(bagItem.Address.Slot & 0xFFFF);
				}

				operation.EnsureCurrent(ct);
			TitleBookOutcome selected = book.SelectAnimation(accountId, characterId, itemId, source);
			succeeded = selected.Status == TitleBookStatus.Applied;
			disposition = succeeded ? "animation-selected" : "animation-rejected:" + (selected.Reason ?? selected.Status.ToString());
			}
			else
			{
				TitleBookViewCn115 view = book.Book(characterId);
				TitleSlotCn115? displayed = view.Slots.FirstOrDefault(slot => slot.ItemId == itemId);
				if (displayed is not null)
				{
					operation.EnsureCurrent(ct);
					TitleBookOutcome removed = book.Remove(accountId, characterId, displayed.Slot);
					succeeded = removed.Status == TitleBookStatus.Cleared && removed.Reason is null;
					disposition = succeeded ? "display-slot-released" : "release-rejected:" + (removed.Reason ?? removed.Status.ToString());
				}
				else if (store.EquippedAtTitleSlot(characterId, itemId))
				{
					operation.EnsureCurrent(ct);
					TitleRelocationCn115 moved = book.ReturnEquippedToBag(accountId, characterId, itemId, connection.ConnectionId);
					TitleInventorySnapshot after = inventory.ReadTitleInventorySnapshot(accountId, characterId);
					succeeded = moved.Moved && after.Items.Any(row => row.Item == request.ItemId && row.Address.Slot == moved.Slot);
					disposition = succeeded ? "equipped-title-returned-to-bag" : "release-rejected:" + (moved.Reason ?? "snapshot-mismatch");
				}
				else
				{
					disposition = "release-rejected:item-not-displayed-or-equipped";
				}
			}
		}
		catch (OperationCanceledException) when (!operation.IsCurrent())
		{
			log.Write(ProtocolLogLevel.Info, "TITLE847", $"character={characterId} request stopped: stale selection", connection.ConnectionId);
			return;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			disposition = $"rejected:{ex.GetType().Name}";
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"character={characterId} item={request.ItemId} action={request.Action} failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}

	SendReply:
		uint ownedCount;
		try
		{
			ownedCount = checked((uint)store.Owned(characterId).Count);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"character={characterId} count read failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		operation.EnsureCurrent(ct);
		byte[] replyBody = BuildReply(request.ItemId, request.Marker, succeeded, ownedCount);
		byte[] packet;
		try
		{
			packet = GamePacketCn115.Seal(Category, OpCode847,
				Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, OpCode847, replyBody, encrypt: true));
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"reply could not be sealed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected);
		budget.CancelAfter(TimeSpan.FromSeconds(2));
		try
		{
			await operation.SendAsync(packet, $"CN115 title action C{OpCode847}", budget.Token).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "TITLE847",
				$"character={characterId} item={request.ItemId} marker={request.Marker} action={request.Action} committed={(succeeded ? 1 : 0)} owned={ownedCount} sent=1 bytes={replyBody.Length} hex={Convert.ToHexString(replyBody)} disposition={disposition}",
				connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!operation.IsCurrent())
		{
			log.Write(ProtocolLogLevel.Info, "TITLE847", $"character={characterId} committed={(succeeded ? 1 : 0)} reply=stopped reason=stale-selection", connection.ConnectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !budget.IsCancellationRequested)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE847", $"character={characterId} committed={(succeeded ? 1 : 0)} reply failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}
}
