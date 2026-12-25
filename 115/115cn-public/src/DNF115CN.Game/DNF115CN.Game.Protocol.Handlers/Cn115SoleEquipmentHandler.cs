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

public sealed class Cn115SoleEquipmentHandler : IGameMessageHandler
{
	private readonly string instance;

	public byte Category => 1;

	public ushort OpCode { get; }

	private ICharacterStore characters_P;
	private Cn115SoleEquipment service_P;
	private Cn115Inventory inventory_P;
	private Cn115BootstrapOptions options_P;
	private IProtocolLog log_P;

	public Cn115SoleEquipmentHandler(ushort op, ICharacterStore characters, Cn115SoleEquipment service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
	{
		characters_P = characters;
		service_P = service;
		inventory_P = inventory;
		options_P = options;
		log_P = log;
		instance = Guid.NewGuid().ToString("N");
		if (!((uint)(op - 2289) <= 1u))
		{
			throw new ArgumentOutOfRangeException("op");
		}
		OpCode = op;
	}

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
		CharacterRecord character = characters_P.Find(valueOrDefault, valueOrDefault2);
		if ((object)character != null)
		{
			byte[] response;
			try
			{
				byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				response = service_P.Execute(character, OpCode, $"sole:{OpCode}:{instance}:{connection.ConnectionId}:{value}", identity).Response;
				log_P.Write(ProtocolLogLevel.Info, "SOLE-EQUIPMENT", $"Applied {OpCode}; PVF costs; quality gain uses nonofficial local 5..20 rule", connection.ConnectionId);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log_P.Write(ProtocolLogLevel.Warn, "SOLE-EQUIPMENT", "Not applied: " + ex.Message, connection.ConnectionId);
				response = SoleEquipmentCn115.Result(success: false, options_P.SoleEquipmentFailureCode);
			}
			await inventory_P.SendBagsAsync(connection, character, ct);
			await inventory_P.RefreshAsync(connection, character, ct);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 sole equipment result", ct);
		}
	}
}
