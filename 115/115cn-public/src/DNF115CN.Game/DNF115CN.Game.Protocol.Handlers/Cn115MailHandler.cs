using System;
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
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, opcode, frame.Span.Slice(13), encrypt: false);
			if (opcode == 96)
			{
				if (array.Length != 16 || ((ReadOnlySpan<byte>)array.AsSpan()).IndexOfAnyExcept((byte)0) >= 0)
				{
					return;
				}
				await Send(0, 97, mail.BuildList(account, id));
				await Send(1, 96, SystemMailCn115.Open());
				return;
			}
			long[] ids = SystemMailCn115.ReadClaim(array);
			if (!mail.Claim(account, id, ids))
			{
				log.Write(ProtocolLogLevel.Warn, "MAIL", "Claim rejected: ownership, expiry or capacity", connection.ConnectionId);
				HashSet<long> hashSet = (from m in mail.List(account, id)
					where m.Status != 2 && (m.Status == 1 || m.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
					select m.Id).ToHashSet();
				await Send(1, 95, SystemMailCn115.Failure((ushort)(ids.All(hashSet.Contains) ? 4 : 21)));
				await Send(0, 97, mail.BuildList(account, id));
				return;
			}
			await inventory.SendBagsAsync(connection, characterRecord, ct);
			await Send(1, 95, SystemMailCn115.Claim(ids));
			await Send(0, 98, SystemMailCn115.Remove(ids));
			log.Write(ProtocolLogLevel.Info, "MAIL", $"Claimed character={id} count={ids.Length}", connection.ConnectionId);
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
			return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)), "CN115 mail", ct);
		}
	}
}
