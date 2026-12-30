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

public sealed class Cn115SkinSelectionHandler(ICharacterStore characters, Cn115Skins skins, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1565;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 101
			|| frame.Span[0] != Category || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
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
		long id = accountId.GetValueOrDefault();
		Cn115TitleSync.SelectionToken selection = Cn115TitleSync.CaptureSelection(connection);
		string? operationToken = connection.Session.Token;
		bool Current() => Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, id, selection)
			&& ReferenceEquals(connection.Session.Token, operationToken)
			&& ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);
		CharacterRecord characterRecord = characters.Find(valueOrDefault, id);
		if ((object)characterRecord == null || !Current())
		{
			return;
		}
		using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation);
		try
		{
			SkinStorageCn115.Selection request = skins.Select(characterRecord, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false), operation.Token, Current);
			if (!Current()) return;
			await skins.SendSelectionAsync(connection, request, cn115KeyMaterial, operation.Token, Current);
			log.Write(ProtocolLogLevel.Info, "SKINS", $"Saved selection character={id} category={request.Category}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested && !Current())
		{
			// A committed selection is restored on login; never project it to a new selection.
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "SKINS", "Selection not applied: " + ex.Message, connection.ConnectionId);
		}
	}
}
