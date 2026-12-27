using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DisguiseHandler(ushort opcode, ICharacterStore characters, Cn115Disguises disguises, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null)
		{
			return;
		}
		try
		{
			bool flag;
			if (opcode == 211)
			{
				if (frame.Length != 29)
				{
					return;
				}
				byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
                var disguise = Cn110AccountItemRules.ParseDisguise(identity);
                flag = disguises.Activate(c, characterRecord, disguise) ||
                    disguises.AccountItems?.ActivateToy(c, characterRecord, disguise, identity,
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))) == true;
			}
			else
			{
				if (opcode != 212 || (frame.Length != 13 && (frame.Length != 29 || ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false).AsSpan()).IndexOfAnyExcept((byte)0) >= 0)))
				{
					return;
				}
				flag = disguises.Clear(c, characterRecord);
			}
			if (flag)
			{
				await disguises.SendAsync(c, characterRecord, ct);
			}
			else
			{
				log.Write(ProtocolLogLevel.Warn, "DISGUISE", "No matching committed, unexpired potion use", c.ConnectionId);
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "DISGUISE", ex.Message, c.ConnectionId);
		}
	}
}
