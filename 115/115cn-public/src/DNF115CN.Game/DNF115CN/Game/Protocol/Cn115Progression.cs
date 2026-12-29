using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Progression(ICharacterProgressStore store, Cn115BootstrapOptions options, IProtocolLog? log = null, PvfQuestChain? chain = null)
{
	public ICharacterProgressStore Store => store;

	public long MinimumTutorialFinalExperience => options.TutorialFinalExperience;

	public PvfQuestChain? Chain { get; } = BindAnswers(chain, store);

	public PvfQuestRewards? StoryRewards { get; set; }

	public Cn115Skills? Skills { get; set; }

	public Cn115Inventory? Inventory { get; set; }

	private static PvfQuestChain? BindAnswers(PvfQuestChain? chain, ICharacterProgressStore store)
	{
		if (chain != null && store is SqliteCharacterStore sqliteCharacterStore)
		{
			chain.AnswerSource = sqliteCharacterStore.QuestAnswers;
		}
		return chain;
	}

	public CharacterRecord RepairStoryExperience(CharacterRecord character)
	{
		if (!options.StoryExperienceHandoffEnabled || chain == null || StoryRewards == null || !(store is SqliteCharacterStore sqliteCharacterStore))
		{
			return character;
		}
		CharacterRecord characterRecord = sqliteCharacterStore.RepairQuestExperience(character.AccountId, character.Id, (CharacterRecord current, IReadOnlyList<uint> completed, IReadOnlyList<QuestRecord> active) =>
		{
			if (active.Any((QuestRecord q) => chain.IsStory(q.Id)) || chain.Available(current, completed, active).Any((ulong q) => chain.IsStory((ushort)q)))
			{
				return (QuestExperienceAdjustment?)null;
			}
			IGrouping<ushort, (ushort, (ushort, byte)?)>[] array = (from p in (from id in completed
					where id < 65535
					select (Previous: (ushort)id, Target: chain.Handoff((ushort)id, current, completed, active, options.SupportedTownMaximumLevel))).Where(((ushort Previous, (ushort Quest, byte Level)? Target) p) =>
				{
					(ushort, byte)? item = p.Target;
					return item.HasValue && item.GetValueOrDefault().Item2 > current.Level;
				})
				group p by p.Target.Value.Quest).ToArray();
			if (array.Length != 1)
			{
				return (QuestExperienceAdjustment?)null;
			}
			(ushort, (ushort, byte)?) tuple = array[0].First();
			(ushort, byte) value = tuple.Item2.Value;
			long num = StoryRewards.MinimumExperience(value.Item2);
			return (num <= current.Experience) ? null : new QuestExperienceAdjustment(tuple.Item1, value.Item1, num, value.Item2);
		}) ?? throw new InvalidOperationException("Story experience ownership changed");
		if (characterRecord.Experience != character.Experience)
		{
			log?.Write(ProtocolLogLevel.Info, "PROGRESS", $"Local story handoff repair character={characterRecord.Id} experience={character.Experience}->{characterRecord.Experience} level={characterRecord.Level}");
		}
		return characterRecord;
	}

	public async Task MonsterAsync(GameConnectionState connection, ushort monster, CancellationToken ct)
	{
		CharacterRecord characterRecord = store.AwardTutorialMonster(connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value, monster, options.TutorialMonsterExperience);
		if ((object)characterRecord == null)
		{
			throw new InvalidOperationException("Tutorial reward ownership changed");
		}
		log?.Write(ProtocolLogLevel.Info, "PROGRESS", $"Persisted monster={monster} character={characterRecord.Id} totalExperience={characterRecord.Experience}", connection.ConnectionId);
		await SendExperienceAsync(connection, characterRecord, ct);
	}

	public CharacterRecord Complete(GameConnectionState connection)
	{
		CharacterRecord characterRecord = store.CompleteTutorial(connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value, options.TutorialFinalExperience);
		if ((object)characterRecord == null)
		{
			throw new InvalidOperationException("Tutorial completion ownership changed");
		}
		log?.Write(ProtocolLogLevel.Info, "PROGRESS", $"Tutorial saved character={characterRecord.Id} level={characterRecord.Level} totalExperience={characterRecord.Experience}", connection.ConnectionId);
		return characterRecord;
	}

	public Action<CharacterRecord> PrepareExperienceValidation(GameConnectionState connection, CharacterRecord current)
	{
		SkillPageRecord[] prepared = Skills?.Read(current);
		return (CharacterRecord row) =>
		{
			BuildExperienceFrame(connection, row, prepared);
		};
	}

	public byte[] BuildExperienceFrame(GameConnectionState connection, CharacterRecord row)
	{
		return BuildExperienceFrame(connection, row, null);
	}

	private byte[] BuildExperienceFrame(GameConnectionState connection, CharacterRecord row, SkillPageRecord[]? prepared)
	{
		byte[] array = Convert.FromHexString((row.Level == 1) ? options.ExperienceLevel1Hex : options.ExperienceLevel2Hex);
		if (array.Length != 96)
		{
			throw new InvalidOperationException("Invalid CN115 experience template");
		}
		array[0] = row.Level;
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(1), row.Experience);
		if (store is SqliteCharacterStore sqliteCharacterStore)
		{
			CharacterProficiencyRecord? proficiency = sqliteCharacterStore.FindProficiency(row.AccountId, row.Id);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(58), proficiency?.Level ?? 1);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(62), proficiency?.Experience ?? 0L);
		}
		if (Skills != null)
		{
			SkillPageRecord[] array2 = ((prepared == null) ? Skills.Read(row) : Skills.Preview(row, prepared));
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(13), Skills.RemainingSp(row, array2[0]));
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(15), Skills.RemainingSp(row, array2[1]));
			array.AsSpan(17, 4).Clear();
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		return GamePacketCn115.Seal(0, 37, Cn115PacketCipher.Transform(cn115KeyMaterial, 37, array, encrypt: true));
	}

	public Task SendExperienceAsync(GameConnectionState connection, CharacterRecord row, CancellationToken ct)
        => SendExperienceAsync(connection, row, ct, true);

    public async Task SendExperienceAsync(GameConnectionState connection, CharacterRecord row, CancellationToken ct, bool publishExperience)
	{
		if (publishExperience) await connection.Sink.SendAsync(BuildExperienceFrame(connection, row), "CN115 persisted total experience", ct);
		if (Skills != null && connection.SkillSlotsReadyCharacter == row.Id && connection.SkillLevelSent != row.Level)
		{
			await Skills.SendAsync(connection, row, "CN115 level skill grants and SP", ct);
			connection.SkillLevelSent = row.Level;
		}
		if (Inventory == null)
		{
			return;
		}
		byte? combatLevelSent = connection.CombatLevelSent;
		if (combatLevelSent.HasValue)
		{
			byte valueOrDefault = combatLevelSent.GetValueOrDefault();
			if (valueOrDefault != row.Level || Inventory.ExplorerLevel?.Invoke(row) != connection.ExplorerLevelSent)
			{
				if (valueOrDefault != row.Level)
                    await connection.Sink.SendAsync(Inventory.BuildAppearance(connection, row), "CN115 level growth identity", ct);
                await connection.Sink.SendAsync(Inventory.BuildStats(connection, row), "CN115 level growth combat stats", ct);
                await Cn115TownQuestRefresh.RestoreSceneAfterGrowthAsync(connection, row.Id, ct);
				connection.CombatLevelSent = row.Level;
			}
		}
	}

	public byte[] BuildQuestListFrame(GameConnectionState connection, CharacterRecord row)
	{
		ProtobufWriter protobufWriter = new ProtobufWriter().WriteVarint(2, row.Level);
		if (chain != null)
		{
			ulong[] array = chain.Available(row, store.CompletedQuests(row.AccountId, row.Id), store.ActiveQuests(row.AccountId, row.Id));
			if (!Cn110CharacterBulk.InTown(connection))
                array = array.Where(q => !chain.IsStoryBook(checked((ushort)q))).ToArray();
            if (array.Length != 0)
            {
                protobufWriter.WritePackedVarints(4, array);
			}
		}
		else if (row.TutorialCompleted && !store.CompletedQuests(row.AccountId, row.Id).Contains(options.TutorialFollowupQuest) && !store.ActiveQuests(row.AccountId, row.Id).Any((QuestRecord q) => q.Id == options.TutorialFollowupQuest))
		{
			protobufWriter.WritePackedVarints(4, new _003C_003Ez__ReadOnlySingleElementList<ulong>(options.TutorialFollowupQuest));
		}
		byte[] array2 = Convert.FromHexString(options.QuestListTrailerHex);
		if (array2.Length != 5)
		{
			throw new InvalidOperationException("Invalid quest list trailer");
		}
		byte[] array3 = protobufWriter.ToLengthPrefixedArray().Concat(array2).ToArray();
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array3);
		}
		byte[] array4 = memoryStream.ToArray();
		byte[] array5 = new byte[(array4.Length + 7) / 8 * 8];
		array4.CopyTo(array5, 0);
		return GamePacketCn115.Seal(0, 21, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 21, array5, encrypt: true), compressed: true);
	}

	public Task SendQuestsAsync(GameConnectionState connection, CharacterRecord row, CancellationToken ct)
	{
		return connection.Sink.SendAsync(BuildQuestListFrame(connection, row), "CN115 supported available quest list", ct);
	}

	public Task SendProgressAsync(GameConnectionState connection, CharacterRecord row, CancellationToken ct)
	{
		return SendProgressAsync(connection, row.AccountId, row.Id, ct);
	}

	public Task SendProgressAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
	{
		byte[] array = QuestCompletionCn115.BuildProgress((from q in VisibleActive(account, character)
			orderby q.Id
			select (Id: q.Id, Remaining: q.Remaining)).ToArray());
		byte[] array2 = new byte[(array.Length + 7) / 8 * 8];
		array.CopyTo(array2, 0);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 291, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 291, array2, encrypt: true)), "CN115 persisted active quest progress", ct);
	}

	public IReadOnlyList<QuestRecord> VisibleActive(long account, long character)
	{
		IReadOnlyList<QuestRecord> readOnlyList = store.ActiveQuests(account, character);
		if (chain != null && store is SqliteCharacterStore sqliteCharacterStore)
		{
			CharacterRecord characterRecord = sqliteCharacterStore.Find(account, character);
			if ((object)characterRecord != null)
			{
				return chain.VisibleActive(characterRecord, store.CompletedQuests(account, character), readOnlyList);
			}
		}
		return readOnlyList;
	}

	public byte[] BuildCompletedQuestsFrame(GameConnectionState connection, CharacterRecord row)
	{
		byte[] array = QuestCompletionCn115.BuildCompleted(store.CompletedQuests(row.AccountId, row.Id));
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array);
		}
		byte[] array2 = memoryStream.ToArray();
		byte[] array3 = new byte[(array2.Length + 7) / 8 * 8];
		array2.CopyTo(array3, 0);
		return GamePacketCn115.Seal(0, 342, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 342, array3, encrypt: true), compressed: true);
	}

	public Task SendCompletedQuestsAsync(GameConnectionState connection, CharacterRecord row, CancellationToken ct)
	{
		return connection.Sink.SendAsync(BuildCompletedQuestsFrame(connection, row), "CN115 persisted completed quest list", ct);
	}
}
