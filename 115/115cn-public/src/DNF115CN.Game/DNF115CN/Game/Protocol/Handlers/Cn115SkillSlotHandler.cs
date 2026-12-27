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

public sealed class Cn115SkillSlotHandler(ICharacterStore characters, Cn115SkillSlots slots, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 28;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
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
		long valueOrDefault2 = accountId.GetValueOrDefault();
		if (connection.SkillSlotsReadyCharacter != valueOrDefault2)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || characterRecord.Level > options.SupportedTownMaximumLevel)
		{
			return;
		}
		ushort? skillSlotSequence = connection.SkillSlotSequence;
		if (!skillSlotSequence.HasValue)
		{
			return;
		}
		ushort valueOrDefault3 = skillSlotSequence.GetValueOrDefault();
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		ushort distance = (ushort)(num - valueOrDefault3);
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 28, frame.Span.Slice(13), encrypt: false);
		byte[] array2;
        string replayKeyR139 = Cn110SkillWireReplayR139.Resolve(valueOrDefault, valueOrDefault2, 28, num, array);
        byte[]? durableR139 = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, replayKeyR139);
        if (durableR139 != null)
        {
            array2 = durableR139;
        }
		else if (distance == 0)
		{
			if (connection.SkillSlotOperation != 28)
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
			array2 = skillSlotResponse;
		}
		else
		{
			if (distance >= 32768)
			{
				return;
			}
			try
			{
				SkillSlotCn115.Move move = SkillSlotCn115.Parse(array);
				array2 = SkillSlotCn115.Success(move, Convert.FromHexString(options.SkillSlotTrailerHex));
                using (Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, replayKeyR139, (_, _) => array2))
                    slots.Move(valueOrDefault, valueOrDefault2, move);
                Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, replayKeyR139, array2);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException || ex is InvalidOperationException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "SKILLS", "Slot move not applied: " + ex.Message, connection.ConnectionId);
				return;
			}
			connection.SkillSlotSequence = num;
			connection.SkillSlotOperation = 28;
			connection.SkillSlotRequest = array;
			connection.SkillSlotResponse = array2;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 28, Cn115PacketCipher.Transform(cn115KeyMaterial, 28, array2, encrypt: true)), "CN115 saved skill slot move", ct);
		log.Write(ProtocolLogLevel.Info, "SKILLS", $"Saved slot move; replay={distance == 0}", connection.ConnectionId);
	}
}
