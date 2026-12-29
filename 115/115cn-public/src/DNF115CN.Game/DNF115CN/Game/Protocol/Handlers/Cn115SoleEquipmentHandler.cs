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
	private readonly ICharacterStore _characters;
	private readonly Cn115SoleEquipment _service;
	private readonly Cn115Inventory _inventory;
	private readonly Cn115BootstrapOptions _options;
	private readonly IProtocolLog _log;

	private readonly string instance;

	public byte Category => 1;

	public ushort OpCode { get; }

	public Cn115SoleEquipmentHandler(ushort op, ICharacterStore characters, Cn115SoleEquipment service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
	{
		_characters = characters;
		_service = service;
		_inventory = inventory;
		_options = options;
		_log = log;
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
		CharacterRecord character = _characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character != null)
		{
            var stamp = connection.Session.ReadIdentity();
            if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
            string? shortageNotice = null;
			byte[] response;
			try
			{
				byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				string operationKey = Cn110ServiceDurableWireReplayR420.Sole(valueOrDefault, valueOrDefault2, OpCode, value, identity);
				response = _service.Execute(character, OpCode, operationKey, identity).Response;
				_log.Write(ProtocolLogLevel.Info, "SOLE-EQUIPMENT", $"Applied {OpCode}; PVF costs; quality gain uses nonofficial local 5..20 rule", connection.ConnectionId);
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				_log.Write(ProtocolLogLevel.Warn, "SOLE-EQUIPMENT", "Not applied: " + ex.Message, connection.ConnectionId);
                if (ex.Data[typeof(Cn115EquipmentGold)] is Cn115EquipmentGold.Shortage shortage)
                    shortageNotice = $"金币不足，需要{shortage.Required}金币。";
				response = SoleEquipmentCn115.Result(success: false, _options.SoleEquipmentFailureCode);
			}
            if (!connection.Session.Owns(stamp)) return;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 sole equipment result", ct);
            if (shortageNotice != null && connection.Session.Owns(stamp))
                await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, shortageNotice), "CN115 sole equipment gold shortage", ct);
            if (!connection.Session.Owns(stamp)) return;
            if (response[0] == 1 && OpCode == SoleEquipmentCn115.QualityOpCode && _service.PrecisionStorage(character) is { } vault)
                await vault.SendAsync(connection, character, ct);
            if (!connection.Session.Owns(stamp)) return;
			await _inventory.SendBagsAsync(connection, character, ct);
            if (!connection.Session.Owns(stamp)) return;
			await _inventory.RefreshAsync(connection, character, ct);
		}
	}
}
