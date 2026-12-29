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

public sealed class Cn115ForgingHandler(ICharacterStore characters, Cn115Forging service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 430;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		var selection = Cn115TitleSync.CaptureSelection(connection);
		var sessionToken = connection.Session.Token;
		byte[]? keys = connection.LiveCn115KeyMaterial;
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long id
			|| keys?.Length != 334 || frame.Length < 29 || (frame.Length - 13) % 4 != 0)
			return;

		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		CancellationToken requestCt = lifetime.Token;
		bool Current() => !requestCt.IsCancellationRequested
			&& connection.Session.State == SessionState.CharacterSelected
			&& ReferenceEquals(connection.Session.Token, sessionToken)
			&& ReferenceEquals(connection.LiveCn115KeyMaterial, keys)
			&& Cn115TitleSync.IsCurrentSelection(connection, account, id, selection);
		void EnsureOperation()
		{
			requestCt.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Forging request identity changed", requestCt);
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				throw new InvalidDataException("Forging requires town");
		}

		if (!Current() || characters.Find(account, id) is not CharacterRecord character) return;
		byte[] response;
		bool rejected = false;
		bool replayed = false;
		try
		{
			EnsureOperation();
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult result = service.Use(character, $"forging:{instance}:{connection.ConnectionId}:{sequence}", identity, EnsureOperation);
			response = result.Response;
			replayed = result.Replayed;
			log.Write(ProtocolLogLevel.Info, "FORGING", $"Committed replay={result.Replayed} old={response[7]} new={response[9]} result={response[8]}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
		{
			return;
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "FORGING", "Not consumed: " + ex.Message, connection.ConnectionId);
			response = ForgingCn115.Failure(options.ForgingFailureCode);
			rejected = true;
		}

		try
		{
			await PublishResultAsync(connection, character, keys, response, rejected, replayed, Current, requestCt).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
		{
			// Selection or connection was superseded; a committed result remains replayable.
		}
	}

	private async Task PublishResultAsync(GameConnectionState connection, CharacterRecord character,
		byte[] keys, byte[] response, bool rejected, bool replayed, Func<bool> Current, CancellationToken requestCt)
	{
		if (!Current()) return;
		using var projection = connection.GuardRequestProjection(keys, Current);
		byte[] packet = GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true));
		if (connection.Sink is not IGuardedPacketSink guarded
			|| !await guarded.SendGuardedAsync(packet, "CN115 forging result", Current, requestCt).ConfigureAwait(false)) return;
		if (!Current()) return;
		if (rejected)
		{
			try
			{
				await inventory.SendBagsReadOnlyAsync(connection, character, requestCt, Current).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
			{
				log.Write(ProtocolLogLevel.Warn, "FORGING", "Read-only rejection snapshot unavailable: " + ex.Message, connection.ConnectionId);
			}
			return;
		}
		// A replay returns the saved result without running inventory normalization again.
		if (replayed)
			await inventory.SendBagsReadOnlyAsync(connection, character, requestCt, Current).ConfigureAwait(false);
		else
			await inventory.SendBagsAsync(connection, character, requestCt, Current).ConfigureAwait(false);
		await inventory.RefreshAsync(connection, character, requestCt, Current, includeAncillary: !replayed).ConfigureAwait(false);
	}
}
