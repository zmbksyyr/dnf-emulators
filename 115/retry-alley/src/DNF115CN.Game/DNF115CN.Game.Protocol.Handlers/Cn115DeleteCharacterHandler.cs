using System;
using System.Buffers.Binary;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DeleteCharacterHandler(ICharacterDeletionStore store, Cn115BootstrapFlow bootstrap, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 6;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterDeletionResult result = null;
		ushort num = 0;
		try
		{
			if (frame.Length < 21)
			{
				throw new InvalidDataException("Truncated deletion request");
			}
			CharacterDeleteCn115.Request request = CharacterDeleteCn115.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, 6, frame.Span.Slice(13), encrypt: false));
			num = request.Slot;
			Cn115NameCheckHandler.DecodeName(request.Name);
			ushort item = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			if (connection.Session.State == SessionState.RosterReady && !connection.Session.SelectedCharacterId.HasValue && !connection.ReturnRosterPending && num < bootstrap.CapacityFor(valueOrDefault) && !connection.CharacterDeletionRequests.Contains(item))
			{
				result = store.Delete(valueOrDefault, request.Slot, request.Name);
				if ((object)result != null)
				{
					connection.CharacterDeletionRequests.Add(item);
				}
			}
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "DELETE", "Malformed character deletion request", connection.ConnectionId);
		}
		catch (Exception ex2) when (((ex2 is DbException || ex2 is InvalidOperationException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Error, "DELETE", "Character deletion transaction failed; no success reply", connection.ConnectionId);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 6, Cn115PacketCipher.Transform(cn115KeyMaterial, 6, CharacterDeleteCn115.Reply(num, (object)result != null), encrypt: true)), "CN115 character deletion result", ct);
		if ((object)result != null)
		{
			connection.CheckedCharacterName = null;
			await bootstrap.SendRosterAsync(connection, ct, result.Remaining);
			log.Write(ProtocolLogLevel.Info, "DELETE", $"Deleted character id={result.CharacterId}; remaining={result.Remaining.Count}", connection.ConnectionId);
		}
	}
}
