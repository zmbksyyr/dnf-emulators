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

public sealed class Cn115CubeContractHandler(ICharacterStore characters, Cn115CubeContract service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 527;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29
            || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != OpCode
            || BinaryPrimitives.ReadInt32LittleEndian(frame.Span.Slice(3, 4)) != frame.Length)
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
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
        Cn115TitleSync.SelectionToken selectionToken = Cn115TitleSync.CaptureSelection(connection);
        using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, selectionToken.Cancellation);
        ct = selectedRequest.Token;
        string? sessionToken = connection.Session.Token;
        bool IsSelected() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(connection, account, id, selectionToken)
            && ReferenceEquals(connection.Session.Token, sessionToken)
            && ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);
        void EnsureSelected()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsSelected()) throw new OperationCanceledException("Cube contract selection changed", ct);
        }
        EnsureSelected();
		bool changed = false;
		CubeContractCn115.Request accepted = null;
		byte[] array;
		try
		{
			CubeContractCn115.Request request = CubeContractCn115.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			QuestAdventureState questAdventure = connection.QuestAdventure;
			if ((questAdventure != null && (!questAdventure.Loaded || questAdventure.Settled)) ? true : false)
			{
				throw new InvalidDataException("Cube selection outside a ready scene");
			}
			byte b = service.Current(account, id);
			InventoryUseResult inventoryUseResult = service.Select(character, request, questAdventure?.RunId ?? "", $"cube:{instance}:{connection.ConnectionId}:{value}", EnsureSelected);
			array = inventoryUseResult?.Response ?? CubeContractCn115.Failure(options.CubeContractFailureCode);
			changed = (object)inventoryUseResult != null && !inventoryUseResult.Replayed && b != request.Selection;
			if ((object)inventoryUseResult != null)
			{
				accepted = request;
			}
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "CUBE-CONTRACT", "Selection not applied: " + ex.Message, connection.ConnectionId);
			array = CubeContractCn115.Failure(options.CubeContractFailureCode);
		}
        EnsureSelected();
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 cube contract selection result", ct);
        if (!IsSelected()) return;
		if ((object)accepted != null)
		{
			service.Acknowledged(connection, id, accepted.Selection);
			await service.SendSnapshotAsync(connection, account, id, ct);
		}
		if (changed && connection.QuestAdventure == null)
		{
			await inventory.RefreshAsync(connection, character, ct, IsSelected);
		}
	}
}
