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

public sealed class Cn115ArmoryCreationHandler(ICharacterStore characters, Cn115ArmoryCreation service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public Cn115Storage? Storage { get; set; }

	public byte Category => 1;

	public ushort OpCode => 2266;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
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
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character != null)
		{
			byte[] response;
			try
			{
				byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string operationKey = Cn110ArmoryWireReplayR322.Create(valueOrDefault, valueOrDefault2, value, identity);
				response = service.Create(character, operationKey, identity).Response;
				log.Write(ProtocolLogLevel.Info, "ARMORY-CREATE", $"Created equipment with PVF costs; nonofficial local account-vault gold fallback enabled={options.ArmoryUseAccountVaultGold}", connection.ConnectionId);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "ARMORY-CREATE", "Not applied: " + ex.Message, connection.ConnectionId);
				response = EquipmentArmoryCreateCn115.Result(success: false, options.ArmoryCreationFailureCode);
			}
			await inventory.SendBagsAsync(connection, character, ct);
			if (Storage != null)
			{
				await Storage.SendAsync(connection, character, ct);
			}
			await inventory.Armory.SendAsync(connection, character, ct);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 armory creation result", ct);
		}
	}
}
