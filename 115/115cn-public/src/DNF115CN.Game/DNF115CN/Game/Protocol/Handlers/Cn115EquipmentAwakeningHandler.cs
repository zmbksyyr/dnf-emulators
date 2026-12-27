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

public sealed class Cn115EquipmentAwakeningHandler(ICharacterStore characters, Cn115EquipmentAwakening service, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2259;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length < 13 || connection.Session.State != SessionState.CharacterSelected)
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
		if ((object)character == null)
		{
			return;
		}
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        InventoryUseResult result;
		byte[]? identity = null;
		EquipmentAwakeningCn115.Request? request = null;
		try
		{
			identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			request = EquipmentAwakeningCn115.Parse(identity);
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestAdventure != null || connection.QuestDungeonMenu)
			{
				throw new InvalidDataException("Equipment awakening requires town");
			}
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110ServiceDurableWireReplayR420.EquipmentAwakening(valueOrDefault, valueOrDefault2, value, identity);
			result = service.Awaken(character, operationKey, identity);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EQUIPMENT-AWAKENING", FormatFailureDiagnostic(character, request, ex.Message), connection.ConnectionId);
            if (!connection.Session.Owns(stamp)) return;
            var failure = Cn115PacketCipher.Transform(keys, OpCode, new byte[8], encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, failure), "CN115 equipment awakening rejected", ct);
            if (!connection.Session.Owns(stamp)) return;
            string message = BuildFailureNotice(character, ex);
            await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, message), "CN115 equipment awakening failure notice", ct);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(ProtocolLogLevel.Error, "EQUIPMENT-AWAKENING", FormatFailureDiagnostic(character, request, ex.ToString()), connection.ConnectionId);
            if (!connection.Session.Owns(stamp)) return;
            var failure = Cn115PacketCipher.Transform(keys, OpCode, new byte[8], encrypt: true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, failure), "CN115 equipment awakening error", ct);
            if (!connection.Session.Owns(stamp)) return;
            await connection.Sink.SendAsync(Cn110EquipmentWave2.EquipmentNotice(keys, "调适/升品未完成，请确认装备和材料后重试。"), "CN115 equipment awakening failure notice", ct);
            return;
        }
        if (!connection.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(connection, character, ct);
        if (!connection.Session.Owns(stamp)) return;
        if (service.BulkPayments?.SelectedStorage(character) is { } storage)
            await storage.SendAsync(connection, character, ct);
        if (!connection.Session.Owns(stamp)) return;
        if (request is { Space: 3 })
        {
            // Push N14 for the worn equipment slot BEFORE S2259 so the awakening window reads updated level/item immediately.
            await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, [new ItemAddress(request.Space, request.Slot)], ct);
            if (!connection.Session.Owns(stamp)) return;
        }
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Response, encrypt: true)), "CN115 equipment awakening", ct);
        if (connection.Session.Owns(stamp)) await inventory.RefreshAsync(connection, character, ct);
	}

	private string FormatFailureDiagnostic(CharacterRecord character, EquipmentAwakeningCn115.Request? request, string detail)
	{
		if (request == null)
		{
			return $"Rejected char={character.Id}: {detail}";
		}
		uint itemId = 0;
		int level = -1;
		byte flags = 0;
		try
		{
			InventoryItemRecord? target = inventory.Items(character)
				.FirstOrDefault(i => i.Address == new ItemAddress(request.Space, request.Slot));
			if (target != null)
			{
				itemId = target.Item;
				if (target.State.Length == 212)
				{
					level = target.State[197];
					flags = target.State[123];
				}
			}
		}
		catch
		{
			// Never let diagnostic lookup obscure the original rejection or skip S2259.
		}
		return $"Rejected char={character.Id} action={request.Action} space={request.Space} slot={request.Slot} item={itemId} level={level} flags=0x{flags:X2} group={request.MaterialGroup} resultItem={request.ResultItem}: {detail}";
	}

	private string BuildFailureNotice(CharacterRecord character, Exception ex)
	{
		if (ex.Data[typeof(Cn115EquipmentGold)] is Cn115EquipmentGold.Shortage shortage)
		{
			string reason = shortage.IncludesVault ? "角色携带金币与账号金库可用金币合计不足。" : "未启用金库金币，请补充携带金币或勾选使用金库。";
			string required = shortage.Required.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
			return $"金币不足，需要{required}金币。\n{reason}";
		}
		if (ex is InvalidDataException)
		{
			if (ex.Message == "Equipment awakening requires town")
			{
				return "请在城镇中进行装备调适/升品。";
			}
			if (ex.Message.StartsWith("Insufficient ", StringComparison.Ordinal))
			{
				if (ex.Message.Contains("shared", StringComparison.OrdinalIgnoreCase))
				{
					return "账号绑定材料不足，请补充灵魂等材料后重试。";
				}
				if (service.BulkPayments != null)
				{
					bool vaultUnselected = false;
					try
					{
						vaultUnselected = service.BulkPayments.SelectedStorage(character) == null;
					}
					catch
					{
						// Never let transient DB lookup failure prevent N488 delivery.
					}
					if (vaultUnselected)
					{
						return "背包材料不足，无法完成调适/升品。\n未启用金库材料，请补充背包材料或勾选使用金库。";
					}
				}
				return "调适/升品所需材料不足，请补充材料后重试。";
			}
		}
		return "调适/升品未完成，请确认装备和材料后重试。";
	}
}
