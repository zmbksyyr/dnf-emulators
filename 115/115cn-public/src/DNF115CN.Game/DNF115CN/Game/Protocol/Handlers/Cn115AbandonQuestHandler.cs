using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AbandonQuestHandler(ICharacterStore characters, Cn115Progression progression, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 32;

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
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null || !characterRecord.TutorialCompleted)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, 32, frame.Span.Slice(13), encrypt: false);
		if (BinaryPrimitives.ReadUInt16LittleEndian(array) != 32 || ((ReadOnlySpan<byte>)array.AsSpan(4)).IndexOfAnyExcept((byte)0) >= 0)
		{
			return;
		}
		ushort quest = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(2));
		(long, ushort) item = (valueOrDefault2, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
		if (connection.QuestAbandonRequests.Contains(item) || connection.QuestAdventure != null || connection.QuestDungeonMenu)
		{
			return;
		}
		PvfQuestChain? chain = progression.Chain;
		if (chain == null || !chain.CanAbandon(quest))
		{
			return;
		}
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		QuestWireMutationR135? mutation = progression.Store is SqliteCharacterStore sqlite
			? sqlite.AbandonQuestR135(valueOrDefault, valueOrDefault2, quest, sequence, SHA256.HashData(array))
			: (progression.Store.AbandonQuest(valueOrDefault, valueOrDefault2, quest)
				? new QuestWireMutationR135(true, false, 0) : null);
		if (mutation?.Success != true)
		{
			return;
		}
		connection.QuestAbandonRequests.Add(item);
		if (connection.PendingQuestContinuation?.Quest == quest)
		{
			connection.PendingQuestContinuation = null;
			connection.QuestContinuationRetryRequested = false;
		}
		if (connection.PreviousQuestSettlement?.Quest == quest)
		{
			connection.PreviousQuestSettlement = null;
		}
		if (connection.ReturnedQuestCinematic?.Quest == quest)
		{
			connection.ReturnedQuestCinematic = null;
		}
		(long, uint, uint, ushort)? enteredTownCinematic = connection.EnteredTownCinematic;
		if (enteredTownCinematic.HasValue)
		{
			(long, uint, uint, ushort) valueOrDefault3 = enteredTownCinematic.GetValueOrDefault();
			if (valueOrDefault3.Item1 == valueOrDefault2 && valueOrDefault3.Item4 == quest)
			{
				connection.EnteredTownCinematic = null;
			}
		}
		byte[] array2 = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(1), quest);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 32, Cn115PacketCipher.Transform(cn115KeyMaterial, 32, array2, encrypt: true)), "CN115 persisted quest abandonment", ct);
		log.Write(ProtocolLogLevel.Info, "QUEST", mutation.Replay ? $"Replayed abandonment quest={quest}" : $"Abandoned active quest={quest}; no completion or reward", connection.ConnectionId);
	}
}
