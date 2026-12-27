using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SkillLearningHandler(ushort opcode, ICharacterStore characters, Cn115Skills skills, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] trailer = ReadTrailer(opcode, options);

	public byte Category => 1;

	public ushort OpCode => opcode;

	private static byte[] ReadTrailer(ushort opcode, Cn115BootstrapOptions options)
	{
		byte[] array = Convert.FromHexString(opcode switch
		{
			29 => options.SkillLearningTrailerHex, 
			483 => options.SkillResetTrailerHex, 
			2179 => options.SkillBatchTrailerHex, 
			_ => throw new ArgumentException("Unsupported skill operation"), 
		});
		if (array.Length != 5)
		{
			throw new ArgumentException("Invalid skill response trailer");
		}
		return array;
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < 21 || frame.Length > 4096 || connection.Session.State != SessionState.CharacterSelected)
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
		CharacterRecord owned = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)owned == null)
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
		SkillLearningCn115.Learn request = null;
		byte[] array2;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
            string replayKeyR139 = Cn110SkillWireReplayR139.Resolve(valueOrDefault, valueOrDefault2, opcode, num, array);
            byte[]? durableR139 = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, replayKeyR139);
            if (durableR139 != null)
            {
                array2 = durableR139;
                if (opcode == 29) request = SkillLearningCn115.ParseLearn(array);
            }
            else if (distance >= 32768) return;
			else if (distance == 0)
			{
				if (connection.SkillSlotOperation != opcode)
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
				if (opcode == 29)
				{
					request = SkillLearningCn115.ParseLearn(array);
				}
			}
			else
			{
				switch (opcode)
				{
				default:
					return;
				case 29:
				{
					request = SkillLearningCn115.ParseLearn(array);
					int? evolutionRows = request.EvolutionRows;
					if (evolutionRows.HasValue)
					{
						int valueOrDefault4 = evolutionRows.GetValueOrDefault();
						if (valueOrDefault4 != 5)
						{
							connection.CompleteSkillCustomization = true;
						}
					}
					(SkillPageRecord, SkillLearningCn115.Learned[], bool) tuple2 = skills.Learn(owned, request, connection.CompleteSkillCustomization, replayKeyR139, trailer);
					if (tuple2.Item3)
					{
						request = request with
						{
							Evolution = tuple2.Item1.Evolution
						};
						log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Five-row C29 before a complete customization list; page {request.Page} keeps its saved {tuple2.Item1.Evolution.Length / 8} rows, ordinary skill changes applied", connection.ConnectionId);
					}
					array2 = SkillLearningCn115.Success(request, skills.RemainingSp(owned, tuple2.Item1), 0, tuple2.Item2, tuple2.Item1.Points, trailer);
					break;
				}
				case 483:
				{
					(byte, byte) tuple = SkillLearningCn115.ParseReset(array);
					array2 = new byte[3] { 1, tuple.Item1, tuple.Item2 }.Concat(trailer).ToArray();
                    using (Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, replayKeyR139, (_, _) => array2))
                        skills.Reset(owned, tuple.Item1);
					break;
				}
				case 2179:
				{
					SkillLearningCn115.BatchMove batchMove = SkillLearningCn115.ParseBatch(array);
					array2 = SkillLearningCn115.BatchSuccess(batchMove, trailer);
                    using (Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, replayKeyR139, (_, _) => array2))
                        skills.Move(valueOrDefault, valueOrDefault2, batchMove.Moves);
					break;
				}
				}
                Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, replayKeyR139, array2);
				connection.SkillSlotSequence = num;
				connection.SkillSlotOperation = opcode;
				connection.SkillSlotRequest = array;
				connection.SkillSlotResponse = array2;
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException || ex is InvalidOperationException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Skill operation {opcode} not applied: {ex.Message}", connection.ConnectionId);
			await skills.SendAsync(connection, owned, "CN115 authoritative skill recovery", ct);
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, array2, encrypt: true)), "CN115 saved skill operation", ct);
		if (opcode == 483)
		{
			await skills.SendAsync(connection, owned, "CN115 reset skill pages and SP", ct);
		}
		else if (request?.Evolution != null)
		{
			await skills.SendAsync(connection, owned, "CN115 saved skill customization state", ct);
		}
		log.Write(ProtocolLogLevel.Info, "SKILLS", $"Saved operation={opcode} job={owned.Job} replay={distance == 0}", connection.ConnectionId);
	}
}
