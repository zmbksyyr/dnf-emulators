using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115QuestProgressHandler(Cn115Progression progression, Cn115BootstrapOptions? options = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 33;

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
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || !QuestTriggerCn115.TryParse(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false), out var request) || !Cn115QuestRuntime.AcceptsTrigger(progression.Chain?.Objective(request.Quest), request.Value, request.Mode))
		{
			return;
		}
		ushort quest = request.Quest;
		if (progression.Chain?.Objective(quest) is PvfQuestObjectives.Question { Choices: >0 } && (!(progression.Store is SqliteCharacterStore sqliteCharacterStore) || !(progression.Chain.CompletionScope(quest) == QuestCompletionScope.ServerGroupAccount ? sqliteCharacterStore.GroupQuestAnswers(account, id, connection.Cn115ServerNo) : sqliteCharacterStore.QuestAnswers(account, id)).TryGetValue(quest, out var value) || value != request.Mode))
		{
			return;
		}
		PvfQuestChain? chain = progression.Chain;
		if (chain == null || !chain.Supports(quest) || !progression.VisibleActive(connection, account, id).Any((QuestRecord q) => q.Id == quest && q.Remaining == 0))
		{
			return;
		}
		Cn115QuestEvidence.Entry entry = Cn115QuestEvidence.Entries.SingleOrDefault((Cn115QuestEvidence.Entry q) => q.Id == quest);
		byte[] array;
		if ((object)entry != null)
		{
			array = Convert.FromHexString(entry.TriggerHex);
		}
		else
		{
			byte[] array2 = Convert.FromHexString(options?.QuestProgressTrailerHex ?? "000000000000000000");
			if (array2.Length != 9)
			{
				throw new InvalidOperationException("Invalid generic quest progress trailer");
			}
			array = new byte[16]
			{
				1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
				0, 0, 0, 0, 0, 0
			};
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), quest);
			array2.CopyTo(array, 7);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 33, Cn115PacketCipher.Transform(cn115KeyMaterial, 33, array, encrypt: true)), "CN115 persisted objective confirmation", ct);
		if (connection.QuestProgressChanged)
		{
			await progression.SendProgressAsync(connection, account, id, ct);
			connection.QuestProgressChanged = false;
		}
	}
}
