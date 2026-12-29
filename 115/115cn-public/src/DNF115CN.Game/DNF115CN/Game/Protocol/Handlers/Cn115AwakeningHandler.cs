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

public sealed class Cn115AwakeningHandler(ICharacterStore characters, Cn115Skills skills, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2177;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21 || connection.Session.State != SessionState.CharacterSelected)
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
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		if (connection.SkillSlotsReadyCharacter != valueOrDefault2)
		{
			return;
		}
		ushort? skillSlotSequence = connection.SkillSlotSequence;
		if (!skillSlotSequence.HasValue)
		{
			return;
		}
		ushort valueOrDefault3 = skillSlotSequence.GetValueOrDefault();
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		ushort distance = (ushort)(num - valueOrDefault3);
		byte[] response;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            string replayKeyR141 = Cn110SkillReplayR141.Resolve(valueOrDefault, valueOrDefault2, OpCode, num, array);
            byte[]? durableR141 = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, replayKeyR141);
            if (durableR141 != null)
            {
                response = durableR141;
                character = characters.Find(valueOrDefault, valueOrDefault2) ?? character;
            }
            else if (distance >= 32768) return;
			else if (distance == 0)
			{
				if (connection.SkillSlotOperation != OpCode)
				{
					return;
				}
				byte[] skillSlotRequest = connection.SkillSlotRequest;
				if (skillSlotRequest == null || !((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)skillSlotRequest))
				{
					return;
				}
				byte[] skillSlotResponse = connection.SkillSlotResponse;
				if (skillSlotResponse == null)
				{
					return;
				}
				response = skillSlotResponse;
			}
			else
			{
                response = AwakeningCn115.Success();
                using (Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, replayKeyR141, (_, _) => response))
                    character = skills.Awaken(valueOrDefault, valueOrDefault2, AwakeningCn115.ParseTarget(array));
                Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, replayKeyR141, response);
				connection.SkillSlotSequence = num;
				connection.SkillSlotOperation = OpCode;
				connection.SkillSlotRequest = array;
				connection.SkillSlotResponse = response;
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException || ex is InvalidOperationException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "AWAKENING", "Awakening not applied: " + ex.Message, connection.ConnectionId);
			return;
		}
		byte[][] refresh = inventory.BuildRefresh(connection, character);
		await connection.Sink.SendAsync(refresh[0], "CN115 awakened character identity", ct);
		await skills.SendAsync(connection, character, "CN115 awakened skill pages and SP", ct);
		await connection.Sink.SendAsync(refresh[1], "CN115 awakened character skill stats", ct);
		if (refresh.Length == 3)
		{
			await connection.Sink.SendAsync(refresh[2], "CN115 restore scene state after awakening refresh", ct);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 awakening success", ct);
		log.Write(ProtocolLogLevel.Info, "AWAKENING", $"Saved awakening job={character.Job} growth={character.Growth} stage={character.Awakening} replay={distance == 0}", connection.ConnectionId);
	}
}
