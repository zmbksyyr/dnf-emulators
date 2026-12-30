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

	private readonly Cn115Storage? _storage;

	public byte Category => 1;

	public ushort OpCode { get; }

	public Cn115SoleEquipmentHandler(ushort op, ICharacterStore characters, Cn115SoleEquipment service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log, Cn115Storage? storage = null)
	{
		_characters = characters;
		_service = service;
		_inventory = inventory;
		_options = options;
		_log = log;
		_storage = storage;
		if ((uint)(op - 2289) > 1u && op != SoleEquipmentCn115.OptionOpCode)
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
				if (OpCode == SoleEquipmentCn115.OptionOpCode && (connection.QuestAdventure != null ||
					connection.QuestDungeonMenu || connection.SceneEntrySent && !connection.TutorialReturnSent))
					throw new InvalidDataException("Sole option changes require town");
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
                else if (ex.Message.Contains("material", StringComparison.OrdinalIgnoreCase))
                    shortageNotice = "材料不足，请确认所需材料。";
                else if (OpCode == SoleEquipmentCn115.OptionOpCode)
                    shortageNotice = "誓约片羽属性变更未完成，请确认秘宝戒指已满精度。";
                else
                    shortageNotice = "秘宝装备操作未完成，请确认装备和材料后重试。";
				response = SoleEquipmentCn115.Result(success: false, 0);
			}
            if (!connection.Session.Owns(stamp)) return;
			if (OpCode == SoleEquipmentCn115.OptionOpCode && response[0] == 1)
			{
				await SendSole2475RefreshAsync(connection, character, stamp, keys, ct);
				if (!connection.Session.Owns(stamp)) return;
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 sole equipment result", ct);
            if (shortageNotice != null && connection.Session.Owns(stamp))
                await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, shortageNotice), "CN115 sole equipment gold shortage", ct);
            if (!connection.Session.Owns(stamp)) return;
            if (OpCode == SoleEquipmentCn115.OptionOpCode) return;
            if (response[0] == 1 && _service.PrecisionStorage(character) is { } vault)
                await vault.SendAsync(connection, character, ct);
            if (!connection.Session.Owns(stamp)) return;
			await _inventory.SendBagsAsync(connection, character, ct);
            if (!connection.Session.Owns(stamp)) return;
			await _inventory.RefreshAsync(connection, character, ct);
		}
	}

	private async Task SendSole2475RefreshAsync(GameConnectionState connection, CharacterRecord character, LogicalSession.IdentityStamp stamp, byte[] keys, CancellationToken ct)
	{
		// 顺序对齐透明版抓包：
		// op105 宠物 → op13*8 背包 → op2909 纹章升级 → op13*3 个人/账号金库 → op2*2 装备外观/属性
		// → op2257 名望上限 → op102 宠物成长 → op2833 誓约选择 → op1361 换装 → op1363/364 城镇状态 → op2610+2757 装备库/提取次数 → 最后 op2475。
		await _inventory.SendBagsAsync(connection, character, ct, includeSymbolResonance: false);
		if (!connection.Session.Owns(stamp)) return;
		if (_storage != null)
		{
			await _storage.SendAsync(connection, character, ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		connection.TrackCharacterProjection();
		await connection.Sink.SendAsync(_inventory.BuildAppearance(connection, character), "CN115 sole refresh appearance", ct);
		if (!connection.Session.Owns(stamp)) return;
		await connection.Sink.SendAsync(_inventory.BuildStats(connection, character), "CN115 sole refresh stats", ct);
		if (!connection.Session.Owns(stamp)) return;
		if (_inventory.FameMaximum != null)
		{
			byte[] fameBody = Cn115FameMaximumWire.BuildForCharacter(_inventory, _inventory.FameMaximum, character);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2257, Cn115PacketCipher.Transform(keys, 2257, fameBody, encrypt: true)), "CN115 sole refresh fame maximum", ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		if (_inventory.Creatures != null)
		{
			await _inventory.Creatures.SendGrowthAsync(connection, character, ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		if (_inventory.OathSelection != null)
		{
			await _inventory.OathSelection.SendAsync(connection, character, ct, force: false);
			if (!connection.Session.Owns(stamp)) return;
		}
		if (_inventory.BuffSwap != null)
		{
			await _inventory.BuffSwap.SendAsync(connection, character, force: false, ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		byte[] settlementBody = Cn115QuestAdventure.BuildSettlementName1363(character);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1363, Cn115PacketCipher.Transform(keys, 1363, settlementBody, encrypt: true)), "CN115 sole refresh settlement", ct);
		if (!connection.Session.Owns(stamp)) return;
		byte[] townFlagBody = Convert.FromHexString("0103000000000000");
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 364, Cn115PacketCipher.Transform(keys, 364, townFlagBody, encrypt: true)), "CN115 sole refresh town flag", ct);
		if (!connection.Session.Owns(stamp)) return;
		await _inventory.Armory.SendAsync(connection, character, ct);
	}
}
