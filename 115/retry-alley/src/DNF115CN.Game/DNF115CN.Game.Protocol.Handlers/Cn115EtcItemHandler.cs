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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115EtcItemHandler(ICharacterStore characters, Cn115AvatarChanges avatars, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log, Cn115QuestTravel? travel = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public Cn115BoostUpTraining? Training { get; init; }

	public Cn115QuestCompletionItems? QuestCompletionItems { get; init; }

	public Cn115Skins? Skins { get; init; }

	public Cn115RosterBackgrounds? RosterBackgrounds { get; init; }

	public Cn115Storage VaultStorage { get; init; }

	public Cn115FatigueRecovery? FatigueRecovery { get; init; }

	public Cn115SkinSlots? SkinSlots { get; init; }

	public Cn115CustomOptionCubes? CustomOptions { get; init; }

	public Cn115OculusPreparation? Oculus { get; init; }

	public Cn115WatcherGauge? WatcherGauge { get; init; }

	public Cn115ArbitratorGauge? ArbitratorGauge { get; init; }

	public Cn115AsrahanLibraryGauge? AsrahanLibraryGauge { get; init; }

	public Cn115AsrahanRecovery? AsrahanRecovery { get; init; }

	public byte Category => 1;

	public ushort OpCode => 507;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (ct.IsCancellationRequested || frame.Length < 29 || (frame.Length - 13) % 16 != 0 || frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
		{
			return;
		}
		if (connection.Session.State != SessionState.CharacterSelected)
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
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		var operationSelection = Cn115TitleSync.CaptureSelection(connection);
		string? operationToken = connection.Session.Token;
		var questOwner = new Cn115QuestCompletionItems.RequestOwner(valueOrDefault, valueOrDefault2,
			keys, operationToken, operationSelection);
		bool CurrentOperation() => !ct.IsCancellationRequested
			&& ReferenceEquals(connection.Cn115KeyMaterial, keys) && connection.Session.Token == operationToken
			&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, operationSelection);
		if (!CurrentOperation()) return;
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || !CurrentOperation())
		{
			return;
		}
		EtcItemCn115.Request request = null;
		bool skinCommitted = false;
		bool skinAttempt = false;
		uint skinItem = 0;
		long skinInstance = 0;
		string skinStage = "request";
		bool delegated = false;
		byte[] array;
		try
		{
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if (identity.Length >= 11 && CustomOptions != null && CustomOptionCubeCn115.Handles(BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(7))))
			{
				CustomOptionCubeCn115.Request cube = CustomOptionCubeCn115.Parse(identity);
				delegated = true;
				ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				await HandleSelectedCubeAsync(connection, character, CustomOptions, cube, identity, sequence,
					keys, operationToken, operationSelection, ct).ConfigureAwait(false);
				return;
			}
			request = EtcItemCn115.Parse(identity);
			uint action = request.Action;
			// Pinned 56.2.17.0 action 4180 has no verified item effect.
			// Use the existing S507 failure path instead of silently dropping the request.
			if (action == 4180)
			{
				throw new InvalidDataException("Event action 4180 has no verified local effect");
			}
			bool flag = ((action == 355 || action == 374) ? true : false);
			if (flag && Training != null)
			{
				delegated = true;
				await Training.UseAsync(connection, character, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (SkinSlotCn115.Handles(request.Action) && SkinSlots != null)
			{
				delegated = true;
				await SkinSlots.UseAsync(connection, character, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), directWindow: false, ct, CurrentOperation);
				return;
			}
			if (action == 147 && VaultStorage != null)
			{
				delegated = true;
				ushort vaultSequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, operationSelection.Cancellation, connection.Disconnected);
				bool CurrentVault() => !lifetime.IsCancellationRequested && CurrentOperation();
				void EnsureVault()
				{
					if (!CurrentVault()) throw new OperationCanceledException("Account vault selection changed");
					if (connection.QuestAdventure != null || connection.QuestDungeonMenu
						|| (connection.SceneEntrySent && !connection.TutorialReturnSent))
						throw new InvalidDataException("Account vault upgrade requires town");
				}
				try
				{
					if (!CurrentVault() || connection.Sink is not IGuardedPacketSink sink) return;
					byte[] response;
					try
					{
						var receipt = VaultStorage.UpgradeAccountWithTool(character, request,
							$"vault-tool:{instance}:{connection.ConnectionId}:{character.Id}:{vaultSequence}", identity, EnsureVault);
						response = receipt.Response;
						log.Write(ProtocolLogLevel.Info, "STORAGE", $"Vault tool committed character={character.Id} capacity={receipt.Snapshot.AccountCapacity} replay={receipt.Replayed}", connection.ConnectionId);
					}
					catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
					{
						response = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
						log.Write(ProtocolLogLevel.Warn, "STORAGE", $"Vault tool rejected character={character.Id}: {ex.Message}", connection.ConnectionId);
					}
					if (!CurrentVault()) return;
					var packet = GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true));
					if (!await sink.SendGuardedAsync(packet, "CN115 account vault tool", CurrentVault, lifetime.Token)) return;
					await inventory.SendBagsReadOnlyAsync(connection, character, lifetime.Token, CurrentVault);
					if (CurrentVault()) await VaultStorage.SendAsync(connection, character, lifetime.Token, CurrentVault);
				}
				catch (OperationCanceledException) when (!CurrentVault()) { }
				return;
			}
			if (request.Action == 54 && FatigueRecovery != null)
			{
				delegated = true;
				await FatigueRecovery.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct, CurrentOperation);
				return;
			}
			if (request.Action == 237 && RosterBackgrounds != null)
			{
				delegated = true;
				await RosterBackgrounds.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (PvfAsrahanRecoveryItem.Handles(request.Action) && AsrahanRecovery != null)
			{
				delegated = true;
				await AsrahanRecovery.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (request.Action == 356 && ArbitratorGauge != null)
			{
				delegated = true;
				await ArbitratorGauge.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (request.Action == 365 && AsrahanLibraryGauge != null)
			{
				delegated = true;
				await AsrahanLibraryGauge.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (request.Action == 290 && WatcherGauge != null)
			{
				delegated = true;
				await WatcherGauge.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (request.Action == 192 && Oculus != null)
			{
				delegated = true;
				await Oculus.UseTimeItemAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), options.AvatarChangeFailureCode, ct);
				return;
			}
			if (inventory.Creatures != null && request.Action is 125 or 198)
			{
				long sequence = GameDispatcher.ObserveRequestSequence(connection, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]));
				string eggKey = Cn115Creatures.EggUseKey(instance, connection, character, operationSelection, sequence, OpCode, request.Action);
				// Action198 is shared with skin use. An existing egg receipt must route
				// before consulting a source slot that has already become the output.
				bool eggRequest = request.Action == 125 || inventory.Creatures.IsEggUseRequest(character, request);
				if (!eggRequest)
				{
					try { eggRequest = inventory.PersistenceStore.FindUse(character.AccountId, character.Id, eggKey, identity) != null; }
					catch (InvalidDataException)
					{
						// Conflicting receipt identity is rejected by the same guarded egg path.
						eggRequest = true;
					}
				}
				if (eggRequest)
				{
					delegated = true;
					await inventory.Creatures.HandleEggUseAsync(connection, character, OpCode, identity, eggKey,
						keys, operationToken, operationSelection, log, ct).ConfigureAwait(false);
					return;
				}
			}
			if ((request.Action == 169 || request.Action == 198) && Skins != null)
			{
				var skinSelection = operationSelection;
				using var skinRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, skinSelection.Cancellation);
				CancellationToken skinCt = skinRequest.Token;
				bool CurrentSkinSelection() => !skinCt.IsCancellationRequested
					&& connection.Session.State == SessionState.CharacterSelected
					&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, skinSelection)
					&& ReferenceEquals(connection.Session.Token, operationToken)
					&& ReferenceEquals(connection.Cn115KeyMaterial, keys);
				void EnsureSkinSelection()
				{
					skinCt.ThrowIfCancellationRequested();
					if (!CurrentSkinSelection())
						throw new InvalidOperationException("Skin use selection changed; restore committed ownership on login");
				}
				EnsureSkinSelection();
				skinAttempt = true;
				try
				{
					// Diagnostics must not parse unrelated item/PVF state before FindUse replay.
					InventoryItemRecord? source = inventory.PersistenceStore.List(character.AccountId, character.Id).SingleOrDefault(item =>
						item.Address == new ItemAddress(request.SourceSpace, request.SourceSlot));
					skinItem = source?.Item ?? 0;
					skinInstance = source?.Instance ?? 0;
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					log.Write(ProtocolLogLevel.Warn, "SKINS", $"Use source observation unavailable {ex.GetType().Name}; continuing authoritative use/replay", connection.ConnectionId);
				}
				log.Write(ProtocolLogLevel.Info, "SKINS",
					$"Use requested character={character.Id} observedSourceItem={skinItem} observedSourceInstance={skinInstance} sourceBasis=pre-use-current-slot space={request.SourceSpace} slot={request.SourceSlot} action={request.Action} sequence={BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", connection.ConnectionId);
				if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Skin registration requires town");
				}
				EnsureSkinSelection();
				InventoryUseResult used = Skins.Use(character, $"skin:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", identity, EnsureSkinSelection);
				skinCommitted = true;
				log.Write(ProtocolLogLevel.Info, "SKINS", $"Skin registration committed replay={used.Replayed} observedSourceItem={skinItem} observedSourceInstance={skinInstance} sourceBasis=pre-use-current-slot space={request.SourceSpace} slot={request.SourceSlot} action={request.Action}", connection.ConnectionId);
				skinStage = "success-reply";
				EnsureSkinSelection();
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, used.Response, encrypt: true)), "CN115 skin registration committed", skinCt);
				skinStage = "ownership-selection";
				EnsureSkinSelection();
				await Skins.SendSnapshotAsync(connection, character, skinCt, CurrentSkinSelection);
				skinStage = "inventory";
				EnsureSkinSelection();
				await inventory.SendBagsAsync(connection, character, skinCt, CurrentSkinSelection);
				EnsureSkinSelection();
				log.Write(ProtocolLogLevel.Info, "SKINS", "Skin registration inventory and ownership projected", connection.ConnectionId);
				return;
			}
			// This action has its own durable receipt; route it before consulting the current slot.
			if (Cn115QuestCompletionItems.Handles(request.Action))
			{
				if (QuestCompletionItems != null && questOwner.IsCurrent(connection))
				{
					delegated = true;
					await QuestCompletionItems.UseAsync(connection, character, request, identity,
						BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), questOwner, ct);
				}
				return;
			}
			flag = travel != null;
			if (flag)
			{
				flag = await travel.HandleAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),ct, CurrentOperation);
			}
			if (flag)
			{
				return;
			}
			if (request.Action != 66)
			{
				log.Write(ProtocolLogLevel.Warn, "ITEM", $"Unimplemented etc action {request.Action}", connection.ConnectionId);
				return;
			}
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Avatar conversion requires town");
			}
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult inventoryUseResult = avatars.Use(character, $"avatar:{instance}:{connection.ConnectionId}:{value}", identity);
			array = inventoryUseResult.Response;
			log.Write(ProtocolLogLevel.Info, "ITEM", $"Avatar conversion committed replay={inventoryUseResult.Replayed}", connection.ConnectionId);
		}
		catch (Exception ex) when (((Func<bool>)delegate
		{
			// Could not convert BlockContainer to single expression
			bool flag = !skinCommitted && !delegated;
			if (flag)
			{
				flag = ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false);
			}
			return flag;
		}).Invoke())
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", "Etc item not consumed: " + ex.Message, connection.ConnectionId);
			if (skinAttempt)
			{
				log.Write(ProtocolLogLevel.Warn, "SKINS",
					$"Use rejected observedSourceItem={skinItem} observedSourceInstance={skinInstance} sourceBasis=pre-use-current-slot space={request!.SourceSpace} slot={request.SourceSlot} action={request.Action} committed=0 {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			}
			if ((object)request == null)
			{
				return;
			}
			array = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
			if (skinAttempt)
			{
				using var skinFailureRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, operationSelection.Cancellation);
				CancellationToken skinFailureCt = skinFailureRequest.Token;
				bool CurrentSkinFailure() => !skinFailureCt.IsCancellationRequested
					&& connection.Session.State == SessionState.CharacterSelected
					&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, operationSelection)
					&& ReferenceEquals(connection.Session.Token, operationToken)
					&& ReferenceEquals(connection.Cn115KeyMaterial, keys);
				if (!CurrentSkinFailure()) return;
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
					Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 skin registration rejected", skinFailureCt);
				if (!CurrentSkinFailure()) return;
				await inventory.SendBagsAsync(connection, character, skinFailureCt, CurrentSkinFailure);
				// A rejected skin registration does not change equipped appearance/stats.
				// Do not fall through into the unrelated avatar-conversion refresh chain.
				return;
			}
		}
		catch (Exception ex) when (skinCommitted)
		{
			log.Write(ProtocolLogLevel.Warn, "SKINS",
				$"Use projection failed observedSourceItem={skinItem} observedSourceInstance={skinInstance} sourceBasis=pre-use-current-slot committed=1 stage={skinStage} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			throw;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 avatar conversion result", ct);
		await inventory.SendBagsAsync(connection, character, ct);
		await inventory.RefreshAsync(connection, character, ct);
	}

	private async Task HandleSelectedCubeAsync(GameConnectionState connection, CharacterRecord character,
		Cn115CustomOptionCubes service, CustomOptionCubeCn115.Request cube, byte[] identity, ushort sequence,
		byte[] keys, string? sessionToken, Cn115TitleSync.SelectionToken selection, CancellationToken requestCancellation)
	{
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, selection.Cancellation, connection.Disconnected);
		CancellationToken ct = linked.Token;
		bool Current() => !ct.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected
			&& ReferenceEquals(connection.LiveCn115KeyMaterial, keys) && ReferenceEquals(connection.Session.Token, sessionToken)
			&& Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, selection);
		void EnsureTownSelection()
		{
			if (!Current()) throw new OperationCanceledException("Custom option selection changed", ct);
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				throw new InvalidDataException("Custom option lottery requires town");
		}

		try
		{
			if (!Current()) return;
			(InventoryUseResult Receipt, InventoryItemRecord? CommittedTarget) result;
			try
			{
				EnsureTownSelection();
				result = service.UseSelected(character, $"custom-cube:{instance}:{connection.ConnectionId}:{sequence}", identity, cube, EnsureTownSelection);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
			{
				if (!Current()) return;
				log.Write(ProtocolLogLevel.Warn, "CUSTOM-CUBE", "Not consumed: " + ex.Message, connection.ConnectionId);
				using var rejection = connection.GuardRequestProjection(keys, Current);
				byte[] response = EtcItemCn115.Result(CustomOptionCubeCn115.Envelope(cube), options.AvatarChangeFailureCode);
				if (!await SendAsync(1, OpCode, response, "CN115 custom cube rejected").ConfigureAwait(false)) return;
				await inventory.SendBagsReadOnlyAsync(connection, character, ct, Current).ConfigureAwait(false);
				return;
			}

			if (!Current()) return;
			using var projection = connection.GuardRequestProjection(keys, Current);
			if (result.CommittedTarget is { } expected)
			{
				InventoryItemRecord? currentTarget = service.Target(character, cube);
				if (currentTarget != null && currentTarget.Instance == expected.Instance
					&& currentTarget.State.AsSpan().SequenceEqual(expected.State)
					&& !await SendAsync(0, 14, CustomOptionCubeCn115.Update(cube.Space, cube.Slot, expected.State),
						"CN115 custom option target committed").ConfigureAwait(false)) return;
			}
			if (!await SendAsync(1, OpCode, result.Receipt.Response, "CN115 custom cube consumed").ConfigureAwait(false)) return;
			if (result.Receipt.Replayed)
				await inventory.SendBagsReadOnlyAsync(connection, character, ct, Current).ConfigureAwait(false);
			else
				await inventory.SendBagsAsync(connection, character, ct, Current).ConfigureAwait(false);
			if (cube.Space == 3)
				await inventory.RefreshAsync(connection, character, ct, Current, includeAncillary: !result.Receipt.Replayed).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "CUSTOM-CUBE", $"Committed action={cube.Action} locks={cube.Locks} replay={result.Receipt.Replayed}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!Current())
		{
			// A superseded request cannot project output; a committed receipt remains valid.
		}

		Task<bool> SendAsync(byte category, ushort opcode, byte[] body, string description)
		{
			if (!Current() || connection.Sink is not IGuardedPacketSink sink) return Task.FromResult(false);
			byte[] packet = GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true));
			return sink.SendGuardedAsync(packet, description, Current, ct);
		}
	}
}

// 56.2.17.0: [upgrade inventory] is its own slot-only request, not C507 or a shop purchase.
// [SERVER_POLICY] Persist the same 0/8/16/24 expansion as shop upgrades. Return actual bags;
// the private receipt is never sent as a speculative S422 response.
public sealed class Cn115InventoryTicketHandler(ICharacterStore characters, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");
	public byte Category => 1;
	public ushort OpCode => 422;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || frame.Span[0] != Category || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode
			|| BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length || ct.IsCancellationRequested
			|| connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account
			|| connection.Session.SelectedCharacterId is not long id || connection.Cn115KeyMaterial is not { Length: 334 } keys
			|| connection.Sink is not IGuardedPacketSink) return;
		var selection = Cn115TitleSync.CaptureSelection(connection);
		var token = connection.Session.Token;
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
		bool Current() => !lifetime.IsCancellationRequested && ReferenceEquals(connection.Cn115KeyMaterial, keys)
			&& token == connection.Session.Token && Cn115TitleSync.IsCurrentSelection(connection, account, id, selection);
		void EnsureTown()
		{
			if (!Current()) throw new OperationCanceledException("Inventory ticket selection changed");
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				throw new InvalidDataException("Town required");
		}
		if (!Current() || characters.Find(account, id) is not { } character) return;
		ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		try
		{
			EnsureTown();
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if (identity.Length != 16 || identity.AsSpan(2).IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Invalid inventory ticket body");
			short slot = BinaryPrimitives.ReadInt16LittleEndian(identity);
			if (slot <= 0) throw new InvalidDataException("Invalid inventory ticket slot");
			long ordinal = GameDispatcher.ObserveRequestSequence(connection, seq);
			string key = $"bag-ticket:{instance}:{connection.ConnectionId}:{selection.Epoch}:{ordinal}";
			var store = inventory.PersistenceStore;
			var receipt = store.FindUse(account, id, key, identity) ?? Apply(character, slot, key, identity, EnsureTown);
			if (!Current()) return;
			log.Write(ProtocolLogLevel.Info, "BAG-TICKET", $"Committed character={id} seq={seq} slot={slot} expansion={BinaryPrimitives.ReadUInt16LittleEndian(receipt.Response.AsSpan(6))} replay={receipt.Replayed}", connection.ConnectionId);
			using var projection = connection.GuardRequestProjection(keys, Current);
			await inventory.SendBagsAsync(connection, character, lifetime.Token, Current, includeAncillary: false).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!Current()) { }
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "BAG-TICKET", $"Rejected character={id} seq={seq}: {ex.Message}", connection.ConnectionId);
		}
	}

	private InventoryUseResult Apply(CharacterRecord owner, short slot, string key, byte[] identity, Action ensure)
	{
		// A C19 swap changes the address but may retain the acquisition slot in the core.
		// Use space/slot + instance; UseOnceValidated rechecks the complete source in the transaction.
		var tool = inventory.Items(owner).SingleOrDefault(x => x.Address == new ItemAddress(0, slot));
		if (tool == null || tool.Item != 490720099u || tool.Instance <= 0 || tool.State.Length != 212 || tool.Sockets.Length != 0
			|| tool.Auxiliary.Length != 0
			|| BinaryPrimitives.ReadUInt32LittleEndian(tool.State.AsSpan(2)) != tool.Item)
			throw new InvalidDataException("Missing or incorrect inventory ticket");
		var script = inventory.Stackable(tool.Item) ?? throw new InvalidDataException("Missing inventory ticket PVF");
		var rule = PvfStackableInventoryRules.Read(script);
		var actions = PvfUpgradeTicket.Values(script, "[action type]");
		var places = PvfUpgradeTicket.Values(script, "[action usable place]").Select(v => v.GetString()).ToArray();
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(tool.State.AsSpan(6));
		if (actions.Length != 1 || actions[0].GetString() != "[upgrade inventory]" || rule.Type != "[etc]"
			|| !places.Contains("[village]") || !places.Contains("[seria room]") || !places.Contains("[dont use assult]")
			|| count == 0 || count > (rule.StackLimit ?? options.ShopDefaultStackLimit) || owner.Level < 1
			|| Cn115ItemExpiration.IsExpired(tool.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
			throw new InvalidDataException("Invalid inventory ticket profile");
		ushort before = inventory.Expansion(owner);
		if (before is not (0 or 8 or 16)) throw new InvalidDataException("No further inventory tier");
		ushort after = (ushort)(before + 8);
		byte[] remaining = count > 1 ? (byte[])tool.State.Clone() : null;
		if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
		byte[] receipt = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(receipt, tool.Item);
		BinaryPrimitives.WriteUInt16LittleEndian(receipt.AsSpan(4), before);
		BinaryPrimitives.WriteUInt16LittleEndian(receipt.AsSpan(6), after);
		return inventory.PersistenceStore.UseOnceValidated(ensure, owner.AccountId, owner.Id, key, identity, tool, remaining,
			Array.Empty<InventoryGrant>(), receipt, ensureCurrentSelection: ensure, commitDomain: (db, tx) =>
			{
				using var cmd = db.CreateCommand();
				cmd.Transaction = tx;
				cmd.CommandText = "INSERT INTO character_inventory_capacity(character_id, expansion) " +
					"SELECT $id,$to WHERE COALESCE((SELECT expansion FROM character_inventory_capacity WHERE character_id=$id),0)=$from " +
					"ON CONFLICT(character_id) DO UPDATE SET expansion=excluded.expansion WHERE expansion=$from";
				cmd.Parameters.AddWithValue("$id", owner.Id);
				cmd.Parameters.AddWithValue("$from", before);
				cmd.Parameters.AddWithValue("$to", after);
				return cmd.ExecuteNonQuery() == 1;
			}) ?? throw new InvalidDataException("Inventory ticket or tier changed");
	}
}
