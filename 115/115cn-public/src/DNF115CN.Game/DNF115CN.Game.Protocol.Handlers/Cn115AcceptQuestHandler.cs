using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AcceptQuestHandler(ICharacterStore characters, Cn115Progression progression, Cn115BootstrapOptions options) : IGameMessageHandler
{
	public Cn115QuestAdventure? Adventure { get; set; }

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
			if (!chain.CanAccept(character, quest, progression.Store.CompletedQuests(valueOrDefault, valueOrDefault2), progression.Store.ActiveQuests(valueOrDefault, valueOrDefault2)))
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
		if (progression.Store.AcceptQuest(valueOrDefault, valueOrDefault2, quest, progression.Chain?.InitialRemaining(quest) ?? 1))
		{
			array3.CopyTo(array2, 8);
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), quest);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(3), progression.Store.ActiveQuests(valueOrDefault, valueOrDefault2).Single((QuestRecord q) => q.Id == quest).Remaining);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 31, Cn115PacketCipher.Transform(cn115KeyMaterial, 31, array2, encrypt: true)), "CN115 persisted quest acceptance", ct);
			if (Adventure != null)
			{
				await Adventure.TryEnterTownCinematicAsync(connection, character, ct);
			}
		}
	}
}
