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
        Cn115TitleSync.SelectionToken selectionToken = Cn115TitleSync.CaptureSelection(c);
        using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, selectionToken.Cancellation);
        ct = selectedRequest.Token;
        string? sessionToken = c.Session.Token;
        bool IsSelected() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(c, valueOrDefault, id, selectionToken)
            && ReferenceEquals(c.Session.Token, sessionToken)
            && ReferenceEquals(c.Cn115KeyMaterial, cn115KeyMaterial);
        void EnsureSelected()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsSelected()) throw new OperationCanceledException("Skill material selection changed", ct);
        }
        EnsureSelected();
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		SkillMaterialRequestCn115 request = SkillMaterialCn115.Parse(array);
		if ((object)request != null && request.Entries.All((SkillMaterialEntryCn115 row) => row.Reason == 1) && discard != null && bags != null)
		{
			byte[] response = null;
			bool changesCharm = request.List == 0 && request.Entries.Any(delegate(SkillMaterialEntryCn115 row)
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
				string key = $"discard:{instance}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
				response = discard.Discard(character, request, key, subArray);
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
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
				if ((object)profile != null && profile.FreeSkillMaterials && (questAdventure.Profile.IsBoostUpTraining || questAdventure.Profile.CheckpointTargets.Length != 0))
				{
					num = (request.Entries.All(delegate(SkillMaterialEntryCn115 row)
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
		bool success = false;
        string? sharedTitleOperation = null;
		if ((object)request != null)
		{
			Cn115CubeContract cn115CubeContract = bags?.CubeContract;
			if (cn115CubeContract != null)
			{
				QuestAdventureState questAdventure2 = c.QuestAdventure;
				if (questAdventure2 != null && questAdventure2.Loaded && !questAdventure2.Settled && request.Entries.All(delegate(SkillMaterialEntryCn115 row)
				{
					uint reason = row.Reason;
					return (reason == 3 || reason == 5) ? true : false;
				}))
				{
					try
					{
						string operationKey = $"cube-skill:{instance}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
						success = cn115CubeContract.Consume(character, request, operationKey, EnsureSelected);
					}
					catch (Exception ex2) when (ex2 is InvalidDataException or ArgumentException or OverflowException or SqliteException)
					{
						log.Write(ProtocolLogLevel.Warn, "CUBE-CONTRACT-18", "Consumption rejected: " + ex2.Message, c.ConnectionId);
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
					long sequence = GameDispatcher.ObserveRequestSequence(c, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)));
                    string operationKey = $"skill-material:{instance}:{c.ConnectionId}:{sequence}";
                    var titleRuntime = bags?.TitleUse;
                    bool countsSharedTitle = titleRuntime != null && request.Entries.Any(row => row.Item == 3037);
                    success = inventory.ConsumeSharedMaterials(valueOrDefault, id,
                        request.Entries.ToDictionary((SkillMaterialEntryCn115 row) => row.Item, (SkillMaterialEntryCn115 row) => row.Count),
                        operationKey: operationKey, requestIdentity: array, ensureCurrentSelection: EnsureSelected,
                        commitDomain: countsSharedTitle ? (db, tx) => titleRuntime!.ApplySharedMaterial(db, tx, valueOrDefault, id, operationKey, array) : null);
                    if (success && countsSharedTitle) sharedTitleOperation = operationKey;
				}
				catch (Exception ex3) when (ex3 is InvalidDataException or ArgumentException or OverflowException or SqliteException)
				{
					log.Write(ProtocolLogLevel.Warn, "SKILL-MATERIAL-18", $"Transaction rejected: {ex3.Message}", c.ConnectionId);
				}
			}
		}
        EnsureSelected();
		byte[] array4 = SkillMaterialCn115.Reply(success, request?.List ?? 0, request?.Entries ?? Array.Empty<SkillMaterialEntryCn115>());
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array4, encrypt: true)), "CN115 skill material confirmation", ct);
        if (sharedTitleOperation is not null && bags?.TitleUse is { } titleUse)
            await titleUse.PublishSharedMaterialAsync(c, valueOrDefault, id, sharedTitleOperation, ct, selectionToken, IsSelected);
		log.Write(ProtocolLogLevel.Info, "SKILL-MATERIAL-18", $"character={id} success={success} costs={string.Join(',', request?.Entries.Select((SkillMaterialEntryCn115 row) => $"{row.Item}@{row.Slot}:{row.Count}/reason{row.Reason}") ?? Array.Empty<string>())}", c.ConnectionId);
	}
}
