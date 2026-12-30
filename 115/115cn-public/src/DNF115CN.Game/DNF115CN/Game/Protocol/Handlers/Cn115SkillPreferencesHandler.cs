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
		case 2255:
		case 2257:
		case 2258:
		case 2178:
		case 2348:
		case 332:
		case 778:
		case 331:
		case 500:
		case 502:
		case 2347:
		case 1905:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag || frame.Length < (opcode is 332 or 2258 or 2178 or 2348 ? 13 : 17) || frame.Length > 65549 || connection.Session.State != SessionState.CharacterSelected)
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
        if (opcode is 2178 or 2348)
        {
            // Native 1.1.0 handler 0x1527710 (cases 0x882 / 0x92c): acknowledge auto-skill preset/chain reset with [1].
            var stamp = connection.Session.ReadIdentity();
            if (stamp.Account != valueOrDefault || stamp.Character != valueOrDefault2 ||
                characters.Find(valueOrDefault, valueOrDefault2) == null) return;
            int blockSize = Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(opcode)].BlockSize;
            if ((frame.Length - 13) % blockSize != 0) return;
            try
            {
                byte[] request = frame.Length == 13
                    ? Array.Empty<byte>()
                    : Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span[13..], encrypt: false);
                if (!connection.Session.Owns(stamp)) return;
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
                    Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, new byte[] { 1 }, encrypt: true)),
                    opcode == 2178 ? "CN115 auto-skill preset acknowledged" : "CN115 auto-skill chain reset acknowledged", ct);
                log.Write(ProtocolLogLevel.Info, "SKILLS", $"Acknowledged C{opcode} character={valueOrDefault2} body={request.Length}", connection.ConnectionId);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException or InvalidOperationException)
            {
                log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Preference C{opcode} rejected: {ex.Message}", connection.ConnectionId);
            }
            return;
        }
        if (opcode == 2258)
        {
            var stamp = connection.Session.ReadIdentity();
            if (stamp.Account != valueOrDefault || stamp.Character != valueOrDefault2 ||
                characters.Find(valueOrDefault, valueOrDefault2) is not { } owner) return;
            if ((frame.Length - 13) % 16 != 0) return;
            byte[] requestR141 = frame.Length == 13 ? Array.Empty<byte>() : Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span[13..], false);
            ushort sequenceR141 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            try
            {
                string keyR141 = Cn110SkillReplayR141.Resolve(valueOrDefault, valueOrDefault2, opcode, sequenceR141, requestR141);
                byte[] responseR141 = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, keyR141) ?? Cn110SkillReplayR141.Success();
                if (Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, keyR141) == null)
                {
                    if (!connection.Session.Owns(stamp)) return;
                    using (Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, keyR141, (_, _) => responseR141))
                        skills.ClearEquipmentSkillCommands(owner);
                    Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, keyR141, responseR141);
                }
                if (connection.Session.Owns(stamp))
                    await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
                        Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, responseR141, true)), "CN115 equipment commands reset", ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException or InvalidOperationException)
            {
                log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Preference C{opcode} rejected: {ex.Message}", connection.ConnectionId);
            }
            return;
        }
		if (opcode == 778)
        {
            // Native parser 176BD80, response 1525EA7. Sorting is acknowledged without rewriting bindings.
            if (frame.Length != 29 || characters.Find(valueOrDefault, valueOrDefault2) == null) return;
            var sort = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span[13..], encrypt: false);
            if (sort[9] > 1 || sort[14] != 0 || sort[15] != 0) return;
            try
            {
                ushort sequenceR141 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
                string keyR141 = Cn110SkillReplayR141.Resolve(valueOrDefault, valueOrDefault2, opcode, sequenceR141, sort);
                byte[] accepted = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, keyR141) ?? new byte[8];
                if (accepted[0] == 0)
                {
                    accepted[0] = 1;
                    Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, keyR141, accepted);
                }
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
                    Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, accepted, encrypt: true)), "CN115 skill quick-slot sort", ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException or InvalidOperationException)
            {
                log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Preference C{opcode} rejected: {ex.Message}", connection.ConnectionId);
            }
            return;
        }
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
		byte[] array = Array.Empty<byte>();
		bool resyncCombos = false;
		try
		{
			byte[] array2 = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
            string replayKeyR139 = Cn110SkillWireReplayR139.Resolve(valueOrDefault, valueOrDefault2, opcode, num, array2);
            byte[]? durableR139 = Cn110SkillWireReplayR139.Replay(valueOrDefault, valueOrDefault2, replayKeyR139);
            if (durableR139 != null)
            {
                array = durableR139;
            }
            else if (num2 >= 32768) return;
			else if (num2 == 0)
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
                byte[] atomicResponseR140 = opcode is 332 or 500 or 502 or 2347 ? new byte[] { 1 } : Array.Empty<byte>();
                using var replayScopeR140 = Cn110SkillAtomicReplayR140.Begin(valueOrDefault, valueOrDefault2, replayKeyR139, (_, _) => atomicResponseR140);
                if (opcode is 2255 or 2257)
                {
                    var stamp = connection.Session.ReadIdentity();
                    if (stamp.Account != valueOrDefault || stamp.Character != valueOrDefault2 || !connection.Session.Owns(stamp)) return;
                    skills.SaveEquipmentSkillPreference(characterRecord, opcode, array2);
                }
                else if (opcode == 332)
                {
                    // C332 clears normal command overrides on both pages; C2258 is independent.
                    skills.SaveCommands(characterRecord, new());
                    array = new byte[] { 1 };
                }
                else if (opcode == 331)
                {
					skills.SaveCommands(characterRecord, SkillPreferencesCn115.Commands(array2));
				}
				else if (opcode == 500)
				{
					Cn115Skills.ComboSaveResult comboResult = skills.SaveCombosWithReport(characterRecord, ComboSkillsCn115.Parse(array2));
					if (comboResult.Sanitized)
					{
						resyncCombos = true;
						log.Write(ProtocolLogLevel.Info, "SKILLS", $"Sanitized C500 combo arrangement ({comboResult.Summary}); resyncing NOTI 433", connection.ConnectionId);
					}
					array = new byte[] { 1 };
				}
				else if (opcode == 502)
				{
					skills.ClearCombos(characterRecord, ComboSkillsCn115.ClearPage(array2));
					array = new byte[] { 1 };
				}
				else
				{
					if (opcode == 1905)
                    {
                        skills.SaveSwitches(characterRecord, Cn110SkillSwitches.Parse(array2));
                    }
                    else
                    {
                        skills.SavePreset(characterRecord, SkillPreferencesCn115.Preset(array2), skills.LocalComboPeer(connection));
                    }
					array = opcode == 1905 ? Array.Empty<byte>() : new byte[1] { 1 };
				}
                Cn110SkillWireReplayR139.Commit(valueOrDefault, valueOrDefault2, replayKeyR139, array);
				connection.SkillSlotSequence = num;
				connection.SkillSlotOperation = opcode;
				connection.SkillSlotRequest = array2;
				connection.SkillSlotResponse = array;
			}
		}
		catch (Exception ex) when ((ex is ArgumentException || ex is InvalidDataException || ex is OverflowException || ex is SqliteException || ex is InvalidOperationException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SKILLS", $"Preference C{opcode} rejected: {ex.Message}", connection.ConnectionId);
			if (opcode == 2347)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
					Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, SkillLearningCn115.Pad(new byte[1] { 0 }, 16), encrypt: true)),
					"CN115 skill chain rejected", ct);
			}
			else if (opcode is 500 or 502 or 332)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
					Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, new byte[1] { 0 }, encrypt: true)),
					opcode == 332 ? "CN115 skill commands reset rejected" : opcode == 500 ? "CN115 combo save rejected" : "CN115 combo clear rejected", ct);
				if (opcode is 500 or 502)
				{
					await skills.RestoreCombosAsync(connection, characterRecord, ct);
				}
			}
			return;
		}
		if (opcode == 2347)
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, SkillLearningCn115.Pad(array, 16), encrypt: true)), "CN115 saved skill chain", ct);
		}
		else if (opcode == 500 || opcode == 502 || opcode == 332)
        {
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
                Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, array, encrypt: true)),
                opcode == 332 ? "CN115 skill commands reset" : opcode == 500 ? "CN115 saved combo page" : "CN115 cleared combo page", ct);
            if (resyncCombos)
            {
                await skills.RestoreCombosAsync(connection, characterRecord, ct);
            }
        }
        else if (opcode == 331)
		{
			await skills.SendAsync(connection, characterRecord, "CN115 saved command bindings", ct);
		}
	}
}
