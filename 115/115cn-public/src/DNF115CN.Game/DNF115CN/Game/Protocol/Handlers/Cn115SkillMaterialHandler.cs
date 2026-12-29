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

public sealed class Cn115SkillMaterialHandler(ICharacterStore characters, SqliteInventoryStore inventory, IProtocolLog log, Cn115ItemDiscard? discard = null, Cn115Inventory? bags = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 18;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, id);
		if ((object)character == null || frame.Length < 29 || frame.Length > 4141 || (frame.Length - 13) % 16 != 0)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		SkillMaterialRequestCn115 request = SkillMaterialCn115.Parse(array);
		if ((object)request != null && request.Entries.All((SkillMaterialEntryCn115 row) => row.Reason == 1) && discard != null && bags != null)
		{
			byte[] response = null;
			bool changesCharm = request.List == 0 && request.Entries.Any((SkillMaterialEntryCn115 row) =>
			{
				ushort slot = row.Slot;
				return slot >= 3 && slot <= 8 && bags.Rule(row.Item)?.Type == "[charm]";
			});
			try
			{
				if (changesCharm)
				{
					bags.BuildRefresh(c, character);
				}
				byte[] subArray = array[..checked(4 + (int)BinaryPrimitives.ReadUInt32LittleEndian(array))];
				ushort sequenceR360 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string key = Cn110EquipmentUtilityWireReplayR360.SkillDiscard(valueOrDefault, id, sequenceR360, subArray);
				response = discard.Discard(character, request, key, subArray);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "DISCARD-18", "Rejected: " + ex.Message, c.ConnectionId);
			}
			byte[] array2 = response ?? SkillMaterialCn115.Reply(success: false, request.List, Array.Empty<SkillMaterialEntryCn115>());
			await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array2, encrypt: true)), "CN115 item discard confirmation", ct);
			if (response != null)
			{
				await bags.SendBagsAsync(c, character, ct);
				if (changesCharm)
				{
					await bags.RefreshAsync(c, character, ct);
				}
			}
			log.Write(ProtocolLogLevel.Info, "DISCARD-18", $"character={id} success={response != null} list={request.List} items={string.Join(',', request.Entries.Select((SkillMaterialEntryCn115 row) => $"{row.Item}@{row.Slot}:{row.Count}"))}", c.ConnectionId);
			return;
		}
		int num;
		if ((object)request != null && request.List == 0 && request.Entries.Count > 0 && request.Entries.Select((SkillMaterialEntryCn115 row) => row.Item).Distinct().Count() == request.Entries.Count && request.Entries.All((SkillMaterialEntryCn115 row) => row.Slot >= 363 && row.Slot - 363 < SqliteAccountMaterialStore.ItemIds.Count && SqliteAccountMaterialStore.ItemIds[row.Slot - 363] == row.Item))
		{
			QuestAdventureState questAdventure = c.QuestAdventure;
			if (questAdventure != null && questAdventure.Loaded && !questAdventure.Settled)
			{
				QuestAdventureProfile profile = questAdventure.Profile;
				if ((object)profile != null && profile.FreeSkillMaterials && (profile.IsBoostUpTraining || profile.IsPractice
					|| profile.CheckpointTargets.Length != 0 || questAdventure.MichaelaLobbyId != null))
				{
					num = (request.Entries.All((SkillMaterialEntryCn115 row) =>
					{
						uint reason = row.Reason;
						return (reason - 2 <= 1 || reason == 5) ? true : false;
					}) ? 1 : 0);
					goto IL_06e2;
				}
			}
		}
		num = 0;
		goto IL_06e2;
		IL_06e2:
		if (num != 0)
		{
			byte[] array3 = SkillMaterialCn115.Reply(success: true, request.List, request.Entries);
			await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array3, encrypt: true)), "CN115 PVF dungeon free skill materials", ct);
			return;
		}
		// The protobuf length excludes cipher padding. Sequence numbers can be reused on a new run.
		(ushort Sequence, byte[] Identity) Cast(QuestAdventureState run)
		{
			int length = checked(4 + (int)BinaryPrimitives.ReadUInt32LittleEndian(array));
			var identity = System.Text.Encoding.UTF8.GetBytes(run.RunId + "\0").Concat(array.Take(length)).ToArray();
			return (BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), identity);
		}
		bool success = false;
		if ((object)request != null)
		{
			Cn115CubeContract cn115CubeContract = bags?.CubeContract;
			if (cn115CubeContract != null)
			{
				QuestAdventureState questAdventure2 = c.QuestAdventure;
				if (questAdventure2 != null && questAdventure2.Loaded && !questAdventure2.Settled && request.Entries.All((SkillMaterialEntryCn115 row) =>
				{
					uint reason = row.Reason;
					return (reason == 3 || reason == 5) ? true : false;
				}))
				{
					try
					{
						success = cn115CubeContract.Consume(character, request, Cast(questAdventure2));
					}
					catch (SqliteException ex2)
					{
						log.Write(ProtocolLogLevel.Warn, "CUBE-CONTRACT-18", $"Consumption rolled back code={ex2.SqliteErrorCode}", c.ConnectionId);
					}
				}
			}
		}
		if ((object)request != null && request.List == 0)
		{
			QuestAdventureState questAdventure2 = c.QuestAdventure;
			if (questAdventure2 != null && questAdventure2.Loaded && !questAdventure2.Settled && request.Entries.Select((SkillMaterialEntryCn115 row) => row.Item).Distinct().Count() == request.Entries.Count && request.Entries.All((SkillMaterialEntryCn115 row) => row.Reason == 2 && row.Slot >= 363 && row.Slot - 363 < SqliteAccountMaterialStore.ItemIds.Count && SqliteAccountMaterialStore.ItemIds[row.Slot - 363] == row.Item))
			{
				try
				{
					success = inventory.ConsumeSharedMaterials(valueOrDefault, id, request.Entries.ToDictionary((SkillMaterialEntryCn115 row) => row.Item, (SkillMaterialEntryCn115 row) => row.Count), cast: Cast(questAdventure2));
				}
				catch (SqliteException ex3)
				{
					log.Write(ProtocolLogLevel.Warn, "SKILL-MATERIAL-18", $"Transaction rolled back code={ex3.SqliteErrorCode}", c.ConnectionId);
				}
			}
		}
		byte[] array4 = SkillMaterialCn115.Reply(success, request?.List ?? 0, request?.Entries ?? Array.Empty<SkillMaterialEntryCn115>());
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array4, encrypt: true)), "CN115 skill material confirmation", ct);
		log.Write(ProtocolLogLevel.Info, "SKILL-MATERIAL-18", $"character={id} success={success} costs={string.Join(',', request?.Entries.Select((SkillMaterialEntryCn115 row) => $"{row.Item}@{row.Slot}:{row.Count}/reason{row.Reason}") ?? Array.Empty<string>())}", c.ConnectionId);
	}
}
