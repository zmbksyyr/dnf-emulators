using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MailHandler(ushort opcode, Cn115Mail mail, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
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
		CharacterRecord characterRecord = characters.Find(account, id);
		if ((object)characterRecord == null || frame.Length < 21)
		{
			return;
		}
        var r44Identity = connection.Session.ReadIdentity();
        if (r44Identity.Account != account || r44Identity.Character != id ||
            !connection.Session.Owns(r44Identity)) return;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 96)
			{
				if (array.Length != 16 || array[0] > 1)
				{
					return;
				}
				byte mailbox = array[0];
                if (mailbox == 0)
                    await Send(0, 97, mail.BuildList(account, id));
                else
                    // v83 has only character mail. N2337 carries a byte count and two ushort fields.
                    await Send(0, 2337, new byte[5]);
                await Send(1, 96, SystemMailCn115.Open(mailbox));
				return;
			}
			long[] ids = SystemMailCn115.ReadClaim(array);
            ushort sequenceR1220 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));
            string operationR1220 = Cn110EconomicWireReplayR130.Resolve(account, id,
                "native-mail-claim", sequenceR1220, array);
            long nowR1220 = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Cn110NativeMailReplayStateR1220 replayR1220 = mail.PrepareNativeReplayR1220(
                operationR1220, account, id, ids, array, nowR1220);
            if (!replayR1220.Accepted)
            {
                log.Write(ProtocolLogLevel.Warn, "MAIL", replayR1220.Notice, connection.ConnectionId);
                await Send(1, 95, SystemMailCn115.Failure(21));
                await Send(0, 97, mail.BuildList(account, id));
                return;
            }
            if (!replayR1220.Committed)
            {
                if (!connection.Session.Owns(r44Identity))
                {
                    mail.ReleaseNativeReplayR1220(operationR1220, account, id);
                    return;
                }
                try
                {
                    if (mail.Claim(account, id, ids))
                    {
                        mail.CompleteNativeReplayR1220(operationR1220, account, id, nowR1220);
                    }
                    replayR1220 = mail.PrepareNativeReplayR1220(
                        operationR1220, account, id, ids, array, nowR1220);
                }
                catch
                {
                    mail.ReleaseNativeReplayR1220(operationR1220, account, id);
                    throw;
                }
                if (!replayR1220.Committed)
                {
                    mail.ReleaseNativeReplayR1220(operationR1220, account, id);
                    log.Write(ProtocolLogLevel.Warn, "MAIL", "Claim rejected: ownership, expiry or capacity", connection.ConnectionId);
                    HashSet<long> hashSet = (from m in mail.List(account, id)
                        where m.Status != 2 && (m.Status == 1 || m.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                        select m.Id).ToHashSet();
                    await Send(1, 95, SystemMailCn115.Failure((ushort)(ids.All(hashSet.Contains) ? 4 : 21)));
                    await Send(0, 97, mail.BuildList(account, id));
                    return;
                }
            }
            int stageR1220 = replayR1220.Stage;
            if (!connection.Session.Owns(r44Identity)) return;
            if (stageR1220 < 1)
            {
                await inventory.SendBagsAsync(connection, characterRecord, ct);
                if (!connection.Session.Owns(r44Identity)) return;
                stageR1220 = mail.AdvanceNativeReplayR1220(operationR1220, account, id, 1, nowR1220);
            }
            if (stageR1220 < 2)
            {
                await Send(1, 95, SystemMailCn115.Claim(ids));
                if (!connection.Session.Owns(r44Identity)) return;
                stageR1220 = mail.AdvanceNativeReplayR1220(operationR1220, account, id, 2, nowR1220);
            }
            if (stageR1220 < 3)
            {
                await Send(0, 98, SystemMailCn115.Remove(ids));
                if (!connection.Session.Owns(r44Identity)) return;
                stageR1220 = mail.AdvanceNativeReplayR1220(operationR1220, account, id, 3, nowR1220);
            }
            if (stageR1220 < 4 && connection.Session.Owns(r44Identity))
            {
                await mail.RefreshAlarmAsync(connection, ct);
                if (!connection.Session.Owns(r44Identity)) return;
                mail.AdvanceNativeReplayR1220(operationR1220, account, id, 4, nowR1220);
            }
            log.Write(ProtocolLogLevel.Info, "MAIL", $"Claimed/replayed character={id} count={ids.Length}", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "MAIL", ex.Message, connection.ConnectionId);
			if (opcode == 95)
			{
				await Send(1, 95, SystemMailCn115.Failure(19));
			}
		}
		Task Send(byte category, ushort op, byte[] body)
		{
            if (!connection.Session.Owns(r44Identity)) return Task.CompletedTask;
			return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)), "CN115 mail", ct);
		}
	}
}
