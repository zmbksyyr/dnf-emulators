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

public sealed class Cn115ArmoryTransformHandler(ICharacterStore characters, Cn115ArmoryTransform service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	public Cn115Storage? Storage { get; set; }

	public byte Category => 1;

	public ushort OpCode => 2260;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
		if (stamp.State != SessionState.CharacterSelected || frame.Length < 13 ||
			stamp.Account is not long account || stamp.Character is not long id ||
			connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
		bool Current() => connection.Session.Owns(stamp) && !connection.StreamBroken &&
			!connection.Disconnected.IsCancellationRequested && !ct.IsCancellationRequested;
		if (!Current() || characters.Find(account, id) is not { } character ||
			character.AccountId != account || character.Id != id) return;
		EquipmentArmoryTransformCn115.Request request = null;
		byte[] response;
		bool holy = false;
		try
		{
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			request = EquipmentArmoryTransformCn115.Parse(array);
			holy = service.RequiresHolyTown(request);
			if (holy && !Cn115HolyEquipmentHandler.InTown(connection))
				throw new InvalidDataException("Holy equipment transform requires town");
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			Cn115BoostUpTraining training = service.Training;
			if (training != null)
			{
				BoostUpTrainingState boostUpTrainingState = training.State(character);
				if ((object)boostUpTrainingState != null && !boostUpTrainingState.Completed && !training.Owns(connection, character))
				{
					throw new InvalidDataException("Training transform requires the owning connection");
				}
			}
			string operationKey = Cn110ArmoryWireReplayR322.Transform(account, id, value, array);
			if (!Current()) return;
			response = service.Transform(character, operationKey, array).Response;
			log.Write(ProtocolLogLevel.Info, "ARMORY-TRANSFORM", $"Committed rows={request.Items.Length}; nonofficial local account-vault gold fallback enabled={options.ArmoryUseAccountVaultGold}", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ARMORY-TRANSFORM", "Not applied: " + ex.Message, connection.ConnectionId);
			response = EquipmentArmoryTransformCn115.Result(success: false, options.ArmoryCreationFailureCode, request, options.ArmoryTransformResultValue);
		}
		// Acknowledge the transform before publishing dependent inventory/armory snapshots.
		// The CN115 client keeps the bulk-transform dialog pending until the opcode 2260
		// response arrives; sending refresh traffic first can make the client report a
		// failure even though the atomic transaction has already committed.
		if (!Current()) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 armory transform result", ct);
		if (!Current() || (holy && !Cn115HolyEquipmentHandler.InTown(connection))) return;
		await inventory.SendBagsAsync(connection, character, ct);
		if (!Current()) return;
		if (Storage != null)
		{
			await Storage.SendAsync(connection, character, ct);
			if (!Current()) return;
		}
		if (holy)
			await Cn115HolyEquipmentHandler.SendSnapshotAsync(connection, stamp, inventory.Armory, character, ct);
		else
			await inventory.Armory.SendAsync(connection, character, ct);
		if (!Current()) return;
		await inventory.RefreshAsync(connection, character, ct);
	}
}
