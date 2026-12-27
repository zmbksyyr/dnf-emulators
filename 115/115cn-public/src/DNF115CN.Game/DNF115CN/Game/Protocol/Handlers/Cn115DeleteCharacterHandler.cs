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
		var stamp = connection.Session.ReadIdentity();
		long? accountId = stamp.Account;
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
            byte[] requestBody = Cn115PacketCipher.Transform(cn115KeyMaterial, 6, frame.Span.Slice(13), encrypt: false);
            CharacterDeleteCn115.Request request = CharacterDeleteCn115.Parse(requestBody);
			num = request.Slot;
			Cn115NameCheckHandler.DecodeName(request.Name);
			ushort item = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string operationKey = Cn110CharacterLifecycleReplayR143.Resolve(valueOrDefault, 0, "character-delete", item, requestBody);
            var replay = Cn110CharacterLifecycleReplayR143.ReplayDelete(valueOrDefault, operationKey, requestBody);
            if (replay != null)
                result = new CharacterDeletionResult(replay.CharacterId, replay.Remaining);
			else if (connection.Session.State == SessionState.RosterReady && connection.Session.ReadIdentity() == stamp && !connection.Session.SelectedCharacterId.HasValue && !connection.ReturnRosterPending && num < bootstrap.CapacityFor(valueOrDefault))
			{
				var target = bootstrap.VisibleCharacter(connection, valueOrDefault, num);
                if (target != null && target.NameBytes.AsSpan().SequenceEqual(request.Name) && connection.Session.ReadIdentity() == stamp)
                {
                    if (store is SqliteCharacterStore database)
                    {
                        using (Cn110CharacterLifecycleReplayR143.BeginDelete(valueOrDefault, target.Id, operationKey, requestBody))
                            result = database.Delete(valueOrDefault, request.Name, target.Id, num);
                    }
                    else result = store.Delete(valueOrDefault, request.Name);
                }
			}
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is InvalidDataException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "DELETE", "Malformed character deletion request", connection.ConnectionId);
		}
		catch (Exception ex2) when ((ex2 is DbException || ex2 is InvalidOperationException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Error, "DELETE", "Character deletion transaction failed; no success reply", connection.ConnectionId);
		}
        // A roster request must not leak its result into a later account/selection generation.
        if (connection.Session.ReadIdentity() != stamp) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 6, Cn115PacketCipher.Transform(cn115KeyMaterial, 6, CharacterDeleteCn115.Reply(num, (object)result != null), encrypt: true)), "CN115 character deletion result", ct);
		if (result != null && connection.Session.ReadIdentity() == stamp)
		{
			connection.CheckedCharacterName = null;
			await bootstrap.SendRosterAsync(connection, ct, result.Remaining);
			log.Write(ProtocolLogLevel.Info, "DELETE", $"Deleted character id={result.CharacterId}; remaining={result.Remaining.Count}", connection.ConnectionId);
		}
	}
}
