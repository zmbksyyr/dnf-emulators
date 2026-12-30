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

public sealed class Cn115SkillPreferencesHandler(ushort opcode, ICharacterStore characters, Cn115Skills skills, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		bool flag;
		switch (opcode)
		{
		case 331:
		case 500:
		case 502:
		case 2347:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag || frame.Length < 17 || frame.Length > 65549 || connection.Session.State != SessionState.CharacterSelected)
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
		ushort? skillSlotSequence = connection.SkillSlotSequence;
		if (!skillSlotSequence.HasValue)
		{
			return;
		}
		ushort valueOrDefault3 = skillSlotSequence.GetValueOrDefault();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null)
		{
			return;
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		ushort num2 = (ushort)(num - valueOrDefault3);
		if (num2 >= 32768)
		{
			return;
		}
		byte[] array = Array.Empty<byte>();
		try
		{
			byte[] array2 = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
			if (num2 == 0)
			{
				if (connection.SkillSlotOperation != opcode)
				{
					return;
				}
				byte[] skillSlotRequest = connection.SkillSlotRequest;
				if (skillSlotRequest == null || !((ReadOnlySpan<byte>)skillSlotRequest.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)array2))
				{
					return;
				}
				array = connection.SkillSlotResponse ?? Array.Empty<byte>();
			}
			else
			{
				if (opcode == 331)
				{
					skills.SaveCommands(characterRecord, SkillPreferencesCn115.Commands(array2));
				}
				else if (opcode == 500)
				{
					skills.SaveCombos(characterRecord, ComboSkillsCn115.Parse(array2));
				}
				else if (opcode == 502)
				{
					skills.ClearCombos(characterRecord, ComboSkillsCn115.ClearPage(array2));
				}
				else
				{
					skills.SavePreset(characterRecord, SkillPreferencesCn115.Preset(array2));
					array = new byte[1] { 1 };
				}
				connection.SkillSlotSequence = num;
				connection.SkillSlotOperation = opcode;
				connection.SkillSlotRequest = array2;
				connection.SkillSlotResponse = array;
			}
		}
		catch (Exception ex) when (((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Preference C{opcode} rejected: {ex.Message}", connection.ConnectionId);
			return;
		}
		if (opcode == 2347)
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, SkillLearningCn115.Pad(array, 16), encrypt: true)), "CN115 saved skill chain", ct);
		}
		else if (opcode == 331)
		{
			await skills.SendAsync(connection, characterRecord, "CN115 saved command bindings", ct);
		}
	}
}
