using System;
using System.Buffers.Binary;
using System.IO;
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

	public Cn115Skins? Skins { get; init; }

	public Cn115RosterBackgrounds? RosterBackgrounds { get; init; }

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
		EtcItemCn115.Request request = null;
		bool cubeCommitted = false;
		bool delegated = false;
		byte[] array;
		try
		{
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if (identity.Length >= 11 && CustomOptions != null && CustomOptionCubeCn115.Handles(BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(7))))
			{
				CustomOptionCubeCn115.Request cube = CustomOptionCubeCn115.Parse(identity);
				request = CustomOptionCubeCn115.Envelope(cube);
				if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Custom option lottery requires town");
				}
				InventoryUseResult used = CustomOptions.Use(character, $"custom-cube:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", identity);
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
			if (request.Action == 54 && FatigueRecovery != null)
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
			if (request.Action == 169 && Skins != null)
			{
				if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
				{
					throw new InvalidDataException("Skin registration requires town");
				}
				InventoryUseResult used = Skins.Use(character, $"skin:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", identity);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, used.Response, encrypt: true)), "CN115 skin registration committed", ct);
				await Skins.SendSnapshotAsync(connection, character, ct);
				await inventory.SendBagsAsync(connection, character, ct);
				log.Write(ProtocolLogLevel.Info, "SKINS", $"Skin registration committed replay={used.Replayed}", connection.ConnectionId);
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
			bool flag = !cubeCommitted && !delegated;
			if (flag)
			{
				flag = ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false);
			}
			return flag;
		}).Invoke())
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM", "Etc item not consumed: " + ex.Message, connection.ConnectionId);
			if ((object)request == null)
			{
				return;
			}
			array = EtcItemCn115.Result(request, options.AvatarChangeFailureCode);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array, encrypt: true)), "CN115 avatar conversion result", ct);
		await inventory.SendBagsAsync(connection, character, ct);
		await inventory.RefreshAsync(connection, character, ct);
	}
}
