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

public sealed class Cn115UpgradeTicketHandler(ICharacterStore characters, Cn115UpgradeTickets service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 80;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < 37 || (frame.Length - 13) % 4 != 0)
			return Task.CompletedTask;
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		return HandleSelectedAsync(connection, sequence, ct, (character, key, keys, ensureCurrent) =>
		{
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			return service.Use(character, key, identity, ensureCurrent);
		});
	}

	private async Task HandleSelectedAsync(GameConnectionState connection, ushort sequence, CancellationToken requestCancellation,
		Func<CharacterRecord, string, byte[], Action, InventoryUseResult> use)
	{
		if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account
			|| connection.Session.SelectedCharacterId is not long selected || connection.LiveCn115KeyMaterial is not { Length: 334 } keys)
			return;
		var selection = Cn115TitleSync.CaptureSelection(connection);
		string? token = connection.Session.Token;
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, selection.Cancellation, connection.Disconnected);
		CancellationToken ct = linked.Token;
		bool Current() => !ct.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected
			&& ReferenceEquals(connection.LiveCn115KeyMaterial, keys) && ReferenceEquals(connection.Session.Token, token)
			&& Cn115TitleSync.IsCurrentSelection(connection, account, selected, selection);
		void EnsureTownSelection()
		{
			if (!Current()) throw new OperationCanceledException("Upgrade ticket selection changed", ct);
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				throw new InvalidDataException("Upgrade ticket requires town");
		}

		if (!Current()) return;
		CharacterRecord? character = characters.Find(account, selected);
		if (character == null || !Current()) return;
		try
		{
			InventoryUseResult? committed = null;
			byte[] response;
			try
			{
				EnsureTownSelection();
				committed = use(character, $"ticket:{instance}:{connection.ConnectionId}:{sequence}", keys, EnsureTownSelection);
				response = committed.Response;
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
			{
				if (!Current()) return;
				log.Write(ProtocolLogLevel.Warn, "ENHANCE", "Upgrade ticket rejected: " + ex.Message, connection.ConnectionId);
				response = UpgradeTicketCn115.Failure(options.UpgradeTicketFailureCode);
			}

			if (committed != null)
			{
				log.Write(ProtocolLogLevel.Info, "ENHANCE", $"Upgrade ticket committed replay={committed.Replayed} sourceSlot={BinaryPrimitives.ReadInt16LittleEndian(response.AsSpan(2))} remaining={BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(4))} method={response[10]} old={response[11]} result={response[12]} new={response[13]}", connection.ConnectionId);
				if (response[12] == 3)
					log.Write(ProtocolLogLevel.Info, "LOCAL-RULE", "Nonofficial destruction compensation formula; an attached ordinary fusion stone returns as its original complete instance.", connection.ConnectionId);
			}
			if (!Current()) return;
			using var projection = connection.GuardRequestProjection(keys, Current);
			if (!await ((IGuardedPacketSink)connection.Sink).SendGuardedAsync(
				GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)),
				"CN115 upgrade ticket result", Current, ct).ConfigureAwait(false) || !Current()) return;
			// A rejection only needs its ACK. A receipt replay must not run repair writers.
			if (committed == null) return;
			if (committed.Replayed)
			{
				await inventory.SendBagsReadOnlyAsync(connection, character, ct, Current).ConfigureAwait(false);
				return; // Equipment refresh can initialize creature state even without ancillary sends.
			}
			await inventory.SendBagsAsync(connection, character, ct, Current).ConfigureAwait(false);
			if (Current())
				await inventory.RefreshAsync(connection, character, ct, Current).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!Current())
		{
			// The old request no longer owns this connection; an already committed receipt is retained.
		}
	}
}
