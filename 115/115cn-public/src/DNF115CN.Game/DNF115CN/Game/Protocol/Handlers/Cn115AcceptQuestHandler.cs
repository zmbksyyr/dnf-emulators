using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AcceptQuestHandler(ICharacterStore characters, Cn115Progression progression, Cn115BootstrapOptions options) : IGameMessageHandler
{
	public Cn115QuestAdventure? Adventure { get; set; }

	public Cn115QuestRuntime? Runtime { get; set; }

	public Cn115AiCompanionService? AiCompanions { get; set; }

	public byte Category => 1;

	public ushort OpCode => 31;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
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
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || !character.TutorialCompleted)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		ushort quest = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(2));
		if (BinaryPrimitives.ReadUInt16LittleEndian(array) != 31 || ((ReadOnlySpan<byte>)array.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0)
		{
			return;
		}
		PvfQuestChain chain = progression.Chain;
		if (chain != null)
		{
			if ((!Cn110CharacterBulk.InTown(connection) && chain.IsStoryBook(quest)) || !chain.CanAccept(character, quest, progression.Store.CompletedQuests(valueOrDefault, valueOrDefault2), progression.Store.ActiveQuests(valueOrDefault, valueOrDefault2)))
			{
				return;
			}
		}
		else if (character.Level != 2 || quest != options.TutorialFollowupQuest)
		{
			return;
		}
		byte[] array2 = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		byte[] array3 = Convert.FromHexString(options.QuestAcceptTrailerHex);
		if (array3.Length != 5)
		{
			throw new InvalidOperationException("Invalid quest acceptance trailer");
		}
		uint initialRemaining = progression.Chain?.InitialRemaining(quest) ?? 1;
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		QuestWireMutationR135? mutation = progression.Store is SqliteCharacterStore sqlite
			? sqlite.AcceptQuestR135(valueOrDefault, valueOrDefault2, quest, initialRemaining, sequence, SHA256.HashData(array))
			: (progression.Store.AcceptQuest(valueOrDefault, valueOrDefault2, quest, initialRemaining)
				? new QuestWireMutationR135(true, false, initialRemaining) : null);
		if (mutation?.Success == true)
		{
			if (!mutation.Replay && chain?.Objective(quest) is PvfQuestObjectives.Collect { Npc: null }) Runtime?.RefreshCollections(character);
            array3.CopyTo(array2, 8);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), quest);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(3), mutation.Remaining);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 31, Cn115PacketCipher.Transform(cn115KeyMaterial, 31, array2, encrypt: true)), mutation.Replay ? "CN115 replayed quest acceptance" : "CN115 persisted quest acceptance", ct);
			if (!mutation.Replay)
			{
				AiCompanions?.OnLeaderAcceptQuest(valueOrDefault, valueOrDefault2, quest);
			}
			if (!mutation.Replay && Adventure != null)
			{
				await Adventure.TryEnterTownCinematicAsync(connection, character, ct);
			}
		}
	}
}
