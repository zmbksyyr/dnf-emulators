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

public sealed class Cn115EtcItemHandler(ICharacterStore characters, Cn115AvatarChanges avatars, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log, Cn115QuestTravel? travel = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private Cn115EntryCountTickets? entryCountTickets;

	public Cn110SelectedWeapon? SelectedWeapon { get; init; }

	public Cn115BoostUpTraining? Training { get; set; }

	public Cn115Skins? Skins { get; set; }

	public Cn115RosterBackgrounds? RosterBackgrounds { get; set; }

	public Cn115FatigueRecovery? FatigueRecovery { get; set; }

	public Cn115SkinSlots? SkinSlots { get; set; }

	public Cn115CustomOptionCubes? CustomOptions { get; set; }

	public Cn115OculusPreparation? Oculus { get; set; }

	public Cn115WatcherGauge? WatcherGauge { get; set; }

	public Cn115ArbitratorGauge? ArbitratorGauge { get; set; }

	public Cn115AsrahanLibraryGauge? AsrahanLibraryGauge { get; set; }

	public Cn115AsrahanRecovery? AsrahanRecovery { get; set; }

	public Cn115Storage? Storage { get; set; }

	public Cn115OdysseyMemoryTicket? OdysseyMemory { get; set; }

	public Cn115GmDropRules? GmDrops { get; set; }

	public byte Category => 1;

	public ushort OpCode => 507;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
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
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || frame.Length < 29 || (frame.Length - 13) % 16 != 0)
		{
			return;
		}
        var r44Identity = connection.Session.ReadIdentity();
        if (r44Identity.Account != character.AccountId || r44Identity.Character != character.Id ||
            !connection.Session.Owns(r44Identity)) return;
		EtcItemCn115.Request request = null;
		bool cubeCommitted = false;
		bool delegated = false;
		byte[] array;
		try
		{
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            if (identity.Length >= 11 && BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(7)) == Cn110SelectedWeapon.Action)
            {
                var choice = Cn110SelectedWeapon.Parse(identity);
                request = choice.Envelope;
                if (SelectedWeapon == null || connection.QuestAdventure != null || connection.QuestDungeonMenu ||
                    (connection.SceneEntrySent && !connection.TutorialReturnSent))
                    throw new InvalidDataException("Selected weapon conversion needs town and its current PVF tables");
                if (!connection.Session.Owns(r44Identity)) return;
                var used = SelectedWeapon.Use(character,
                    Cn110ConsumableWireReplayR134.Key(character.AccountId,character.Id,"selected-weapon",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),identity), identity);
                cubeCommitted = true;
                var current = System.Linq.Enumerable.SingleOrDefault(inventory.Items(character), i => i.Address == choice.Target);
                if (current != null)
                {
                    var update = Cn110EquipmentEditWire.Slot(choice.Target, current.State);
                    if (!connection.Session.Owns(r44Identity)) return;
                    await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, update, true)),
                        "CN115 selected weapon update", ct);
                }
                if (!connection.Session.Owns(r44Identity)) return;
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, used.Response, true)),
                    "CN115 selected weapon conversion committed", ct);
                await inventory.SendBagsAsync(connection, character, ct);
                if (inventory.EquipmentVault is {} vault && vault.Enabled(character))
                    await vault.Storage.SendAsync(connection, character, ct);
                if (choice.Target.Space == 3) await inventory.RefreshAsync(connection, character, ct);
                return;
            }
			if (identity.Length >= 11 && CustomOptions != null && CustomOptionCubeCn115.Handles(BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(7))))
			{
				CustomOptionCubeCn115.Request cube = CustomOptionCubeCn115.Parse(identity);
				request = CustomOptionCubeCn115.Envelope(cube);
				if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Custom option lottery requires town");
				}
				InventoryUseResult used = CustomOptions.Use(character, Cn110ConsumableWireReplayR134.Key(character.AccountId,character.Id,"custom-cube",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),identity), identity);
				cubeCommitted = true;
				InventoryItemRecord inventoryItemRecord = CustomOptions.Target(character, cube);
				if ((object)inventoryItemRecord != null)
				{
					await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, CustomOptionCubeCn115.Update(cube.Space, cube.Slot, inventoryItemRecord.State), encrypt: true)), "CN115 custom option target committed", ct);
				}
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, used.Response, encrypt: true)), "CN115 custom cube consumed", ct);
				await inventory.SendBagsAsync(connection, character, ct);
				if (cube.Space == 3)
				{
					await inventory.RefreshAsync(connection, character, ct);
				}
				log.Write(ProtocolLogLevel.Info, "CUSTOM-CUBE", $"Committed action={cube.Action} locks={cube.Locks} replay={used.Replayed}", connection.ConnectionId);
				return;
			}
			request = EtcItemCn115.Parse(identity);
            if (request.Action == 317)
            {
                var stamp = connection.Session.ReadIdentity();
                var catalog = Cn110MonsterBookCatalog.Current();
                var result = inventory.RegisterMonsterPiece(connection,character,
                    Cn110ConsumableWireReplayR134.Key(character.AccountId,character.Id,"monster-piece",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]),identity), identity,catalog);
                cubeCommitted = true;
                if (!connection.Session.Owns(stamp)) return;
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Response,true)), "CN115 monster piece registered", ct);
                if (connection.Session.Owns(stamp)) await inventory.SendBagsAsync(connection,character,ct);
                if (connection.Session.Owns(stamp)) await inventory.SendMonsterBookAsync(connection,character,catalog,ct);
                return;
            }
			if (inventory.AccountItems != null && await inventory.AccountItems.TryUseEtcAsync(connection, character, request, identity,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct)) return;
            if (inventory.CharacterSlotCapacity != null && await inventory.CharacterSlotCapacity.TryUseAsync(connection, character, request, identity,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct)) return;
            if (inventory.AvatarCapacity != null && await inventory.AvatarCapacity.TryUseAsync(connection, character, request, identity,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct)) return;
            if (inventory.AvatarPresets != null && await inventory.AvatarPresets.TryExpandAsync(connection, character, request, identity,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct)) return;
            if (inventory.StoryBooks != null && await inventory.StoryBooks.TryUseAsync(connection, character, request, identity,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct)) return;
            if (Cn115SymbolEmblemResonance.HandlesEtcAction(request.Action) && inventory.SymbolEmblemResonance != null)
            {
                delegated = true;
                await inventory.SymbolEmblemResonance.UseTicketAsync(connection, character, request, identity,
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), inventory, log, ct);
                return;
            }
            if ((Storage ?? inventory.EquipmentVault?.Storage) is { } ticketStorage)
            {
                ushort ticketSeq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
                if (await ticketStorage.TryUseAccountCargoUpgradeAsync(connection, character, request, identity, ticketSeq, log, ct))
                {
                    return;
                }
                if (await ticketStorage.TryUsePersonalCargoEtcAsync(connection, character, request, identity, ticketSeq, log, ct))
                {
                    return;
                }
            }
            if (request.Action == Cn115OdysseyMemoryTicket.Action && OdysseyMemory != null)
            {
                delegated = true;
                await OdysseyMemory.UseAsync(connection, character, request, identity,
                    BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
                return;
            }
            uint action = request.Action;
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
				await SkinSlots.UseAsync(connection, character, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), directWindow: false, ct);
				return;
			}
			if (request.Action == PvfFatigueRecovery.Action && FatigueRecovery != null)
			{
				delegated = true;
				await FatigueRecovery.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (request.Action == 237 && RosterBackgrounds != null)
			{
				delegated = true;
				await RosterBackgrounds.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
				return;
			}
			if (Cn115EntryCountTickets.Handles(request.Action))
			{
				delegated = true;
				Cn115EntryCountTickets tickets = Volatile.Read(ref entryCountTickets);
				if (tickets == null)
				{
					Cn115EntryCountTickets created = new Cn115EntryCountTickets(inventory, options, log, () => AsrahanRecovery)
					{
						GmDrops = GmDrops
					};
					tickets = Interlocked.CompareExchange(ref entryCountTickets, created, null) ?? created;
				}
				tickets.GmDrops ??= GmDrops;
				await tickets.UseAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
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
			if (Cn115Skins.HandlesAction(request.Action) && Skins != null)
			{
				if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Skin registration requires town");
				}
				if (!connection.Session.Owns(r44Identity))
				{
					return;
				}
				InventoryUseResult used = Skins.Use(character, Cn110ConsumableWireReplayR134.Key(character.AccountId,character.Id,"skin",BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)),identity), identity);
				if (!connection.Session.Owns(r44Identity))
				{
					return;
				}
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, used.Response, encrypt: true)), "CN115 skin registration committed", ct);
				if (connection.Session.Owns(r44Identity))
				{
					await Skins.SendSnapshotAsync(connection, character, ct);
					if (connection.Session.Owns(r44Identity))
					{
						await inventory.SendBagsAsync(connection, character, ct);
						log.Write(ProtocolLogLevel.Info, "SKINS", $"Skin registration committed action={request.Action} slot={request.SourceSlot} replay={used.Replayed}", connection.ConnectionId);
					}
				}
				return;
			}
			flag = travel != null;
			if (flag)
			{
				flag = await travel.HandleAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), ct);
			}
			if (flag)
			{
				return;
			}
			if (request.Action == Cn115Season.ExpItemAction && inventory.SeasonLevel != null)
			{
				delegated = true;
				await inventory.SeasonLevel.UseExpItemAsync(connection, character, request, identity, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), options, ct);
				return;
			}
			if (request.Action != 66)
			{
				log.Write(ProtocolLogLevel.Warn, "ITEM", $"Unimplemented etc action {request.Action}", connection.ConnectionId);
				return;
			}
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Avatar conversion requires town");
			}
			if (!connection.Session.Owns(r44Identity))
			{
				return;
			}
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110GeneralDurableWireReplayR400.AvatarConversion(valueOrDefault, valueOrDefault2, value, identity);
			InventoryUseResult inventoryUseResult = avatars.Use(character, operationKey, identity);
			array = inventoryUseResult.Response;
			log.Write(ProtocolLogLevel.Info, "ITEM", $"Avatar conversion committed replay={inventoryUseResult.Replayed}", connection.ConnectionId);
		}
		catch (Cn115Skins.WeaponRegistrationRefused ex) when (request != null)
		{
			log.Write(ProtocolLogLevel.Info, "SKINS", $"Weapon registration refused slot={request.SourceSlot}: {ex.Message}", connection.ConnectionId);
			if (!connection.Session.Owns(r44Identity)) return;
			await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, ex.Message), "Weapon appearance refused", ct);
			array = ex.Response(request);
		}
		catch (Exception ex) when (!cubeCommitted && !delegated && (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException))
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", $"Etc item not consumed (action={request?.Action}, slot={request?.SourceSlot}): {ex.Message}", connection.ConnectionId);
			if ((object)request == null)
			{
				return;
			}
			array = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
		if (!connection.Session.Owns(r44Identity))
		{
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 avatar conversion result", ct);
		if (connection.Session.Owns(r44Identity))
		{
			await inventory.SendBagsAsync(connection, character, ct);
			if (connection.Session.Owns(r44Identity))
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
		}
	}
}
